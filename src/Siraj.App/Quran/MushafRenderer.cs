using System.Buffers.Binary;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Text;
using Siraj.App.Services;
using Siraj.Core.Quran;
using Windows.Foundation;
using Windows.UI;

namespace Siraj.App.Quran;

internal sealed class QcfFace : IDisposable
{
    private readonly CanvasFontSet _set;
    private readonly Dictionary<char, (int Index, float Advance, Rect Ink)> _glyphs = new();
    private readonly Dictionary<string, float> _shapedEm = new(StringComparer.Ordinal);
    private readonly Dictionary<int, (int LayerGlyph, Color? LayerColor)[]>? _colrLayers;

    public string FilePath { get; }
    public string FamilySpec { get; }
    public CanvasFontFace Face { get; }
    public float Ascent { get; }
    public float Descent { get; }
    public bool IsColorFont => _colrLayers != null;

    public QcfFace(string path, bool parseColorTables = false)
    {
        FilePath = path;
        _set = new CanvasFontSet(new Uri(path));
        if (_set.Fonts.Count == 0) throw new InvalidDataException($"No font in {path}");
        Face = _set.Fonts[0];
        Ascent = Face.Ascent;
        Descent = Face.Descent;
        string family = Face.FamilyNames.TryGetValue("en-us", out var en)
            ? en
            : Face.FamilyNames.Values.FirstOrDefault() ?? "";
        FamilySpec = string.IsNullOrEmpty(family) ? path : $"{path}#{family}";
        if (parseColorTables)
            _colrLayers = TryLoadColrV0(path);
    }

    private (int Index, float Advance, Rect Ink) Glyph(char c)
    {
        // Pages are built on background threads and drawn on the UI thread.
        lock (_glyphs)
        {
            if (_glyphs.TryGetValue(c, out var g)) return g;
            int index = Face.GetGlyphIndices([c])[0];
            var metrics = Face.GetGlyphMetrics([index], false)[0];
            return _glyphs[c] = (index, metrics.AdvanceWidth, metrics.DrawBounds);
        }
    }

    public float Advance(char c) => Glyph(c).Advance;

    public float Advance(string glyphs)
    {
        float total = 0;
        foreach (var c in glyphs) total += Advance(c);
        return total;
    }

