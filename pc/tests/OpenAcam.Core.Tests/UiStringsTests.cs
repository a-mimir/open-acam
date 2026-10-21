using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Tests;

/// <summary>
/// Guards the bilingual UI rule (see CLAUDE.md) by reading the app's source files: every string exists in
/// English and Spanish with the same placeholders, and every key used by the UI is defined.
/// </summary>
public partial class UiStringsTests
{
    private static readonly string AppDirectory = Path.Combine(FindSolutionDirectory(), "src", "OpenAcam.App");
    private static readonly Dictionary<string, ResxEntry> English = ReadResx("Strings.resx");
    private static readonly Dictionary<string, ResxEntry> Spanish = ReadResx("Strings.es.resx");

    [Fact]
    public void EveryStringHasASpanishTranslation()
    {
        var missing = English.Values.Where(e => !e.IsInvariant && !Spanish.ContainsKey(e.Name)).Select(e => e.Name);
        Assert.Empty(missing);
    }

    [Fact]
    public void SpanishHasNoUnknownKeys()
    {
        var unknown = Spanish.Keys.Where(key => !English.ContainsKey(key)).ToList();
        Assert.Empty(unknown);
    }

    [Fact]
    public void TranslationsKeepThePlaceholders()
    {
        var mismatched = Spanish.Values
            .Where(es => English.TryGetValue(es.Name, out var en) && !Placeholders(en.Value).SetEquals(Placeholders(es.Value)))
            .Select(es => es.Name);
        Assert.Empty(mismatched);
    }

    [Fact]
    public void KeysUsedByTheUiExist()
    {
        var used = new HashSet<string>();
        foreach (var file in Directory.EnumerateFiles(AppDirectory, "*.axaml", SearchOption.AllDirectories))
        {
            used.UnionWith(TrPattern().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value));
        }
        foreach (var file in Directory.EnumerateFiles(AppDirectory, "*.cs", SearchOption.AllDirectories))
        {
            used.UnionWith(LocalizerPattern().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value));
        }

        Assert.NotEmpty(used);
        var undefined = used.Where(key => !English.ContainsKey(key)).ToList();
        Assert.Empty(undefined);
    }

    [Fact]
    public void EveryErrorCodeHasAMessage()
    {
        var withoutMessage = typeof(ErrorCodes).GetFields()
            .Select(f => (string)f.GetValue(null)!)
            .Where(code => !English.ContainsKey($"Error_{code}"))
            .ToList();
        Assert.Empty(withoutMessage);
    }

    [Theory]
    [InlineData("back")]
    [InlineData("front")]
    [InlineData("external")]
    [InlineData("unknown")]
    public void EveryCameraFacingHasAName(string facing)
    {
        Assert.Contains($"Facing_{facing}", English.Keys);
    }

    private static HashSet<string> Placeholders(string value) =>
        PlaceholderPattern().Matches(value).Select(m => m.Groups[1].Value).ToHashSet();

    private static Dictionary<string, ResxEntry> ReadResx(string fileName) =>
        XDocument.Load(Path.Combine(AppDirectory, "Localization", fileName))
            .Root!.Elements("data")
            .Select(d => new ResxEntry(
                (string)d.Attribute("name")!,
                (string?)d.Element("value") ?? "",
                (string?)d.Element("comment") == "invariant"))
            .ToDictionary(e => e.Name);

    private static string FindSolutionDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "OpenAcam.slnx"))) return directory.FullName;
        }
        throw new DirectoryNotFoundException("OpenAcam.slnx not found above the test output directory");
    }

    [GeneratedRegex(@"\{l:Tr\s+([A-Za-z0-9_]+)\}")]
    private static partial Regex TrPattern();

    [GeneratedRegex(@"localizer(?:\[|\.Format\(|\.Contains\()\s*""([A-Za-z0-9_]+)""")]
    private static partial Regex LocalizerPattern();

    [GeneratedRegex(@"\{(\d+)(?:[:,][^}]*)?\}")]
    private static partial Regex PlaceholderPattern();

    private sealed record ResxEntry(string Name, string Value, bool IsInvariant);
}
