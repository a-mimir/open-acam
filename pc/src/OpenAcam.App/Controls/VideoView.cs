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
/// <remarks>
/// Frames shown at half their size or less are converted at half resolution (a quarter of the CPU work and
/// of the texture upload, and smoother than skipping pixels); nothing is converted while the window is minimized.
/// </remarks>
public sealed class VideoView : Control
{
    public static readonly StyledProperty<int> RotationProperty = AvaloniaProperty.Register<VideoView, int>(nameof(Rotation));

    public static readonly StyledProperty<bool> MirrorProperty = AvaloniaProperty.Register<VideoView, bool>(nameof(Mirror));

    private WriteableBitmap? bitmap;
    private BgraFrame? pending;
    private int presentQueued;
    private volatile bool halfSize;
    private volatile bool hidden = true;
    private Window? window;
    private PixelSize sourceSize;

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
            if (hidden) return;
            var size = new PixelSize(frame.Width, frame.Height);
            if (halfSize)
            {
                converted = BgraFrame.Rent(frame.Width / 2, frame.Height / 2, size);
                Nv12Converter.ToBgraHalf(frame, converted.Pixels, converted.Stride);
            }
            else
            {
                converted = BgraFrame.Rent(frame.Width, frame.Height, size);
                Nv12Converter.ToBgra(frame, converted.Pixels, converted.Stride);
            }
        }
        finally
        {
            frame.Dispose();
        }
        Interlocked.Exchange(ref pending, converted)?.Return();
        if (Interlocked.Exchange(ref presentQueued, 1) == 0) Dispatcher.UIThread.Post(Present, DispatcherPriority.Render);
    }

    /// <summary>Removes the last frame; the view is transparent, so what is behind it shows.</summary>
    public void Clear()
    {
        Interlocked.Exchange(ref pending, null)?.Return();
        bitmap?.Dispose();
        bitmap = null;
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        window = TopLevel.GetTopLevel(this) as Window;
        if (window is not null) window.PropertyChanged += OnWindowPropertyChanged;
        UpdateVisibility();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (window is not null) window.PropertyChanged -= OnWindowPropertyChanged;
        window = null;
        UpdateVisibility();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == RotationProperty) UpdateResolution();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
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
            sourceSize = frame.SourceSize;
            UpdateResolution();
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

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty) UpdateVisibility();
    }

    private void UpdateVisibility() =>
        hidden = window is null || !window.IsVisible || window.WindowState == WindowState.Minimized;

    /// <summary>Picks the conversion size for the next frames from how large the last one is drawn on screen.</summary>
    private void UpdateResolution()
    {
        if (sourceSize.Width == 0 || sourceSize.Height == 0) return;
        bool sideways = Rotation is 90 or 270;
        double contentWidth = sideways ? sourceSize.Height : sourceSize.Width;
        double contentHeight = sideways ? sourceSize.Width : sourceSize.Height;
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double scale = Math.Min(Bounds.Width / contentWidth, Bounds.Height / contentHeight) * scaling;
        halfSize = scale > 0 && scale <= 0.5;
    }

    private sealed class BgraFrame
    {
        private BgraFrame(int width, int height, PixelSize sourceSize, byte[] pixels)
        {
            Width = width;
            Height = height;
            SourceSize = sourceSize;
            Pixels = pixels;
        }

        public int Width { get; }

        public int Height { get; }

        /// <summary>Size of the decoded frame (twice the bitmap size when converted at half resolution).</summary>
        public PixelSize SourceSize { get; }

        public int Stride => Width * 4;

        public byte[] Pixels { get; }

        public static BgraFrame Rent(int width, int height, PixelSize sourceSize) =>
            new(width, height, sourceSize, ArrayPool<byte>.Shared.Rent(width * height * 4));

        public void Return() => ArrayPool<byte>.Shared.Return(Pixels);
    }
}