    public float ShapedAdvance(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        lock (_shapedEm)
        {
            if (_shapedEm.TryGetValue(text, out float cached)) return cached;
            const float refSize = 256f;
            using var fmt = new CanvasTextFormat
            {
                FontFamily = FamilySpec,
                FontSize = refSize,
                WordWrapping = CanvasWordWrapping.NoWrap,
                Direction = CanvasTextDirection.RightToLeftThenTopToBottom,
                Options = CanvasDrawTextOptions.EnableColorFont | CanvasDrawTextOptions.NoPixelSnap,
            };
            using var tl = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), text, fmt, 8192, refSize * 4);
            float em = (float)(tl.LayoutBoundsIncludingTrailingWhitespace.Width / refSize);
            return _shapedEm[text] = em;
        }
    }

    public int Index(char c) => Glyph(c).Index;

    public (int LayerGlyph, Color? LayerColor)[]? ColorLayers(int glyphIndex) =>
        _colrLayers != null && _colrLayers.TryGetValue(glyphIndex, out var layers) ? layers : null;

    public (float Height, float Center) Ink(string glyphs)
    {
        double top = double.MaxValue, bottom = double.MinValue;
        foreach (var c in glyphs)
        {
            var ink = Glyph(c).Ink;
            if (ink.Height <= 0) continue;
            top = Math.Min(top, ink.Y);
            bottom = Math.Max(bottom, ink.Y + ink.Height);
        }
        if (top == double.MaxValue) return (0, 0);
        // Win2D DrawBounds are measured from the ascent top rather than the baseline.
        return ((float)(bottom - top), (float)((top + bottom) / 2 - Ascent));
    }

    private static Dictionary<int, (int LayerGlyph, Color? LayerColor)[]>? TryLoadColrV0(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (!TajweedFontPatch.TryFindTable(bytes, "COLR"u8, out _, out int colrOff, out int colrLen) || colrLen < 14)
                return null;
            if (!TajweedFontPatch.TryFindTable(bytes, "CPAL"u8, out _, out int cpalOff, out int cpalLen) || cpalLen < 14)
                return null;

            ushort colrVer = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(colrOff, 2));
            ushort numBase = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(colrOff + 2, 2));
            uint baseOff = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(colrOff + 4, 4));
            uint layerOff = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(colrOff + 8, 4));
            ushort numLayers = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(colrOff + 12, 2));
            if (colrVer != 0 || numBase == 0) return null;

            ushort numEntries = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cpalOff + 2, 2));
            ushort numPalettes = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cpalOff + 4, 2));
            ushort numColorRecords = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cpalOff + 6, 2));
            uint recordsRel = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(cpalOff + 8, 4));
            if (numPalettes == 0) return null;

            int firstRecord = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cpalOff + 12, 2));
            int recordsStart = cpalOff + (int)recordsRel;
            var palette = new Color[numEntries];
            for (int e = 0; e < numEntries && firstRecord + e < numColorRecords; e++)
            {
                int at = recordsStart + (firstRecord + e) * 4;
                if (at + 4 > cpalOff + cpalLen) break;
                palette[e] = Color.FromArgb(bytes[at + 3], bytes[at + 2], bytes[at + 1], bytes[at]);
            }

            int baseTableAt = colrOff + (int)baseOff;
            int layerTableAt = colrOff + (int)layerOff;
            var map = new Dictionary<int, (int LayerGlyph, Color? LayerColor)[]>(numBase);
            for (int i = 0; i < numBase; i++)
            {
                int rec = baseTableAt + i * 6;
                if (rec + 6 > colrOff + colrLen) break;
                int baseGlyph = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec, 2));
                int firstLayer = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec + 2, 2));
                int count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec + 4, 2));
                if (count <= 0 || firstLayer + count > numLayers) continue;

                var layers = new (int LayerGlyph, Color? LayerColor)[count];
                for (int k = 0; k < count; k++)
                {
                    int lrec = layerTableAt + (firstLayer + k) * 4;
                    int lg = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(lrec, 2));
                    int palIdx = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(lrec + 2, 2));
                    Color? col = palIdx == 0xFFFF || palIdx >= palette.Length ? null : palette[palIdx];
                    layers[k] = (lg, col);
                }
                map[baseGlyph] = layers;
            }
            return map;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose() => _set.Dispose();
}

internal sealed record PageLayout(
    MushafPage Page,
    QcfFace Face,
    IReadOnlyList<LayoutLine> Lines,
    float ColumnEm,
    int FirstLine,
    int LastLine,
    bool ShapedWords = false,
    float NaturalGapEm = 0f,
    float MinGapEm = 0f,
    float MaxSlotFill = 0.80f,
    float BaselineDropEm = 0f,
    string? ShapedBasmalah = null,
    bool TintMarkers = false);

internal sealed record LayoutLine(MushafLine Line, IReadOnlyList<(MushafWord Word, string Glyphs, float Em, bool IsMarker)> Words, float Em);

internal sealed record PlacedWord(MushafWord Word, string Glyphs, bool IsMarker, float Left, float Right, float Top, float Bottom, float Baseline, float[] GlyphX, float Size, float ScaleX = 1f);

internal sealed record PlacedRun(QcfFace Face, string Glyphs, float[] GlyphX, float Baseline, float Size, bool Shaped = false);

internal sealed record PlacedPage(IReadOnlyList<PlacedWord> Words, IReadOnlyList<PlacedRun> Ornaments, float Width, float Height);

