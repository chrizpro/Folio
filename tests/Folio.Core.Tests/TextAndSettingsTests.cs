using Folio.Documents;
using Folio.Settings;
using Folio.Speech;

namespace Folio.CoreTests;

public sealed class PageTextLayoutTests
{
    /// <summary>"Hello world\r\nNext line" laid out as two lines of 10pt-wide characters.</summary>
    private static PageTextLayout Sample(double secondLineY = 30)
    {
        const string text = "Hello world\r\nNext line";
        var boxes = new PageRect[text.Length];
        var x = 0.0;
        var y = 10.0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\r' or '\n')
            {
                x = 0;
                y = secondLineY;
                continue;
            }
            boxes[i] = new PageRect(10 + x, y, 8, 12);
            x += 10;
        }
        return new PageTextLayout(text, boxes);
    }

    [Fact]
    public void Points_find_characters()
    {
        var layout = Sample();
        Assert.Equal(0, layout.CharAt(12, 15));
        Assert.Equal(13, layout.CharAt(12, 35));          // "N"
        Assert.Equal(-1, layout.CharAt(500, 500, nearest: false));
        Assert.Equal(10, layout.CharAt(500, 15));          // past the end of line 1 snaps to its last char
    }

    [Fact]
    public void A_selection_becomes_one_rectangle_per_line()
    {
        var rects = Sample().RectsFor(6, 17); // "world\r\nNext"
        Assert.Equal(2, rects.Count);
        Assert.Equal(new PageRect(70, 10, 48, 12), rects[0]);
        Assert.Equal(new PageRect(10, 30, 38, 12), rects[1]);
    }

    [Fact]
    public void Text_comes_out_on_one_line() => Assert.Equal("world Next", Sample().TextFor(6, 17));

    [Fact]
    public void Clean_rejoins_hyphenated_words() =>
        Assert.Equal("an example of text", PageTextLayout.Clean("an exam-\r\nple of\r\ntext"));

    [Fact]
    public void Words_and_paragraphs()
    {
        var layout = Sample();
        Assert.Equal((6, 11), layout.WordAt(8));
        Assert.Equal((0, 22), layout.ParagraphAt(2));            // close lines join
        Assert.Equal((0, 13), Sample(secondLineY: 60).ParagraphAt(2)); // a big gap splits
    }
}

public sealed class SpeechTextTests
{
    [Fact]
    public void Text_splits_into_sentences()
    {
        const string text = "First one. Second? Third! And a tail";
        var pieces = SpeechText.Pieces(text, 0, text.Length).Select(p => text[p.Start..p.End]).ToList();
        Assert.Equal(["First one.", "Second?", "Third!", "And a tail"], pieces);
    }

    [Fact]
    public void Long_sentences_break_at_spaces()
    {
        var text = string.Join(' ', Enumerable.Repeat("word", 200));
        var pieces = SpeechText.Pieces(text, 0, text.Length, maxLength: 100);
        Assert.All(pieces, p => Assert.True(p.End - p.Start <= 100));
        Assert.Equal(text.Replace(" ", ""), string.Concat(pieces.Select(p => text[p.Start..p.End])).Replace(" ", ""));
    }

