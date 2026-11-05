using Avalonia;
using Avalonia.Markup.Xaml;

namespace OpenAcam.App.Localization;

/// <summary>
/// <c>{l:Tr Key}</c>: a localized string that follows language changes. It is a binding to an observable of
/// the translated text, so it needs no reflection and survives trimming (the release build is trimmed).
/// </summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => new TranslatedText(Key).ToBinding();

    /// <summary>Pushes the text for <see cref="Key"/> now and after every <see cref="Localizer.LanguageChanged"/>.</summary>
    private sealed class TranslatedText(string key) : IObservable<string>
    {
        public IDisposable Subscribe(IObserver<string> observer)
        {
            var localizer = Localizer.Instance;
            void Push() => observer.OnNext(localizer[key]);
            localizer.LanguageChanged += Push;
            Push();
            return new Subscription(() => localizer.LanguageChanged -= Push);
        }
    }

    private sealed class Subscription(Action unsubscribe) : IDisposable
    {
        private Action? unsubscribe = unsubscribe;

        public void Dispose() => Interlocked.Exchange(ref unsubscribe, null)?.Invoke();
    }
}