internal sealed record MushafColors(Color Paper, Color Ink, Color PlayingHighlight, Color SelectedHighlight, bool IsDark)
{
    public uint InkArgb => ((uint)Ink.A << 24) | ((uint)Ink.R << 16) | ((uint)Ink.G << 8) | Ink.B;

    public static MushafColors For(string theme, string paper, bool appDark, bool black, Color accent)
    {
        bool dark = theme switch { "Dark" => true, "Light" => false, _ => appDark };
        if (dark)
        {
            return black
                ? new(Color.FromArgb(255, 0, 0, 0), Color.FromArgb(255, 255, 255, 255), Color.FromArgb(64, 0xD4, 0xAF, 0x37), WithAlpha(accent, 70), true)
                : new(Color.FromArgb(255, 0x1E, 0x1E, 0x22), Color.FromArgb(255, 0xE2, 0xE2, 0xE6), Color.FromArgb(64, 0xD4, 0xAF, 0x37), WithAlpha(accent, 70), true);
        }
        var (bg, ink) = paper switch
        {
            "White" => (Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 0x11, 0x11, 0x11)),
            "Sepia" => (Color.FromArgb(255, 0xF4, 0xEC, 0xD8), Color.FromArgb(255, 0x2C, 0x24, 0x1B)),
            _ => (Color.FromArgb(255, 0xFA, 0xF6, 0xEB), Color.FromArgb(255, 0x1E, 0x1B, 0x18)),
        };
        return new(bg, ink, Color.FromArgb(72, 0xE5, 0xC1, 0x58), WithAlpha(accent, 46), false);
    }

    private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
}

internal static class MushafRenderer
{
    private const float SideMargin = 0.045f;
    private const float DefaultMaxSlotFill = 0.80f;
    private const float BasmalahColumnFraction = 0.52f;
    private const float ShapedBasmalahColumnFraction = 0.62f;
    private const float DecoratedSlotFill = 0.94f;
    private const float BannerColumnFraction = 0.98f;
    private const int NominalLines = 15;
    private const string ShapedBasmalahText = "بِسْمِ اللّٰهِ الرَّحْمٰنِ الرَّحِیْمِ";
    private const string AmiriBasmalahText = "بِسْمِ ٱللَّهِ ٱلرَّحْمَـٰنِ ٱلرَّحِيمِ";

    public const int KeptPages = 16;

    private static readonly LinkedList<(string Path, QcfFace Face)> Faces = new();
    private static QcfFace? _basmalah, _banner, _indopak, _shamarly;
    private static readonly object Gate = new();

