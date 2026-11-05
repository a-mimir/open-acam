using System.Net.Sockets;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Connection;

/// <summary>
/// A protocol session with the phone over a byte stream (an adb forward for USB, TLS for WiFi). A background
/// loop reads messages: replies complete pending requests, video and unsolicited errors are raised as events on that loop.
/// </summary>
public sealed class PhoneConnection : IAsyncDisposable
{
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly Stream stream;
    private readonly MessageReader reader;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Lock pendingLock = new();
    private TaskCompletionSource<Capabilities>? pendingCapabilities;
    private TaskCompletionSource<StreamConfig>? pendingStart;
    private TaskCompletionSource<AudioConfig>? pendingAudio;
    private Task? readLoop;
    private Task? pingLoop;
    private long lastReceivedTicks = Environment.TickCount64;
    private int closed;

    private PhoneConnection(Stream stream)
    {
        this.stream = stream;
        reader = new MessageReader(stream);
    }

    public HelloAck Phone { get; private set; } = null!;

    public event Action<VideoConfig>? VideoConfigReceived;

    public event Action<EncodedVideoFrame>? FrameReceived;

    /// <summary>The phone's answer to <see cref="SetControlsAsync"/> and to every stream start.</summary>
    public event Action<ControlsState>? ControlsReceived;

    public event Action<EncodedAudioFrame>? AudioFrameReceived;

    /// <summary>Errors not tied to a request, such as the camera failing mid-stream.</summary>
    public event Action<PhoneException>? ErrorReceived;

    /// <summary>Raised once when the connection ends without <see cref="DisposeAsync"/> being called.</summary>
    public event Action<Exception?>? Disconnected;

