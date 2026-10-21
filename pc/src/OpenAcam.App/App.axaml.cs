using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using OpenAcam.App.Localization;
using OpenAcam.App.Settings;
using OpenAcam.App.ViewModels;
using OpenAcam.App.Views;

namespace OpenAcam.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var store = new SettingsStore();
            var settings = store.Load();
            Localizer.Instance.Apply(Localizer.ParseLanguage(settings.Language));
            desktop.MainWindow = new MainWindow { DataContext = new MainViewModel(store, settings) };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