    public static QcfFace FaceForPath(string path, bool isColorFont = false)
    {
        lock (Gate)
        {
            var node = Faces.First;
            while (node != null)
            {
                if (string.Equals(node.Value.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    Faces.Remove(node);
                    Faces.AddFirst(node);
                    return node.Value.Face;
                }
                node = node.Next;
            }
            var face = new QcfFace(path, parseColorTables: isColorFont);
            Faces.AddFirst((path, face));
            // Evict oldest page fonts past the cache cap.
            while (Faces.Count > KeptPages)
            {
                Faces.Last!.Value.Face.Dispose();
                Faces.RemoveLast();
            }
            return face;
        }
    }

    public static QcfFace Basmalah(QuranAssets assets)
    {
        lock (Gate)
            return _basmalah ??= new QcfFace(assets.BasmalahFont);
    }

    public static QcfFace Banner()
    {
        lock (Gate)
            return _banner ??= new QcfFace(AppPaths.Asset("Quran", "quran_surah_header.ttf"));
    }

    public static QcfFace IndopakFace()
    {
        lock (Gate)
            return _indopak ??= new QcfFace(AppPaths.Asset("Quran", "indopak.ttf"));
    }

    public static QcfFace ShamarlyFace()
    {
        lock (Gate)
            return _shamarly ??= new QcfFace(AppPaths.Asset("Quran", "quran_amiri_quran.ttf"));
    }

    public static void TrimCache()
    {
        lock (Gate)
        {
            foreach (var (_, face) in Faces) face.Dispose();
            Faces.Clear();
            _basmalah?.Dispose();
            _basmalah = null;
            _banner?.Dispose();
            _banner = null;
            _indopak?.Dispose();
            _indopak = null;
            _shamarly?.Dispose();
            _shamarly = null;
        }
    }

    public static PageLayout? Build(MushafPage page, QcfGlyphs table, QuranAssets assets) =>
        BuildQcf(page, table, assets.PageFont(page.Number), isColorFont: false);

    public static PageLayout? BuildForEdition(MushafPage page, string editionId, MushafColors colors)
    {
        var resolved = MushafEditions.Resolve(editionId);
        if (MushafEditions.IsIndopak(resolved))
            return BuildShaped(page, IndopakFace(), maxSlotFill: 0.62f, baselineDropEm: 0.34f, naturalGapEm: 0.30f, minGapEm: 0.16f, basmalah: ShapedBasmalahText, tintMarkers: true);
        if (MushafEditions.IsShamarly(resolved))
            return BuildShaped(page, ShamarlyFace(), maxSlotFill: 0.48f, baselineDropEm: 0.38f, naturalGapEm: 0.28f, minGapEm: 0.15f, basmalah: AmiriBasmalahText, tintMarkers: false);

        if (MushafEditions.UsesV4Fonts(resolved))
        {
            string fontPath = App.Quran.ResolvePageFontPath(resolved, page.Number, colors.IsDark, colors.InkArgb);
            if (!File.Exists(fontPath))
                return BuildShaped(page, ShamarlyFace(), maxSlotFill: 0.50f, baselineDropEm: 0.38f, naturalGapEm: 0.28f, minGapEm: 0.15f, basmalah: AmiriBasmalahText, tintMarkers: false);
            return BuildQcf(page, App.Quran.V4Glyphs, fontPath, isColorFont: true);
        }

        return BuildQcf(page, App.Quran.Glyphs, App.Quran.Assets.PageFont(page.Number), isColorFont: false);
    }

    private static PageLayout? BuildQcf(MushafPage page, QcfGlyphs table, string fontPath, bool isColorFont)
    {
        if (!File.Exists(fontPath)) return null;
        var glyphs = table.GlyphsFor(page);
        if (glyphs == null) return null;
        var face = FaceForPath(fontPath, isColorFont);
        int i = 0;
        var lines = new List<LayoutLine>();
        foreach (var line in page.Lines.Where(l => l.Type != MushafLineType.Empty).OrderBy(l => l.LineNumber))
        {
            var words = line.Words.Select(w =>
            {
                var g = glyphs[i++];
                return (w, g, face.Advance(g), w.IsMarker || QcfGlyphs.IsAyahMarker(w.Text));
            }).ToList();
            lines.Add(new LayoutLine(line, words, words.Sum(w => w.Item3)));
        }
        var full = lines.Where(l => l.Words.Count > 0 && !l.Line.IsCentered).Select(l => l.Em).DefaultIfEmpty(0).Max();
        float column = full > 0 ? full : lines.Where(l => l.Words.Count > 0).Select(l => l.Em).DefaultIfEmpty(0).Max();
        if (column <= 0 || lines.Count == 0) return null;
        return new PageLayout(page, face, lines, column, lines.Min(l => l.Line.LineNumber), lines.Max(l => l.Line.LineNumber));
    }

    private static PageLayout? BuildShaped(
        MushafPage page,
        QcfFace face,
        float maxSlotFill,
        float baselineDropEm,
        float naturalGapEm,
        float minGapEm,
        string basmalah,
        bool tintMarkers)
    {
        var ordered = page.Lines.Where(l => l.Type != MushafLineType.Empty).OrderBy(l => l.LineNumber).ToList();
        if (ordered.Count == 0 || !ordered.Any(l => l.Words.Count > 0 || l.Type is MushafLineType.SurahName or MushafLineType.Basmallah))
            return null;

        var lines = new List<LayoutLine>(ordered.Count);
        foreach (var line in ordered)
        {
            var words = line.Words.Select(w =>
            {
                string clean = w.Text.Trim();
                bool marker = w.IsMarker || QcfGlyphs.IsAyahMarker(clean);
                float em = face.ShapedAdvance(clean);
                return (w, clean, em, marker);
            }).ToList();
            lines.Add(new LayoutLine(line, words, words.Sum(w => w.em)));
        }

        int firstLine = lines.Min(l => l.Line.LineNumber);
        int lastLine = lines.Max(l => l.Line.LineNumber);
        var full = lines.Where(l => l.Line.Type == MushafLineType.Ayah && !l.Line.IsCentered && l.Words.Count > 1).ToList();
        float widest = full.Count > 0
            ? full.Max(l => l.Em + naturalGapEm * (l.Words.Count - 1))
            : lines.Where(l => l.Words.Count > 0).Select(l => l.Em + naturalGapEm * Math.Max(0, l.Words.Count - 1)).DefaultIfEmpty(16f).Max();
        float column = lastLine - firstLine + 1 < NominalLines ? Math.Min(17.5f, Math.Max(10f, widest)) : Math.Clamp(widest, 16.0f, 19.5f);

        return new PageLayout(
            page,
            face,
            lines,
            column,
            firstLine,
            lastLine,
            ShapedWords: true,
            NaturalGapEm: naturalGapEm,
            MinGapEm: minGapEm,
            MaxSlotFill: maxSlotFill,
            BaselineDropEm: baselineDropEm,
            ShapedBasmalah: basmalah,
            TintMarkers: tintMarkers);
    }

    public static PlacedPage Place(PageLayout layout, QuranAssets assets, float width, float height)
    {
        float side = width * SideMargin;
        float column = width - 2 * side;
        int slots = Math.Max(NominalLines, layout.LastLine);
        float slotHeight = height / slots;
        float maxFill = layout.MaxSlotFill > 0 ? layout.MaxSlotFill : DefaultMaxSlotFill;
        float size = Math.Min(column / layout.ColumnEm, slotHeight * maxFill);
        float block = layout.ColumnEm * size;
        float columnRight = (width + block) / 2;
        int used = layout.LastLine - layout.FirstLine + 1;
        float topOffset = (height - used * slotHeight) / 2;
        var face = layout.Face;
        var words = new List<PlacedWord>();
        var ornaments = new List<PlacedRun>();

        foreach (var line in layout.Lines)
        {
            float slotTop = topOffset + (line.Line.LineNumber - layout.FirstLine) * slotHeight;
            float slotCenter = slotTop + slotHeight / 2;
            if (line.Line.Type == MushafLineType.SurahName && line.Line.Surah is { } surah)
            {
                var banner = Banner();
                var glyph = QcfGlyphs.SurahBanner(surah);
                float em = banner.Advance(glyph);
                if (em <= 0) continue;
                var ink = banner.Ink(glyph);
                float s = ink.Height > 0 ? Math.Min(block * BannerColumnFraction / em, slotHeight * DecoratedSlotFill / ink.Height) : block * BannerColumnFraction / em;
                ornaments.Add(new PlacedRun(banner, glyph, [(width - em * s) / 2], slotCenter - ink.Center * s, s));
            }
            else if (line.Line.Type == MushafLineType.Basmallah && line.Words.Count == 0 && layout.ShapedWords && layout.ShapedBasmalah is { } shapedBsml)
            {
                float em = face.ShapedAdvance(shapedBsml);
                if (em <= 0) continue;
                float s = Math.Min(block * ShapedBasmalahColumnFraction / em, size);
                ornaments.Add(new PlacedRun(face, shapedBsml, [(width - em * s) / 2], slotCenter + layout.BaselineDropEm * s, s, Shaped: true));
            }
            else if (line.Line.Type == MushafLineType.Basmallah && line.Words.Count == 0)
            {
                var bsml = Basmalah(assets);
                var glyphsText = QcfGlyphs.BasmalahGlyphs;
                float em = bsml.Advance(glyphsText);
                if (em <= 0) continue;
                var ink = bsml.Ink(glyphsText);
                float s = ink.Height > 0 ? Math.Min(block * BasmalahColumnFraction / em, slotHeight * DecoratedSlotFill / ink.Height) : block * BasmalahColumnFraction / em;
                float x = (width + em * s) / 2;
                var xs = new float[glyphsText.Length];
                for (int k = 0; k < glyphsText.Length; k++)
                {
                    x -= bsml.Advance(glyphsText[k]) * s;
                    xs[k] = x;
                }
                ornaments.Add(new PlacedRun(bsml, glyphsText, xs, slotCenter - ink.Center * s, s));
            }
            else if (line.Words.Count > 0 && layout.ShapedWords)
            {
                int gaps = line.Words.Count - 1;
                float markerEm = line.Words.Where(w => w.IsMarker).Sum(w => w.Em);
                float wordEm = Math.Max(0, line.Em - markerEm);
                float lineSize = size;
                float stretch = 1f;
                float gapEm;
                if (line.Line.IsCentered || gaps == 0 || wordEm <= 0)
                {
                    gapEm = layout.NaturalGapEm;
                }
                else
                {
                    stretch = Math.Clamp((layout.ColumnEm - markerEm - layout.NaturalGapEm * gaps) / wordEm, 0.88f, 1.32f);
                    float slack = layout.ColumnEm - markerEm - wordEm * stretch;
                    if (slack >= layout.MinGapEm * gaps)
                    {
                        gapEm = slack / gaps;
                    }
                    else
                    {
                        lineSize = size * layout.ColumnEm / (markerEm + wordEm * stretch + layout.MinGapEm * gaps);
                        gapEm = layout.MinGapEm;
                    }
                }
                float lineEm = markerEm + wordEm * stretch + gapEm * gaps;
                float gapPx = gapEm * lineSize;
                float x = line.Line.IsCentered || gaps == 0 ? (width + lineEm * lineSize) / 2 : columnRight;
                float baseline = slotCenter + layout.BaselineDropEm * lineSize;

                foreach (var (word, glyphs, wEm, marker) in line.Words)
                {
                    float wScale = marker ? 1f : stretch;
                    float right = x;
                    float left = right - wEm * wScale * lineSize;
                    words.Add(new PlacedWord(word, glyphs, marker, left, right, slotTop, slotTop + slotHeight, baseline, [left], lineSize, wScale));
                    x = left - gapPx;
                }
            }
            else if (line.Words.Count > 0)
            {
                float stretch = line.Line.IsCentered || line.Em <= 0 ? 1 : layout.ColumnEm / line.Em;
                float lineWidth = line.Em * stretch * size;
                float x = line.Line.IsCentered ? (width + lineWidth) / 2 : columnRight;
                float baseline = slotCenter + (face.Ascent - face.Descent) / 2 * size;
                foreach (var (word, glyphs, _, marker) in line.Words)
                {
                    float right = x;
                    var xs = new float[glyphs.Length];
                    for (int k = 0; k < glyphs.Length; k++)
                    {
                        x -= face.Advance(glyphs[k]) * stretch * size;
                        xs[k] = x;
                    }
                    words.Add(new PlacedWord(word, glyphs, marker, x, right, slotTop, slotTop + slotHeight, baseline, xs, size));
                }
            }
        }
        return new PlacedPage(words, ornaments, width, height);
    }

    public static void Draw(CanvasDrawingSession ds, PlacedPage page, PageLayout layout, MushafColors colors,
        (int Surah, int Ayah)? playing, (int Surah, int Ayah)? selected)
    {
        void Highlight((int Surah, int Ayah)? ayah, Color color)
        {
            if (ayah == null) return;
            foreach (var w in page.Words)
            {
                if (w.Word.Surah != ayah.Value.Surah || w.Word.Ayah != ayah.Value.Ayah) continue;
                float inset = (w.Bottom - w.Top) * 0.10f;
                ds.FillRoundedRectangle(new Rect(w.Left - 1, w.Top + inset, w.Right - w.Left + 2, w.Bottom - w.Top - 2 * inset), 4, 4, color);
            }
        }
        Highlight(playing, colors.PlayingHighlight);
        if (selected != playing) Highlight(selected, colors.SelectedHighlight);

        using var ink = new CanvasSolidColorBrush(ds, colors.Ink);
        Color markerTint = colors.IsDark ? Color.FromArgb(255, 0xD4, 0xAF, 0x37) : Color.FromArgb(255, 0x9E, 0x80, 0x47);
        using var markerBrush = new CanvasSolidColorBrush(ds, markerTint);

        if (layout.ShapedWords)
        {
            DrawShapedWords(ds, page, layout, ink, markerBrush);
            return;
        }

        Dictionary<Color, CanvasSolidColorBrush>? layerBrushes = layout.Face.IsColorFont ? new() : null;
        try
        {
            var glyphBuf = new CanvasGlyph[1];
            foreach (var w in page.Words)
            {
                for (int k = 0; k < w.Glyphs.Length; k++)
                {
                    DrawSingleGlyph(ds, layout.Face, w.Glyphs[k], w.GlyphX[k], w.Baseline, w.Size, glyphBuf, ink, layerBrushes);
                }
            }
            foreach (var run in page.Ornaments)
            {
                for (int k = 0; k < run.Glyphs.Length; k++)
                {
                    glyphBuf[0] = new CanvasGlyph { Index = run.Face.Index(run.Glyphs[k]), Advance = 0 };
                    ds.DrawGlyphRun(new Vector2(run.GlyphX[Math.Min(k, run.GlyphX.Length - 1)], run.Baseline), run.Face.Face, run.Size, glyphBuf, false, 0, ink);
                }
            }
        }
        finally
        {
            if (layerBrushes != null)
            {
                foreach (var b in layerBrushes.Values) b.Dispose();
            }
        }
    }

    internal static void DrawSingleGlyph(
        CanvasDrawingSession ds,
        QcfFace face,
        char ch,
        float x,
        float baseline,
        float size,
        CanvasGlyph[] glyphBuf,
        CanvasSolidColorBrush ink,
        Dictionary<Color, CanvasSolidColorBrush>? layerBrushes)
    {
        int glyphIndex = face.Index(ch);
        if (layerBrushes != null && face.ColorLayers(glyphIndex) is { Length: > 0 } layers)
        {
            foreach (var (layerGlyph, layerColor) in layers)
            {
                CanvasSolidColorBrush brush = ink;
                if (layerColor is { } col)
                {
                    if (!layerBrushes.TryGetValue(col, out var cached))
                        layerBrushes[col] = cached = new CanvasSolidColorBrush(ds, col);
                    brush = cached;
                }
                glyphBuf[0] = new CanvasGlyph { Index = layerGlyph, Advance = 0 };
                ds.DrawGlyphRun(new Vector2(x, baseline), face.Face, size, glyphBuf, false, 0, brush);
            }
            return;
        }

        glyphBuf[0] = new CanvasGlyph { Index = glyphIndex, Advance = 0 };
        ds.DrawGlyphRun(new Vector2(x, baseline), face.Face, size, glyphBuf, false, 0, ink);
    }

    private static void DrawShapedWords(
        CanvasDrawingSession ds,
        PlacedPage page,
        PageLayout layout,
        CanvasSolidColorBrush ink,
        CanvasSolidColorBrush markerBrush)
    {
        var saved = ds.Transform;
        foreach (var w in page.Words)
        {
            using var fmt = new CanvasTextFormat
            {
                FontFamily = layout.Face.FamilySpec,
                FontSize = w.Size,
                WordWrapping = CanvasWordWrapping.NoWrap,
                Direction = CanvasTextDirection.RightToLeftThenTopToBottom,
                Options = CanvasDrawTextOptions.EnableColorFont | CanvasDrawTextOptions.NoPixelSnap,
            };
            using var tl = new CanvasTextLayout(ds, w.Glyphs, fmt, 4096, w.Size * 4)
            {
                Options = CanvasDrawTextOptions.EnableColorFont | CanvasDrawTextOptions.NoPixelSnap,
            };
            float baseOffset = tl.LineMetrics.Length > 0 ? tl.LineMetrics[0].Baseline : w.Size * 0.8f;
            float drawY = w.Baseline - baseOffset;
            float naturalW = (float)tl.LayoutBoundsIncludingTrailingWhitespace.Width;
            float drawX = w.Right - naturalW;
            if (Math.Abs(w.ScaleX - 1f) > 0.004f)
            {
                ds.Transform = Matrix3x2.CreateScale(w.ScaleX, 1f, new Vector2(w.Right, w.Baseline)) * saved;
            }
            ds.DrawTextLayout(tl, drawX, drawY, layout.TintMarkers && w.IsMarker ? markerBrush : ink);
            if (Math.Abs(w.ScaleX - 1f) > 0.004f)
                ds.Transform = saved;
        }

        var glyphBuf = new CanvasGlyph[1];
        foreach (var run in page.Ornaments)
        {
            if (run.Shaped)
            {
                using var fmt = new CanvasTextFormat
                {
                    FontFamily = run.Face.FamilySpec,
                    FontSize = run.Size,
                    WordWrapping = CanvasWordWrapping.NoWrap,
                    Direction = CanvasTextDirection.RightToLeftThenTopToBottom,
                    Options = CanvasDrawTextOptions.EnableColorFont | CanvasDrawTextOptions.NoPixelSnap,
                };
                using var tl = new CanvasTextLayout(ds, run.Glyphs, fmt, 4096, run.Size * 4)
                {
                    Options = CanvasDrawTextOptions.EnableColorFont | CanvasDrawTextOptions.NoPixelSnap,
                };
                float baseOffset = tl.LineMetrics.Length > 0 ? tl.LineMetrics[0].Baseline : run.Size * 0.8f;
                float naturalW = (float)tl.LayoutBoundsIncludingTrailingWhitespace.Width;
                ds.DrawTextLayout(tl, (page.Width - naturalW) / 2f, run.Baseline - baseOffset, ink);
            }
            else
            {
                for (int k = 0; k < run.Glyphs.Length; k++)
                {
                    glyphBuf[0] = new CanvasGlyph { Index = run.Face.Index(run.Glyphs[k]), Advance = 0 };
                    ds.DrawGlyphRun(new Vector2(run.GlyphX[Math.Min(k, run.GlyphX.Length - 1)], run.Baseline), run.Face.Face, run.Size, glyphBuf, false, 0, ink);
                }
            }
        }
    }

    public static (int Surah, int Ayah)? HitTest(PlacedPage page, float x, float y)
    {
        PlacedWord? best = null;
        float bestDistance = float.MaxValue;
        foreach (var w in page.Words)
        {
            if (y < w.Top || y > w.Bottom || w.Word.Surah == null || w.Word.Ayah == null) continue;
            float d = x < w.Left ? w.Left - x : x > w.Right ? x - w.Right : 0;
            if (d < bestDistance)
            {
                bestDistance = d;
                best = w;
            }
        }
        return best != null && bestDistance < 40 ? (best.Word.Surah!.Value, best.Word.Ayah!.Value) : null;
    }
}
