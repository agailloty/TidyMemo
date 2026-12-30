using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using TidyMemo.Services;
using Xunit;

namespace TidyMemo.Tests;

public sealed class LocalizationTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TidyMemo.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate TidyMemo.sln");
    }

    private static Dictionary<string, string> LoadAxamlStrings(string path)
    {
        var doc = XDocument.Load(path);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var el in doc.Root!.Elements())
        {
            var key = el.Attribute(x + "Key")?.Value;
            if (!string.IsNullOrWhiteSpace(key))
                result[key] = el.Value;
        }
        return result;
    }

    [Fact]
    public void EnglishAndFrenchResourceDictionariesHaveExactKeyParityAndNoEmDashes()
    {
        var root = FindRepoRoot();
        var enPath = Path.Combine(root, "TidyMemo", "Views", "Resources", "Lang.en.axaml");
        var frPath = Path.Combine(root, "TidyMemo", "Views", "Resources", "Lang.fr.axaml");

        var en = LoadAxamlStrings(enPath);
        var fr = LoadAxamlStrings(frPath);

        Assert.NotEmpty(en);
        var missingInFr = en.Keys.Except(fr.Keys).ToList();
        var missingInEn = fr.Keys.Except(en.Keys).ToList();

        Assert.Empty(missingInFr);
        Assert.Empty(missingInEn);

        foreach (var kv in en.Concat(fr))
            Assert.DoesNotContain("\u2014", kv.Value);
    }

    [Fact]
    public void LocalizationServiceSwitchesLanguagesLiveAndFiresEvent()
    {
        var loc = LocalizationService.Instance;
        var raised = 0;
        EventHandler handler = (_, _) => raised++;
        loc.LanguageChanged += handler;
        try
        {
            loc.ApplyLanguage("en");
            Assert.Equal("en", loc.ResolvedLanguage);
            Assert.False(loc.IsFrench);
            Assert.Equal("Ready", loc.Get("Status.Ready"));
            Assert.DoesNotContain("\u2014", loc.Get("Window.Title.Home"));

            loc.ApplyLanguage("fr");
            Assert.Equal("fr", loc.ResolvedLanguage);
            Assert.True(loc.IsFrench);
            Assert.Equal("Prêt", loc.Get("Status.Ready"));
            Assert.DoesNotContain("\u2014", loc.Get("Window.Title.Home"));

            Assert.Equal(2, raised);
        }
        finally
        {
            loc.LanguageChanged -= handler;
            loc.ApplyLanguage("auto");
        }
    }
}
