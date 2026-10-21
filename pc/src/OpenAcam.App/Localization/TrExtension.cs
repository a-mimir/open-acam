using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace OpenAcam.App.Localization;

/// <summary>
/// <c>{l:Tr Key}</c>: a localized string that follows language changes. It binds to
/// <see cref="Localizer.Culture"/>, so every translated text refreshes when the culture changes.
/// </summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => new ReflectionBinding
    {
        Path = nameof(Localizer.Culture),
        Source = Localizer.Instance,
        Mode = BindingMode.OneWay,
        Converter = TranslateConverter.Instance,
        ConverterParameter = Key,
    };

    private sealed class TranslateConverter : IValueConverter
    {
        public static readonly TranslateConverter Instance = new();

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            Localizer.Instance[(string)parameter!];

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