    /// <exception cref="PhoneException">When the phone rejects the session (busy, unsupported version...).</exception>
    /// <exception cref="IOException">When nothing answers, for example because the phone server is not running.</exception>
    public static async Task<PhoneConnection> ConnectAsync(string host, int port, string clientName, CancellationToken cancellationToken)
    {
        var socket = CreateSocket();
        try
        {
            await socket.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        return await OpenAsync(new NetworkStream(socket, ownsSocket: true), new HelloRequest(ProtocolConstants.Version, clientName), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Runs the HELLO handshake over an open stream. The connection owns the stream, also when this fails.</summary>
    /// <exception cref="PhoneException">When the phone rejects the session (busy, PIN required...).</exception>
    public static async Task<PhoneConnection> OpenAsync(Stream stream, HelloRequest hello, CancellationToken cancellationToken)
    {
        var connection = new PhoneConnection(stream);
        try
        {
            await connection.HandshakeAsync(hello, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        connection.readLoop = Task.Run(connection.ReadLoopAsync);
        connection.pingLoop = Task.Run(connection.PingLoopAsync);
        return connection;
    }

    /// <summary>A TCP socket tuned for the stream: no Nagle delay, room for a few large frames.</summary>
    public static Socket CreateSocket() =>
        new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true, ReceiveBufferSize = 1 << 20 };

    public async Task<Capabilities> GetCapabilitiesAsync(CancellationToken cancellationToken)
    {
        var reply = NewPending(ref pendingCapabilities);
        await SendAsync(Message.Empty(MessageType.GetCapabilities), cancellationToken).ConfigureAwait(false);
        return await reply.Task.WaitAsync(RequestTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts or reconfigures the stream. Returns the configuration the phone actually uses.</summary>
    public async Task<StreamConfig> StartStreamAsync(StreamConfig request, CancellationToken cancellationToken)
    {
        var reply = NewPending(ref pendingStart);
        await SendAsync(Message.Json(MessageType.StartStream, request), cancellationToken).ConfigureAwait(false);
        return await reply.Task.WaitAsync(RequestTimeout, cancellationToken).ConfigureAwait(false);
    }

    public Task StopStreamAsync(CancellationToken cancellationToken) =>
        SendAsync(Message.Empty(MessageType.StopStream), cancellationToken);

    public Task RequestKeyframeAsync(CancellationToken cancellationToken) =>
        SendAsync(Message.Empty(MessageType.RequestKeyframe), cancellationToken);

    /// <summary>Starts (or restarts) the phone's microphone. Returns the format of the frames that follow.</summary>
    /// <exception cref="PhoneException"><see cref="ErrorCodes.MicrophoneDenied"/> or <see cref="ErrorCodes.AudioError"/>.</exception>
    public async Task<AudioConfig> StartAudioAsync(AudioRequest request, CancellationToken cancellationToken)
    {
        var reply = NewPending(ref pendingAudio);
        await SendAsync(Message.Json(MessageType.StartAudio, request), cancellationToken).ConfigureAwait(false);
        return await reply.Task.WaitAsync(RequestTimeout, cancellationToken).ConfigureAwait(false);
    }

    public Task StopAudioAsync(CancellationToken cancellationToken) =>
        SendAsync(Message.Empty(MessageType.StopAudio), cancellationToken);

    /// <summary>Changes the fields set in <paramref name="changes"/>; the phone answers with <see cref="ControlsReceived"/>.</summary>
    public Task SetControlsAsync(CameraControls changes, CancellationToken cancellationToken) =>
        SendAsync(Message.Json(MessageType.SetControls, changes), cancellationToken);

    public async ValueTask DisposeAsync()
    {
        Shutdown(reason: null, notify: false);
        foreach (var loop in new[] { readLoop, pingLoop })
        {
            if (loop is null) continue;
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The loops end with the socket; their errors no longer matter.
            }
        }
    }

    private async Task HandshakeAsync(HelloRequest hello, CancellationToken cancellationToken)
    {
        await SendAsync(Message.Json(MessageType.Hello, hello), cancellationToken).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HandshakeTimeout);
        while (true)
        {
            var message = await reader.ReadAsync(timeout.Token).ConfigureAwait(false);
            switch (message.Type)
            {
                case MessageType.HelloAck:
                    Phone = message.ReadJson<HelloAck>();
                    return;
                case MessageType.Error:
                    throw ToException(message.ReadJson<ErrorMessage>());
                case MessageType.Ping:
                    await SendAsync(message with { Type = MessageType.Pong }, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? failure = null;
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var message = await reader.ReadAsync(lifetime.Token).ConfigureAwait(false);
                Volatile.Write(ref lastReceivedTicks, Environment.TickCount64);
                await DispatchAsync(message).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            failure = e;
        }
        Shutdown(failure ?? new IOException("The phone closed the connection"), notify: true);
    }

    private async Task DispatchAsync(Message message)
    {
        switch (message.Type)
        {
            case MessageType.VideoFrame:
                FrameReceived?.Invoke(MessageCodec.ParseVideoFrame(message));
                break;
            case MessageType.VideoConfig:
                VideoConfigReceived?.Invoke(message.ReadJson<VideoConfig>());
                break;
            case MessageType.ControlsState:
                ControlsReceived?.Invoke(message.ReadJson<ControlsState>());
                break;
            case MessageType.AudioConfig:
                TakePending(ref pendingAudio)?.TrySetResult(message.ReadJson<AudioConfig>());
                break;
            case MessageType.AudioFrame:
                AudioFrameReceived?.Invoke(MessageCodec.ParseAudioFrame(message));
                break;
            case MessageType.Capabilities:
                TakePending(ref pendingCapabilities)?.TrySetResult(message.ReadJson<Capabilities>());
                break;
            case MessageType.StreamStarted:
                TakePending(ref pendingStart)?.TrySetResult(message.ReadJson<StreamConfig>());
                break;
            case MessageType.Error:
                // An error answers the pending request if there is one; otherwise it concerns the running stream.
                var error = ToException(message.ReadJson<ErrorMessage>());
                if (IsAudioError(error.Code) && TakePending(ref pendingAudio) is { } audio) audio.TrySetException(error);
                else if (TakePending(ref pendingStart) is { } start) start.TrySetException(error);
                else if (TakePending(ref pendingCapabilities) is { } capabilities) capabilities.TrySetException(error);
                else ErrorReceived?.Invoke(error);
                break;
            case MessageType.Ping:
                await SendAsync(message with { Type = MessageType.Pong }, lifetime.Token).ConfigureAwait(false);
                break;
            // PONG only refreshes lastReceivedTicks; unknown types are ignored for forward compatibility.
        }
    }

    private async Task PingLoopAsync()
    {
        using var timer = new PeriodicTimer(ProtocolConstants.PingInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false))
            {
                var silentFor = TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref lastReceivedTicks));
                if (silentFor > ProtocolConstants.Timeout)
                {
                    Shutdown(new TimeoutException($"The phone sent nothing for {silentFor.TotalSeconds:F0} s"), notify: true);
                    return;
                }
                await SendAsync(Message.Json(MessageType.Ping, new PingMessage(Environment.TickCount64)), lifetime.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Shutdown(e, notify: true);
        }
    }

    private async Task SendAsync(Message message, CancellationToken cancellationToken)
    {
        var bytes = MessageCodec.Encode(message);
        await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private void Shutdown(Exception? reason, bool notify)
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        lifetime.Cancel();
        stream.Dispose();
        FailPending(reason ?? new ObjectDisposedException(nameof(PhoneConnection)));
        if (notify) Disconnected?.Invoke(reason);
    }

    private TaskCompletionSource<T> NewPending<T>(ref TaskCompletionSource<T>? slot)
    {
        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (pendingLock)
        {
            slot?.TrySetCanceled();
            slot = source;
        }
        return source;
    }

    private TaskCompletionSource<T>? TakePending<T>(ref TaskCompletionSource<T>? slot)
    {
        lock (pendingLock)
        {
            var source = slot;
            slot = null;
            return source;
        }
    }

    private void FailPending(Exception reason)
    {
        TakePending(ref pendingCapabilities)?.TrySetException(reason);
        TakePending(ref pendingStart)?.TrySetException(reason);
        TakePending(ref pendingAudio)?.TrySetException(reason);
    }

    private static PhoneException ToException(ErrorMessage error) => new(error.Code, error.Message);

    /// <summary>Errors about the microphone; they never concern the video stream.</summary>
    public static bool IsAudioError(string code) => code is ErrorCodes.MicrophoneDenied or ErrorCodes.AudioError;
}
