using OpenAcam.Core.Protocol;
using OpenAcam.Core.Video;

namespace OpenAcam.Core.Tests;

public class VideoReceiverTests
{
    private static readonly VideoConfig H264Config = new(VideoCodec.H264, 2, 2, 30, 0);

    [Fact]
    public void H264DecodingStartsAtTheFirstKeyframe()
    {
        var decoder = new RecordingDecoder();
        using var receiver = new VideoReceiver(_ => decoder, () => { });
        var decoded = new List<long>();
        using var done = new CountdownEvent(2);
        receiver.FrameDecoded += frame =>
        {
            lock (decoded) decoded.Add(frame.PtsUs);
            frame.Dispose();
            done.Signal();
        };

        receiver.Configure(H264Config);
        receiver.Enqueue(Frame(1, FrameFlags.None));
        receiver.Enqueue(Frame(2, FrameFlags.Keyframe));
        receiver.Enqueue(Frame(3, FrameFlags.None));

        Assert.True(done.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal([2L, 3L], decoded);
    }

    [Fact]
    public void DecodeErrorsAskForAKeyframe()
    {
        var decoder = new RecordingDecoder { FailOnPts = 2 };
        using var keyframeRequested = new ManualResetEventSlim();
        using var receiver = new VideoReceiver(_ => decoder, keyframeRequested.Set);

        receiver.Configure(H264Config);
        receiver.Enqueue(Frame(1, FrameFlags.Keyframe));
        receiver.Enqueue(Frame(2, FrameFlags.None));

        Assert.True(keyframeRequested.Wait(TimeSpan.FromSeconds(5)));
    }

    private static EncodedVideoFrame Frame(long pts, FrameFlags flags) => new(pts, flags, new byte[] { 0 });

    private sealed class RecordingDecoder : IVideoDecoder
    {
        public long? FailOnPts { get; init; }

        public Nv12Frame? Decode(EncodedVideoFrame frame)
        {
            if (frame.PtsUs == FailOnPts) throw new InvalidOperationException("corrupt frame");
            return Nv12Frame.Rent(2, 2, frame.PtsUs, fullRange: false);
        }

        public void Dispose()
        {
        }
    }
}
