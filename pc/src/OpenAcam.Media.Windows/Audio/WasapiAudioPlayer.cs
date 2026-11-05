using System.Diagnostics;
using System.Runtime.InteropServices;
using DirectN;
using DirectN.Extensions;
using DirectN.Extensions.Com;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Media.Windows.Audio;

/// <summary>
/// Plays the phone's PCM on a playback device through WASAPI shared mode, event driven, letting Windows convert
/// to the device format. A small adaptive jitter buffer keeps latency low: playback starts once the target is
/// buffered, an underrun raises the target (frames arrive in bursts, more so over WiFi), a quiet stretch lowers
/// it again, and audio beyond the target plus <see cref="Headroom"/> is dropped so bursts never pile up delay.
/// </summary>
public sealed class WasapiAudioPlayer : IDisposable
{
    private static readonly TimeSpan DeviceBuffer = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan MinTarget = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan MaxTarget = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan TargetStepUp = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan TargetStepDown = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan StableFor = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Headroom = TimeSpan.FromMilliseconds(120);

    private readonly AudioConfig format;
    private readonly string? deviceId;
    private readonly int bytesPerFrame;
    private readonly byte[] queue;
    private readonly Lock queueLock = new();
    private readonly AutoResetEvent bufferReady = new(false);
    private readonly Thread thread;
    private volatile bool running = true;
    private int queueStart;
    private int queued;
    private bool primed;
    private float peak;
    private TimeSpan target = MinTarget;
    private long lastUnderrunTicks = Environment.TickCount64;

    /// <param name="deviceId">A <see cref="AudioOutputDevice.Id"/>, or null for the default playback device.</param>
    public WasapiAudioPlayer(AudioConfig format, string? deviceId)
    {
        if (format.Codec != AudioCodecs.PcmS16Le) throw new NotSupportedException($"Unsupported audio codec {format.Codec}");
        this.format = format;
        this.deviceId = deviceId;
        bytesPerFrame = 2 * format.Channels;
        queue = new byte[BytesFor(TimeSpan.FromSeconds(1))];
        thread = new Thread(RenderLoop) { Name = "AudioRender", IsBackground = true, Priority = ThreadPriority.Highest };
        thread.Start();
    }

    /// <summary>Raised on the render thread when the device fails (for example, it was unplugged).</summary>
    public event Action<Exception>? Failed;

    /// <summary>Audio waiting to be played, in milliseconds; the device buffer adds up to 30 ms more.</summary>
    public double QueuedMilliseconds
    {
        get
        {
            lock (queueLock) return queued / (double)bytesPerFrame * 1000 / format.SampleRate;
        }
    }

    /// <summary>Times playback ran out of audio and paused to buffer again.</summary>
    public int Underruns { get; private set; }

    /// <summary>Current jitter buffer target in milliseconds.</summary>
    public double TargetMilliseconds
    {
        get
        {
            lock (queueLock) return target.TotalMilliseconds;
        }
    }

    /// <summary>Peak level of the audio received since the last read, from 0 to 1.</summary>
    public float TakePeak()
    {
        lock (queueLock)
        {
            var value = peak;
            peak = 0;
            return value;
        }
    }

