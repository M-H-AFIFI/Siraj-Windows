using System.Buffers.Binary;
using Siraj.Core.Audio;
using Siraj.Core.Quran;
using Siraj.Core.Settings;
using Siraj.Core.Theme;
using Xunit;

namespace Siraj.Core.Tests;

public class Mushaf156Test
{
    private static readonly string V4GlyphTable = Path.Combine(AppContext.BaseDirectory, "reference", "qcf_v4_glyphs.txt");
    private static readonly string SampleV4Font = Path.Combine(AppContext.BaseDirectory, "reference", "QCF4_P001.ttf");

    [Fact]
    public void MushafEditionsExposeAllFivePrintsAndHelpers()
    {
        Assert.Equal(["kfgqpc_v1", "madinah_1441", "tajweed_v4", "indopak", "shamarly"], MushafEditions.All);
        Assert.False(MushafEditions.UsesV4Fonts("kfgqpc_v1"));
        Assert.True(MushafEditions.UsesV4Fonts("madinah_1441"));
        Assert.True(MushafEditions.UsesV4Fonts("tajweed_v4"));
        Assert.False(MushafEditions.UsesV4Fonts("indopak"));
        Assert.False(MushafEditions.UsesV4Fonts("shamarly"));

        Assert.True(MushafEditions.IsTajweed("tajweed_v4"));
        Assert.False(MushafEditions.IsTajweed("madinah_1441"));
        Assert.False(MushafEditions.IsTajweed("kfgqpc_v1"));

        Assert.Equal("indopak", MushafEditions.Resolve("nastaleeq"));
        Assert.Equal("madinah_1441", MushafEditions.Resolve("madinah_1441"));
        Assert.Equal("tajweed_v4", MushafEditions.Resolve("tajweed_v4"));
        Assert.Equal("shamarly", MushafEditions.Resolve("shamarly"));
        Assert.Equal("kfgqpc_v1", MushafEditions.Resolve("unknown_edition"));

        Assert.Equal(604, MushafEditions.PageCount("kfgqpc_v1"));
        Assert.Equal(604, MushafEditions.PageCount("tajweed_v4"));
        Assert.Equal(610, MushafEditions.PageCount("indopak"));
        Assert.Equal(521, MushafEditions.PageCount("shamarly"));
        Assert.Equal("tajweed_v4", MushafEditions.DbScriptType("madinah_1441"));
    }

    [Fact]
    public void TajweedRulesAndPaletteCoverAllSixteenCpalEntries()
    {
        Assert.Equal(8, TajweedRules.All.Count);
        Assert.Equal(8, TajweedRules.All.Select(r => r.LightRgb).Distinct().Count());
        Assert.Equal(8, TajweedRules.All.Select(r => r.DarkRgb).Distinct().Count());
        Assert.All(TajweedRules.All, r =>
        {
            Assert.StartsWith("tajweed_rule_", r.TitleKey);
            Assert.StartsWith("tajweed_desc_", r.DescKey);
            Assert.False(string.IsNullOrWhiteSpace(r.ArabicSample));
        });

        const uint ink = 0xFF1E1B18u;
        var colored = TajweedRules.BuildPalette(isDark: false, inkArgb: ink, inColor: true);
        Assert.Equal(Enumerable.Range(0, 16), colored.Keys.OrderBy(k => k));
        Assert.Equal(ink, colored[0]);
        Assert.Equal(ink, colored[13]);
        Assert.Equal(ink, colored[14]);
        Assert.Equal(0xFFB50000u, colored[3]);
        Assert.Equal(0xFF09B000u, colored[6]);

        var plain1441 = TajweedRules.BuildPalette(isDark: true, inkArgb: 0xFFE2E2E6u, inColor: false);
        Assert.Equal(Enumerable.Range(0, 16), plain1441.Keys.OrderBy(k => k));
        for (int entry = 0; entry < 16; entry++)
        {
            if (entry is 10 or 11 or 12)
                Assert.NotEqual(0xFFE2E2E6u, plain1441[entry]);
            else
                Assert.Equal(0xFFE2E2E6u, plain1441[entry]);
        }
    }

