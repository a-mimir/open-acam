using System.Buffers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using OpenAcam.Core.Video;

namespace OpenAcam.App.Controls;

/// <summary>
/// Shows decoded frames, fitted to the control with rotation and mirroring. <see cref="SubmitFrame"/> may be
/// called from any thread: frames are converted there and only the newest one is presented.
/// </summary>
public sealed class VideoView : Control
{
    public static readonly StyledProperty<int> RotationProperty = AvaloniaProperty.Register<VideoView, int>(nameof(Rotation));

    public static readonly StyledProperty<bool> MirrorProperty = AvaloniaProperty.Register<VideoView, bool>(nameof(Mirror));

    private WriteableBitmap? bitmap;
    private BgraFrame? pending;
    private int presentQueued;

    static VideoView()
    {
        AffectsRender<VideoView>(RotationProperty, MirrorProperty);
    }

    /// <summary>Clockwise rotation in degrees: 0, 90, 180 or 270.</summary>
    public int Rotation
    {
        get => GetValue(RotationProperty);
        set => SetValue(RotationProperty, value);
    }

    public bool Mirror
    {
        get => GetValue(MirrorProperty);
        set => SetValue(MirrorProperty, value);
    }

    /// <summary>Takes ownership of <paramref name="frame"/> and disposes it.</summary>
    public void SubmitFrame(Nv12Frame frame)
    {
        BgraFrame converted;
        try
        {
            converted = BgraFrame.Rent(frame.Width, frame.Height);
            Nv12Converter.ToBgra(frame, converted.Pixels, converted.Stride);
        }
        finally
        {
            frame.Dispose();
        }
        Interlocked.Exchange(ref pending, converted)?.Return();
        if (Interlocked.Exchange(ref presentQueued, 1) == 0) Dispatcher.UIThread.Post(Present, DispatcherPriority.Render);
    }

    /// <summary>Removes the last frame, showing an empty (black) view.</summary>
    public void Clear()
    {
        Interlocked.Exchange(ref pending, null)?.Return();
        bitmap?.Dispose();
        bitmap = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Black, bounds);
        if (bitmap is null || bounds.Width <= 0 || bounds.Height <= 0) return;

        var source = new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        bool sideways = Rotation is 90 or 270;
        double contentWidth = sideways ? source.Height : source.Width;
        double contentHeight = sideways ? source.Width : source.Height;
        double scale = Math.Min(bounds.Width / contentWidth, bounds.Height / contentHeight);
        var destination = new Rect(-source.Width * scale / 2, -source.Height * scale / 2, source.Width * scale, source.Height * scale);

        // Rotate around the image center, mirror on the screen axis, then move to the control center.
        var transform = Matrix.CreateRotation(Rotation * Math.PI / 180)
            * Matrix.CreateScale(Mirror ? -1 : 1, 1)
            * Matrix.CreateTranslation(bounds.Width / 2, bounds.Height / 2);
        using (context.PushTransform(transform))
        {
            context.DrawImage(bitmap, source, destination);
        }
    }

    private unsafe void Present()
    {
        Volatile.Write(ref presentQueued, 0);
        var frame = Interlocked.Exchange(ref pending, null);
        if (frame is null) return;
        try
        {
            if (bitmap is null || bitmap.PixelSize.Width != frame.Width || bitmap.PixelSize.Height != frame.Height)
            {
                bitmap?.Dispose();
                bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }
            using (var target = bitmap.Lock())
            {
                fixed (byte* source = frame.Pixels)
                {
                    for (int row = 0; row < frame.Height; row++)
                    {
                        Buffer.MemoryCopy(
                            source + row * frame.Stride,
                            (byte*)target.Address + row * target.RowBytes,
                            target.RowBytes,
                            frame.Width * 4);
                    }
                }
            }
        }
        finally
        {
            frame.Return();
        }
        InvalidateVisual();
    }

    private sealed class BgraFrame
    {
        private BgraFrame(int width, int height, byte[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }

        public int Width { get; }

        public int Height { get; }

        public int Stride => Width * 4;

        public byte[] Pixels { get; }

        public static BgraFrame Rent(int width, int height) =>
            new(width, height, ArrayPool<byte>.Shared.Rent(width * height * 4));

        public void Return() => ArrayPool<byte>.Shared.Return(Pixels);
    }
}