    /// <summary>Queues PCM samples (in <see cref="AudioConfig"/> format). Called from the network thread.</summary>
    public void Enqueue(ReadOnlySpan<byte> pcm)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        var max = 0;
        foreach (var sample in samples) max = Math.Max(max, Math.Abs((int)sample));
        lock (queueLock)
        {
            peak = Math.Max(peak, max / 32768f);
            if (queued + pcm.Length > BytesFor(target + Headroom))
            {
                // Late audio is worse than a skip: keep only the newest part.
                var drop = queued + pcm.Length - BytesFor(target);
                drop -= drop % bytesPerFrame;
                Skip(Math.Min(drop, queued));
            }
            var free = queue.Length - queued;
            if (pcm.Length > free) pcm = pcm[^free..];
            var end = (queueStart + queued) % queue.Length;
            var first = Math.Min(pcm.Length, queue.Length - end);
            pcm[..first].CopyTo(queue.AsSpan(end));
            pcm[first..].CopyTo(queue);
            queued += pcm.Length;
        }
    }

    public void Dispose()
    {
        running = false;
        bufferReady.Set();
        thread.Join(TimeSpan.FromSeconds(2));
        bufferReady.Dispose();
    }

    private void RenderLoop()
    {
        try
        {
            ComRuntime.EnsureComInitialized();
            using var device = OpenDevice();
            device.Object.Activate(typeof(IAudioClient).GUID, CLSCTX.CLSCTX_ALL, 0, out var activated).ThrowOnError();
            using var client = ComObject.FromPointer<IAudioClient>(activated)
                ?? throw new InvalidOperationException("IAudioClient is not available");
            var wave = new WAVEFORMATEX
            {
                wFormatTag = 1, // WAVE_FORMAT_PCM
                nChannels = (ushort)format.Channels,
                nSamplesPerSec = (uint)format.SampleRate,
                nAvgBytesPerSec = (uint)(format.SampleRate * bytesPerFrame),
                nBlockAlign = (ushort)bytesPerFrame,
                wBitsPerSample = 16,
            };
            const uint flags = Constants.AUDCLNT_STREAMFLAGS_EVENTCALLBACK | Constants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                | Constants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            client.Object.Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, flags, DeviceBuffer.Ticks, 0, wave, 0).ThrowOnError();
            client.Object.SetEventHandle(bufferReady.SafeWaitHandle.DangerousGetHandle()).ThrowOnError();
            client.Object.GetBufferSize(out var bufferFrames).ThrowOnError();
            client.Object.GetService(typeof(IAudioRenderClient).GUID, out var service).ThrowOnError();
            using var render = ComObject.FromPointer<IAudioRenderClient>(service)
                ?? throw new InvalidOperationException("IAudioRenderClient is not available");
            client.Object.Start().ThrowOnError();
            try
            {
                while (running)
                {
                    bufferReady.WaitOne(200);
                    if (!running) break;
                    client.Object.GetCurrentPadding(out var padding).ThrowOnError();
                    Fill(render.Object, bufferFrames - padding);
                }
            }
            finally
            {
                client.Object.Stop();
            }
        }
        catch (Exception e) when (running)
        {
            Trace.TraceWarning($"Audio playback failed: {e.Message}");
            Failed?.Invoke(e);
        }
    }

    /// <summary>Writes up to <paramref name="frames"/> queued frames; with nothing queued the engine plays silence.</summary>
    private void Fill(IAudioRenderClient render, uint frames)
    {
        lock (queueLock)
        {
            AdaptTarget();
            if (!primed && queued < BytesFor(target)) return;
            if (primed && queued == 0)
            {
                Underruns++;
                lastUnderrunTicks = Environment.TickCount64;
                target = Min(target + TargetStepUp, MaxTarget);
            }
            primed = queued > 0;
            var count = (uint)Math.Min(frames, queued / bytesPerFrame);
            if (count == 0) return;
            render.GetBuffer(count, out var data).ThrowOnError();
            var bytes = (int)count * bytesPerFrame;
            unsafe
            {
                var target = new Span<byte>((void*)data, bytes);
                var first = Math.Min(bytes, queue.Length - queueStart);
                queue.AsSpan(queueStart, first).CopyTo(target);
                queue.AsSpan(0, bytes - first).CopyTo(target[first..]);
            }
            Skip(bytes);
            render.ReleaseBuffer(count, 0).ThrowOnError();
        }
    }

    /// <summary>After a while without underruns, try a lower latency again.</summary>
    private void AdaptTarget()
    {
        if (target <= MinTarget || Environment.TickCount64 - lastUnderrunTicks < StableFor.TotalMilliseconds) return;
        target = Max(target - TargetStepDown, MinTarget);
        lastUnderrunTicks = Environment.TickCount64;
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private void Skip(int bytes)
    {
        queueStart = (queueStart + bytes) % queue.Length;
        queued -= bytes;
    }

    private int BytesFor(TimeSpan duration) => (int)(format.SampleRate * duration.TotalSeconds) * bytesPerFrame;

    private IComObject<IMMDevice> OpenDevice()
    {
        using var enumerator = ComObject<IMMDeviceEnumerator>.CoCreate(AudioOutputs.MMDeviceEnumeratorClsid)
            ?? throw new InvalidOperationException("Core Audio is not available");
        if (deviceId is not null)
        {
            enumerator.Object.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE.DEVICE_STATE_ACTIVE, out var collection).ThrowOnError();
            using var devices = new ComObject<IMMDeviceCollection>(collection);
            devices.Object.GetCount(out var count).ThrowOnError();
            for (uint i = 0; i < count; i++)
            {
                devices.Object.Item(i, out var item).ThrowOnError();
                var device = new ComObject<IMMDevice>(item);
                if (AudioOutputs.GetId(device.Object) == deviceId) return device;
                device.Dispose();
            }
            Trace.TraceWarning($"Audio device {deviceId} is gone; using the default device");
        }
        enumerator.Object.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var fallback).ThrowOnError();
        return new ComObject<IMMDevice>(fallback);
    }
}
