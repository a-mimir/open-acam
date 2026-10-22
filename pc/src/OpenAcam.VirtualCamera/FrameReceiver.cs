using System.IO.Pipes;

namespace OpenAcam.VirtualCamera;

/// <summary>
/// Pipe client to the OpenACam app. While the stream runs, a background thread keeps the connection, tells the
/// app which format the camera app selected, and keeps the newest frame for <see cref="TryCopyLatest"/>.
/// </summary>
internal sealed class FrameReceiver : IDisposable
{
    private const int ConnectTimeoutMs = 500;
    private const int RetryDelayMs = 500;
    /// <summary>After this long without frames (app closed, phone unplugged) the placeholder is shown.</summary>
    private const long StaleAfterMs = 1_500;

    private readonly Lock gate = new();
    private readonly AutoResetEvent frameArrived = new(false);
    private Thread? thread;
    private NamedPipeClientStream? pipe;
    private volatile bool running;
    private VideoFormat requested;
    private byte[]? latest;
    private byte[]? spare;
    private VideoFormat latestFormat;
    private long latestTicks;

    public void Start(VideoFormat format)
    {
        lock (gate)
        {
            requested = format;
            latest = null;
            if (running)
            {
                SendFormat(pipe, format);
                return;
            }
            running = true;
            thread = new Thread(Run) { IsBackground = true, Name = "OpenAcamFrameReceiver" };
            thread.Start();
        }
    }

    public void Stop()
    {
        Thread? stopping;
        lock (gate)
        {
            if (!running) return;
            running = false;
            SendFormat(pipe, default);
            pipe?.Dispose();
            stopping = thread;
            thread = null;
        }
        stopping?.Join(TimeSpan.FromSeconds(2));
    }

    /// <summary>True while the app keeps sending frames.</summary>
    public bool IsReceiving
    {
        get
        {
            lock (gate) return latest is not null && Environment.TickCount64 - latestTicks <= StaleAfterMs;
        }
    }

    /// <summary>Waits until a new frame arrives or <paramref name="timeoutMs"/> passes.</summary>
    public void WaitForFrame(int timeoutMs) => frameArrived.WaitOne(timeoutMs);

    /// <summary>Copies the newest frame if it is recent and has the requested format.</summary>
    public unsafe bool TryCopyLatest(VideoFormat format, byte* destination, int pitch)
    {
        lock (gate)
        {
            if (latest is null || latestFormat.Width != format.Width || latestFormat.Height != format.Height) return false;
            if (Environment.TickCount64 - latestTicks > StaleAfterMs) return false;
            fixed (byte* source = latest)
            {
                Nv12Copy.Rows(source, format.Width, destination, pitch, format.Width, format.Height);
            }
            return true;
        }
    }

    public void Dispose()
    {
        Stop();
        frameArrived.Dispose();
    }

    private void Run()
    {
        var header = new byte[VirtualCameraChannel.FrameHeaderSize];
        while (running)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", VirtualCameraChannel.PipeName, PipeDirection.InOut);
                client.Connect(ConnectTimeoutMs);
                lock (gate)
                {
                    if (!running) return;
                    pipe = client;
                    SendFormat(client, requested);
                }
                Log.Write("Connected to the OpenACam app");
                ReadFrames(client, header);
            }
            catch (Exception e) when (running)
            {
                if (e is not TimeoutException) Log.Write($"Frame pipe: {e.Message}");
                Thread.Sleep(RetryDelayMs);
            }
            catch (Exception)
            {
                // Stopping: the pipe was closed on purpose.
            }
            finally
            {
                lock (gate) pipe = null;
            }
        }
    }

    private void ReadFrames(NamedPipeClientStream client, byte[] header)
    {
        while (running)
        {
            client.ReadExactly(header);
            if (!VirtualCameraChannel.TryReadFrameHeader(header, out var width, out var height, out var length))
            {
                throw new InvalidDataException("Invalid frame header from the OpenACam app");
            }
            var buffer = spare is { } reusable && reusable.Length == length ? reusable : new byte[length];
            client.ReadExactly(buffer);
            lock (gate)
            {
                spare = latest;
                latest = buffer;
                latestFormat = new VideoFormat(width, height, requested.Fps);
                latestTicks = Environment.TickCount64;
            }
            frameArrived.Set();
        }
    }

    /// <summary>Best effort: the app learns the format on the next connection if this write fails.</summary>
    private static void SendFormat(NamedPipeClientStream? client, VideoFormat format)
    {
        if (client is not { IsConnected: true }) return;
        try
        {
            var message = new byte[VirtualCameraChannel.FormatMessageSize];
            VirtualCameraChannel.WriteFormat(message, format);
            client.Write(message);
            client.Flush();
        }
        catch (IOException)
        {
        }
    }
}
