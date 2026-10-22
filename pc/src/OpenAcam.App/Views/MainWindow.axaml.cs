using Avalonia.Controls;
using OpenAcam.App.ViewModels;
using OpenAcam.Core.Video;

namespace OpenAcam.App.Views;

public partial class MainWindow : Window
{
    private MainViewModel? viewModel;
    private bool closing;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (viewModel is not null)
        {
            viewModel.FrameReady -= OnFrameReady;
            viewModel.PreviewCleared -= OnPreviewCleared;
            viewModel.PinRequested -= OnPinRequested;
        }
        viewModel = DataContext as MainViewModel;
        if (viewModel is not null)
        {
            viewModel.FrameReady += OnFrameReady;
            viewModel.PreviewCleared += OnPreviewCleared;
            viewModel.PinRequested += OnPinRequested;
        }
    }

    /// <summary>Stops the stream and removes the adb forward before the window really closes.</summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (!closing && viewModel is not null)
        {
            e.Cancel = true;
            closing = true;
            await viewModel.DisposeAsync();
            Close();
            return;
        }
        base.OnClosing(e);
    }

    // Called on the decoding thread; VideoView converts there and presents on the UI thread.
    private void OnFrameReady(Nv12Frame frame) => Video.SubmitFrame(frame);

    private void OnPreviewCleared() => Video.Clear();

    private void OnPinRequested() => PinBox.Focus();
}