    [Fact]
    public void TajweedFontPatchUpdatesCpalRecordsAndOpenTypeChecksumsOnQcf4Font()
    {
        var original = File.ReadAllBytes(SampleV4Font);
        Assert.True(TajweedFontPatch.TryFindTable(original, "CPAL"u8, out int origRec, out int cpalOff, out int cpalLen));
        uint storedOrigCpalSum = BinaryPrimitives.ReadUInt32BigEndian(original.AsSpan(origRec + 4, 4));
        Assert.Equal(storedOrigCpalSum, TajweedFontPatch.ComputeTableChecksum(original.AsSpan(cpalOff, cpalLen)));

        const uint darkInk = 0xFFE2E2E6u;
        var patched = TajweedFontPatch.PatchForEdition(original, "tajweed_v4", isDark: true, inkArgb: darkInk);
        Assert.NotNull(patched);
        Assert.NotEqual(original, patched!);

        Assert.True(TajweedFontPatch.TryFindTable(patched, "CPAL"u8, out int rec, out int off, out int len));
        uint dirCpalChecksum = BinaryPrimitives.ReadUInt32BigEndian(patched.AsSpan(rec + 4, 4));
        uint actualCpalChecksum = TajweedFontPatch.ComputeTableChecksum(patched.AsSpan(off, len));
        Assert.Equal(actualCpalChecksum, dirCpalChecksum);

        // Whole-font OpenType checksum with updated head.checkSumAdjustment equals 0xB1B0AFBA.
        Assert.Equal(0xB1B0AFBAu, TajweedFontPatch.ComputeTableChecksum(patched));

        // Verify BGRA bytes in CPAL record 0 (ink 0xFFE2E2E6 -> E6 E2 E2 FF) and record 6 (ghunnah dark 0xFF4CCF78 -> 78 CF 4C FF).
        uint recordsRel = BinaryPrimitives.ReadUInt32BigEndian(patched.AsSpan(off + 8, 4));
        int firstIndex = BinaryPrimitives.ReadUInt16BigEndian(patched.AsSpan(off + 12, 2));
        int rec0 = off + (int)recordsRel + (firstIndex + 0) * 4;
        Assert.Equal([0xE6, 0xE2, 0xE2, 0xFF], patched[rec0..(rec0 + 4)]);

        int rec6 = off + (int)recordsRel + (firstIndex + 6) * 4;
        Assert.Equal([0x78, 0xCF, 0x4C, 0xFF], patched[rec6..(rec6 + 4)]);

        // Invalid/truncated input returns null without mutating input.
        Assert.Null(TajweedFontPatch.Patch([1, 2, 3], TajweedRules.BuildPalette(false, darkInk)));
    }

    [Fact]
    public void V4GlyphTableMapsContiguousSlotsFromFc41()
    {
        using var reader = new StreamReader(V4GlyphTable);
        var v4 = QcfGlyphs.LoadV4(reader);
        Assert.True(v4.IsV4);
        Assert.Equal("\uFC41", QcfGlyphs.SlotGlyph(0, v4: true));
        Assert.Equal(char.ConvertFromUtf32(0xFC41 + 187), QcfGlyphs.SlotGlyph(187, v4: true));
        Assert.Equal("", QcfGlyphs.SlotGlyph(188, v4: true));
        Assert.Equal(36, v4.SlotCountsFor(1)!.Count);
        Assert.Equal(41, v4.SlotCountsFor(2)!.Count);
    }

    [Fact]
    public void AutoScrollPaceClampsStepsAndScalesSpreads()
    {
        Assert.Equal(90, AutoScrollPace.DefaultSeconds);
        Assert.Equal([20, 30, 40, 50, 60, 75, 90, 105, 120, 150, 180, 240, 300], AutoScrollPace.Steps);
        Assert.Equal(20, AutoScrollPace.Clamp(5));
        Assert.Equal(90, AutoScrollPace.Clamp(88));
        Assert.Equal(300, AutoScrollPace.Clamp(999));

        Assert.Equal(75, AutoScrollPace.Faster(90));
        Assert.Equal(20, AutoScrollPace.Faster(20));
        Assert.Equal(105, AutoScrollPace.Slower(90));
        Assert.Equal(300, AutoScrollPace.Slower(300));

        Assert.Equal(90, AutoScrollPace.EffectiveSeconds(90, twoPageSpread: false));
        Assert.Equal(180, AutoScrollPace.EffectiveSeconds(90, twoPageSpread: true));
        Assert.Equal("1:30", AutoScrollPace.FormatPace(90));
        Assert.Equal("0:20", AutoScrollPace.FormatPace(20));
        Assert.Equal("5:00", AutoScrollPace.FormatPace(300));
    }

