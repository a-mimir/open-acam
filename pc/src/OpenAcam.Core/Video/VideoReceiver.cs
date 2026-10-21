using System.Collections.Concurrent;
using System.Diagnostics;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Video;

/// <summary>
/// Decodes received frames on a dedicated thread (decoders are single-threaded COM objects on Windows).
/// When decoding falls behind it drops frames instead of adding latency: MJPEG just skips to newer frames,
/// H.264 skips to the next keyframe and asks the phone for one.
/// </summary>
public sealed class VideoReceiver : IDisposable
{
    private const int MaxBacklog = 3;
    private static readonly TimeSpan KeyframeRequestInterval = TimeSpan.FromMilliseconds(500);

    private readonly Func<VideoConfig, IVideoDecoder> decoderFactory;
    private readonly Action requestKeyframe;
    private readonly BlockingCollection<object> queue = new();
    private readonly Thread thread;
    private IVideoDecoder? decoder;
    private VideoConfig? config;
    private bool waitingForKeyframe;
    private long lastKeyframeRequest;

    /// <param name="decoderFactory">Called on the decoding thread whenever the stream configuration changes.</param>
    /// <param name="requestKeyframe">Asks the phone for a keyframe; called on the decoding thread.</param>
    public VideoReceiver(Func<VideoConfig, IVideoDecoder> decoderFactory, Action requestKeyframe)
    {
        this.decoderFactory = decoderFactory;
        this.requestKeyframe = requestKeyframe;
        thread = new Thread(Run) { IsBackground = true, Name = "VideoReceiver" };
        thread.Start();
    }

    /// <summary>Raised on the decoding thread. The handler owns the frame and must dispose it.</summary>
    public event Action<Nv12Frame>? FrameDecoded;

    /// <summary>Raised on the decoding thread when a decoder cannot be created or keeps failing.</summary>
    public event Action<Exception>? DecoderFailed;

    public StreamStatistics Statistics { get; } = new();

    public void Configure(VideoConfig videoConfig) => TryAdd(videoConfig);

    public void Enqueue(EncodedVideoFrame frame)
    {
        Statistics.OnReceived(frame.Data.Length);
        TryAdd(frame);
    }

    public void Dispose()
    {
        queue.CompleteAdding();
        thread.Join(TimeSpan.FromSeconds(2));
    }

    /// <summary>The network thread may deliver a last frame after <see cref="Dispose"/>; it is ignored.</summary>
    private void TryAdd(object item)
    {
        try
        {
            queue.Add(item);
        }
        catch (InvalidOperationException) when (queue.IsAddingCompleted)
        {
        }
    }

    private void Run()
    {
        try
        {
            foreach (var item in queue.GetConsumingEnumerable())
            {
                switch (item)
                {
                    case VideoConfig videoConfig:
                        Reconfigure(videoConfig);
                        break;
                    case EncodedVideoFrame frame:
                        Decode(frame);
                        break;
                }
            }
        }
        finally
        {
            decoder?.Dispose();
        }
    }

    private void Reconfigure(VideoConfig videoConfig)
    {
        decoder?.Dispose();
        decoder = null;
        config = videoConfig;
        waitingForKeyframe = videoConfig.Codec == VideoCodec.H264;
        try
        {
            decoder = decoderFactory(videoConfig);
        }
        catch (Exception e)
        {
            DecoderFailed?.Invoke(e);
        }
    }

    private void Decode(EncodedVideoFrame frame)
    {
        if (decoder is null || config is null) return;
        bool interFrame = config.Codec == VideoCodec.H264;

        if (queue.Count >= MaxBacklog && !frame.IsCodecConfig)
        {
            Statistics.OnDropped();
            if (interFrame)
            {
                waitingForKeyframe = true;
                RequestKeyframeThrottled();
            }
            return;
        }
        if (waitingForKeyframe && !frame.IsCodecConfig)
        {
            if (!frame.IsKeyframe)
            {
                Statistics.OnDropped();
                return;
            }
            waitingForKeyframe = false;
        }

        var started = Stopwatch.GetTimestamp();
        Nv12Frame? decoded;
        try
        {
            decoded = decoder.Decode(frame);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Decoding failed: {e.Message}");
            Statistics.OnDropped();
            if (interFrame)
            {
                waitingForKeyframe = true;
                RequestKeyframeThrottled();
            }
            return;
        }
        if (decoded is null) return;
        Statistics.OnDecoded(Stopwatch.GetTimestamp() - started);
        if (FrameDecoded is { } handler) handler(decoded);
        else decoded.Dispose();
    }

    private void RequestKeyframeThrottled()
    {
        var now = Environment.TickCount64;
        if (now - lastKeyframeRequest < KeyframeRequestInterval.TotalMilliseconds) return;
        lastKeyframeRequest = now;
        requestKeyframe();
    }
}
