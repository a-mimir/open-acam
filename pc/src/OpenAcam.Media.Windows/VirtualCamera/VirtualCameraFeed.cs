using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using OpenAcam.Core.Video;
using OpenAcam.Shared;

namespace OpenAcam.Media.Windows.VirtualCamera;

/// <summary>
/// Serves frames to the virtual camera media source over <see cref="VirtualCameraChannel.PipeName"/>. Each
/// connected media source states the format its camera app selected; frames are rotated, mirrored and scaled
/// to that format here, so the code running inside Frame Server stays minimal.
/// </summary>
public sealed class VirtualCameraFeed : IDisposable
{
    private const int MaxClients = 4;
    private const int OutputBufferSize = 4 * 1024 * 1024;
    // Camera apps from the Microsoft Store run in an AppContainer ("ALL APPLICATION PACKAGES").
    private static readonly SecurityIdentifier AllApplicationPackages = new("S-1-15-2-1");

    private readonly CancellationTokenSource lifetime = new();
    private readonly Lock clientsLock = new();
    private readonly List<Client> clients = [];
    private readonly Task acceptLoop;
    private volatile int rotation;
    private volatile bool mirror;

    public VirtualCameraFeed()
    {
        acceptLoop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>Raised on a background thread when a camera app starts or stops reading.</summary>
    public event Action? ConsumersChanged;

    /// <summary>Number of camera apps currently reading the virtual camera.</summary>
    public int ActiveConsumers
    {
        get
        {
            lock (clientsLock) return clients.Count(c => !c.Format.IsEmpty);
        }
    }

    public int Rotation
    {
        get => rotation;
        set => rotation = value;
    }

    public bool Mirror
    {
        get => mirror;
        set => mirror = value;
    }

    /// <summary>Sends <paramref name="frame"/> to every reading client. Does not take ownership of the frame.</summary>
    public void Publish(Nv12Frame frame)
    {
        Client[] targets;
        lock (clientsLock) targets = [.. clients];
        foreach (var client in targets) client.TrySend(frame, rotation, mirror);
    }

    public void Dispose()
    {
        lifetime.Cancel();
        lock (clientsLock)
        {
            foreach (var client in clients) client.Dispose();
            clients.Clear();
        }
        try
        {
            acceptLoop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }
    }

    private async Task AcceptLoopAsync()
    {
        var token = lifetime.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = CreatePipe();
            }
            catch (IOException e)
            {
                // All instances are busy; wait for one to close.
                Trace.TraceWarning($"Virtual camera pipe unavailable: {e.Message}");
                await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                continue;
            }
            try
            {
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }
            var client = new Client(pipe, OnClientFormatChanged);
            lock (clientsLock) clients.Add(client);
            _ = RunClientAsync(client, token);
        }
    }

    private async Task RunClientAsync(Client client, CancellationToken token)
    {
        try
        {
            await client.ReadFormatsAsync(token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            lock (clientsLock) clients.Remove(client);
            client.Dispose();
            ConsumersChanged?.Invoke();
        }
    }

    private void OnClientFormatChanged() => ConsumersChanged?.Invoke();

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        // Frame Server runs as LocalService, its monitor as LocalSystem.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(AllApplicationPackages, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            VirtualCameraChannel.PipeName,
            PipeDirection.InOut,
            MaxClients,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 4096,
            outBufferSize: OutputBufferSize,
            security);
    }

    /// <summary>
    /// One connected media source. A frame is dropped for it while its previous frame is still being written,
    /// or when sending it would exceed the frame rate the camera app selected.
    /// </summary>
    private sealed class Client(NamedPipeServerStream pipe, Action formatChanged) : IDisposable
    {
        private readonly Lock formatLock = new();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private VideoFormat format;
        private byte[] buffer = [];
        private int sending;
        private double lastSentMs = double.NegativeInfinity;

        public VideoFormat Format
        {
            get
            {
                lock (formatLock) return format;
            }
        }

        public async Task ReadFormatsAsync(CancellationToken token)
        {
            var message = new byte[VirtualCameraChannel.FormatMessageSize];
            while (true)
            {
                await pipe.ReadExactlyAsync(message, token).ConfigureAwait(false);
                if (!VirtualCameraChannel.TryReadFormat(message, out var requested)) throw new IOException("Invalid format message");
                lock (formatLock) format = requested;
                formatChanged();
            }
        }

        public void TrySend(Nv12Frame frame, int rotation, bool mirror)
        {
            var target = Format;
            if (target.IsEmpty) return;
            // Some slack (0.8) so a 30 fps phone is not throttled by a 30 fps camera app because of jitter.
            var now = clock.Elapsed.TotalMilliseconds;
            if (now - lastSentMs < 1000.0 / target.Fps * 0.8) return;
            if (Interlocked.CompareExchange(ref sending, 1, 0) != 0) return;
            lastSentMs = now;
            try
            {
                int length = VirtualCameraChannel.Nv12Size(target.Width, target.Height);
                int total = VirtualCameraChannel.FrameHeaderSize + length;
                if (buffer.Length != total) buffer = new byte[total];
                Nv12Transform.Render(frame, buffer.AsSpan(VirtualCameraChannel.FrameHeaderSize, length), target.Width, target.Height, rotation, mirror);
                VirtualCameraChannel.WriteFrameHeader(buffer, target.Width, target.Height, frame.PtsUs, length);
                _ = WriteAsync(total);
            }
            catch
            {
                Volatile.Write(ref sending, 0);
                throw;
            }
        }

        public void Dispose() => pipe.Dispose();

        private async Task WriteAsync(int total)
        {
            try
            {
                await pipe.WriteAsync(buffer.AsMemory(0, total)).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // The media source went away; ReadFormatsAsync ends and removes the client.
            }
            finally
            {
                Volatile.Write(ref sending, 0);
            }
        }
    }
}
