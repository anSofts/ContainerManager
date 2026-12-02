using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Xunit;

namespace ContainerManager.Core.Tests;

/// <summary>Every English text has an Italian translation with the same placeholders.</summary>
public class LocalizationTests
{
    public static IEnumerable<object[]> Catalogs() =>
    [
        [typeof(Messages).Assembly, "ContainerManager.Core.Messages"],
        [typeof(UiText).Assembly, "ContainerManager.Core.UiText"],
    ];

    private static Dictionary<string, string> Read(ResourceManager manager, CultureInfo culture)
    {
        var set = manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
                  ?? throw new InvalidOperationException("Risorse mancanti per " + culture.Name);
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    private static string Placeholders(string text) =>
        string.Join(",", Regex.Matches(text, @"\{\d+\}").Select(m => m.Value).Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(Catalogs))]
    public void ItalianMatchesEnglish(System.Reflection.Assembly assembly, string baseName)
    {
        var manager = new ResourceManager(baseName, assembly);
        var english = Read(manager, CultureInfo.InvariantCulture);
        var italian = Read(manager, new CultureInfo("it"));
        Assert.NotEmpty(english);
        Assert.Empty(english.Keys.Except(italian.Keys));
        Assert.Empty(italian.Keys.Except(english.Keys));
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(text), key);
            Assert.False(string.IsNullOrWhiteSpace(italian[key]), key);
            Assert.True(Placeholders(text) == Placeholders(italian[key]), $"{key}: segnaposto diversi tra inglese e italiano");
        }
    }

    [Fact]
    public void EnglishIsTheDefaultLanguage()
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            Assert.Equal("Done.", Messages.Done);
            Assert.Equal("Local", Scope.LocalPodman);
            Assert.Contains("unreachable", Cli.Classify("docker", 1, "Cannot connect to the Docker daemon").Message);
            // A language without a translation falls back to English.
            CultureInfo.CurrentUICulture = new CultureInfo("de-DE");
            Assert.Equal("Done.", Messages.Done);
            CultureInfo.CurrentUICulture = new CultureInfo("it-IT");
            Assert.Equal("Fatto.", Messages.Done);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