    [Fact]
    public void A_range_is_respected_and_empty_bits_skipped()
    {
        const string text = "Skip. Keep this. ... Keep too. Skip.";
        var pieces = SpeechText.Pieces(text, 6, 30).Select(p => text[p.Start..p.End]).ToList();
        Assert.Equal(["Keep this.", "Keep too."], pieces);
    }
}

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "folio-settings-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Settings_round_trip_and_survive_junk()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        Assert.Equal(FolioSettings.DefaultAccent, store.Load().AccentColor);
        Assert.True(store.Save(new FolioSettings { AccentColor = "#4F8DFF", CodexModel = "m", SpeechRate = 3, Voice = "V" }));
        var loaded = store.Load();
        Assert.Equal(("#4F8DFF", "m", 3, "V"), (loaded.AccentColor, loaded.CodexModel, loaded.SpeechRate, loaded.Voice));

        File.WriteAllText(store.Path, "{ not json");
        Assert.Equal(new FolioSettings(), store.Load());
        File.WriteAllText(store.Path, """{"accentColor":"purple"}""");
        Assert.Equal(FolioSettings.DefaultAccent, store.Load().AccentColor);
    }

    [Theory]
    [InlineData("#abc", "#AABBCC")]
    [InlineData("29d3eb", "#29D3EB")]
    [InlineData("nope", null)]
    [InlineData("#12345", null)]
    public void Colours_normalize(string text, string? expected) => Assert.Equal(expected, AccentColors.Normalize(text));

    [Fact]
    public void Shades_derive_from_the_accent()
    {
        var (accent, soft, text, on) = AccentColors.Shades("#29D3EB");
        Assert.Equal("#29D3EB", accent);
        Assert.NotEqual(accent, soft);
        var (r, g, b) = AccentColors.Parse(text);
        Assert.True(r > 0x29 && g > 0xD3 && b > 0xEB - 1, "text shade is lighter");
        Assert.True(AccentColors.Parse(on).G < 0x40, "on-accent is dark");
        Assert.True(AccentColors.Parse(soft).G < 0x40, "soft fill stays dark");
    }

    [Fact]
    public void Light_shades_darken_text_and_keep_fills_pale()
    {
        var light = AccentColors.ShadesFor("#29D3EB", light: true);
        var dark = AccentColors.ShadesFor("#29D3EB", light: false);
        Assert.True(AccentColors.Parse(light.Soft).R > 0xC0, "light soft fill is pale");
        Assert.True(AccentColors.Parse(dark.Soft).R < 0x40, "dark soft fill is dark");
        Assert.True(AccentColors.Parse(light.Text).G < 0x80, "light-theme text is dark enough to read on white");
        Assert.True(AccentColors.Parse(dark.Text).G > 0xD3, "dark-theme text is lighter than the accent");
        Assert.Equal("#29D3EB", dark.Ink);
        Assert.NotEqual("#29D3EB", light.Ink);
    }

    [Theory]
    [InlineData("light", "Light")]
    [InlineData("System", "System")]
    [InlineData("dark", "Dark")]
    [InlineData(null, "Dark")]
    [InlineData("purple", "Dark")]
    public void Theme_modes_normalize(string? text, string expected) => Assert.Equal(expected, ThemeModes.Normalize(text));

    [Fact]
    public void Theme_is_saved_and_defaults_to_dark()
    {
        var store = new SettingsStore(Path.Combine(_dir, "theme.json"));
        Assert.Equal("Dark", store.Load().Theme);
        store.Save(new FolioSettings { Theme = "Light" });
        Assert.Equal("Light", store.Load().Theme);
    }
}

public sealed class RecentFilesTests
{
    private static string P(string name) => Path.GetFullPath(Path.Combine(Path.GetTempPath(), name));

    [Fact]
    public void Newest_goes_first_without_repeats_and_the_list_is_capped()
    {
        IReadOnlyList<string> list = [];
        for (var i = 0; i < 12; i++) list = RecentFiles.Add(list, P($"f{i}.pdf"));
        Assert.Equal(RecentFiles.Max, list.Count);
        Assert.Equal(P("f11.pdf"), list[0]);
        Assert.DoesNotContain(P("f0.pdf"), list);

        list = RecentFiles.Add(list, P("F5.PDF"));
        Assert.Equal(P("F5.PDF"), list[0]);
        Assert.Single(list, p => string.Equals(p, P("f5.pdf"), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(RecentFiles.Max, list.Count);

        list = RecentFiles.Remove(list, P("f5.pdf"));
        Assert.DoesNotContain(list, p => string.Equals(p, P("f5.pdf"), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Junk_from_the_settings_file_is_cleaned()
    {
        var dir = Path.Combine(Path.GetTempPath(), "folio-recent-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(store.Path, """{"recentFiles":["C:\\a.pdf","", "c:\\A.pdf", "C:\\b.pdf"]}""");
            Assert.Equal(["C:\\a.pdf", "C:\\b.pdf"], store.Load().RecentFiles);
            File.WriteAllText(store.Path, """{"recentFiles":null}""");
            Assert.Empty(store.Load().RecentFiles);

            Assert.True(store.Save(new FolioSettings { RecentFiles = ["C:\\x.pdf"] }));
            Assert.Equal(["C:\\x.pdf"], store.Load().RecentFiles);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