    [Fact]
    public void HusaryWithKidsTimingsUrlsPortraitAndProportionalFallbackAreValid()
    {
        var husaryKids = Reciters.Find("ar.husarykids");
        Assert.Equal("ar.husarykids", husaryKids.Id);
        Assert.Equal(ReciterMode.SurahSegments, husaryKids.Mode);
        Assert.True(husaryKids.IsTeacher);
        Assert.True(Reciters.Find("ar.minshawikids").IsTeacher);
        Assert.False(Reciters.Find("ar.alafasy").IsTeacher);
        Assert.Equal(2, Reciters.Teachers.Count);

        Assert.Equal("https://download.quranicaudio.com/quran/husary_muallim_kids_repeat/001.mp3", Reciters.SurahUrl(husaryKids, 1).ToString());
        Assert.Equal("https://download.quranicaudio.com/quran/husary_muallim_kids_repeat/114.mp3", Reciters.SurahUrl(husaryKids, 114).ToString());
        Assert.Equal("reciter_husary.jpg", ListeningLibrary.PortraitFiles["ar.husarykids"]);

        Assert.Equal(87, BundledReciterTimings.MappedSurahCount);
        var fatiha = BundledReciterTimings.Segments("ar.husarykids", 1);
        Assert.NotNull(fatiha);
        Assert.Equal(7, fatiha!.Count);
        Assert.Equal(240, fatiha[0].From);
        Assert.Equal(73378, fatiha[^1].To);

        var sampleAyahs = new List<Ayah>
        {
            new(1, 2, 1, "الٓمٓ", "الم", 1, 2, 1, 1, false),
            new(2, 2, 2, "ذَٰلِكَ ٱلْكِتَـٰبُ لَا رَيْبَ فِيهِ", null, 1, 2, 1, 1, false),
        };
        var fallback = BundledReciterTimings.EstimateSegments(sampleAyahs, 2, "ar.husarykids");
        Assert.Equal(2, fallback.Count);
        Assert.Equal(0, fallback[0].From);
        Assert.Equal(fallback[0].To, fallback[1].From);
        Assert.True(fallback[1].To > fallback[1].From);
    }

    [Fact]
    public void SixteenPalettesAndRefinedGlassSpecAreValid()
    {
        Assert.Equal(16, Palettes.Names.Count);
        Assert.Equal(16, Palettes.All.Count);
        Assert.Contains("White", Palettes.Names);
        Assert.Contains("Silver", Palettes.Names);
        Assert.Contains("Red", Palettes.Names);
        Assert.Contains("Colorful", Palettes.Names);
        Assert.Equal(16, Palettes.All.Select(p => p.NameKey).Distinct().Count());

        foreach (var p in Palettes.All)
        {
            var light = Palettes.Scheme(p.Id, dark: false, black: false);
            var dark = Palettes.Scheme(p.Id, dark: true, black: false);
            Assert.False(light.IsDark);
            Assert.True(dark.IsDark);

            var darkGlass = GlassSpec.For(dark, blackMode: false, finish: "Clear");
            var lightGlass = GlassSpec.For(light, blackMode: false, finish: "Clear");
            Assert.InRange(darkGlass.SpecularTopStart.A, 20, 45);
            Assert.InRange(lightGlass.SpecularTopStart.A, 100, 140);
        }

        var colorful = Palettes.Scheme("Colorful", dark: false, black: false);
        Assert.NotEqual(colorful.Primary, colorful.Secondary);
        Assert.NotEqual(colorful.Secondary, colorful.Tertiary);
    }

    [Fact]
    public void AppSettingsPersistsMushaf156PropertiesAndTwoPageAlias()
    {
        var dir = Path.Combine(Path.GetTempPath(), "siraj-mushaf-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(dir);
            Assert.Equal("kfgqpc_v1", store.Current.MushafEdition);
            Assert.True(store.Current.QuranTwoPage);
            Assert.True(store.Current.QuranPageCurl);
            Assert.Equal(90, store.Current.QuranAutoScrollSeconds);

            store.Update(s => s with
            {
                MushafEdition = "tajweed_v4",
                QuranTwoPage = false,
                QuranPageCurl = false,
                QuranAutoScrollSeconds = 120,
            });

            var reloaded = new SettingsStore(dir).Current;
            Assert.Equal("tajweed_v4", reloaded.MushafEdition);
            Assert.False(reloaded.QuranTwoPage);
            Assert.False(reloaded.QuranSpread);
            Assert.False(reloaded.QuranPageCurl);
            Assert.Equal(120, reloaded.QuranAutoScrollSeconds);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
