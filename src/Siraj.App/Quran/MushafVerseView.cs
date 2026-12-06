using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Siraj.App.Services;
using Siraj.Core.Quran;
using Siraj.Core.Settings;
using Windows.UI;

namespace Siraj.App.Quran;

internal sealed class MushafVerseView : UserControl
{
    private const float PageFontScale = 0.88f;
    private const float LinePitch = 1.06f;

    private static readonly FontFamily AmiriFont = new("ms-appx:///Assets/Quran/quran_amiri.ttf#Amiri");
    private static readonly FontFamily IndopakFont = new("ms-appx:///Assets/Quran/indopak.ttf#AlQuran IndoPak by QuranWBW");

    private readonly Grid _host;
    private readonly TextBlock _fallbackBlock;
    private CanvasControl? _canvas;
    private int _surah;
    private int _ayah;
    private double _glyphFontSize = 24;
    private TextAlignment _alignment = TextAlignment.Right;
    private string? _fallbackText;
    private bool _subscribed;
    private int _loadGeneration;
    private VerseGlyphs? _verse;
    private IReadOnlyList<IReadOnlyList<VerseWord>> _wrappedLines = [];
    private float _lineHeight;

    private sealed record VerseWord(QcfFace Face, string Glyphs, float EmWidth);

    private sealed record VerseGlyphs(IReadOnlyList<VerseWord> Words, float Ascent, float Descent, string SpokenText);

    public int Surah
    {
        get => _surah;
        set
        {
            if (_surah == value) return;
            _surah = value;
            if (IsLoaded) Refresh();
        }
    }

    public int Ayah
    {
        get => _ayah;
        set
        {
            if (_ayah == value) return;
            _ayah = value;
            if (IsLoaded) Refresh();
        }
    }

    public double GlyphFontSize
    {
        get => _glyphFontSize;
        set
        {
            if (Math.Abs(_glyphFontSize - value) < 0.01) return;
            _glyphFontSize = value;
            _fallbackBlock.FontSize = value;
            UpdateLayoutFromWidth();
        }
    }

    public TextAlignment Alignment
    {
        get => _alignment;
        set
        {
            if (_alignment == value) return;
            _alignment = value;
            _fallbackBlock.TextAlignment = value;
            _canvas?.Invalidate();
        }
    }

    public string? FallbackText
    {
        get => _fallbackText;
        set
        {
            if (_fallbackText == value) return;
            _fallbackText = value;
            if (_verse == null) ApplyFallbackText();
        }
    }

    public MushafVerseView()
    {
        FlowDirection = FlowDirection.LeftToRight;
        _fallbackBlock = new TextBlock
        {
            FontFamily = AmiriFont,
            FontSize = _glyphFontSize,
            LineHeight = _glyphFontSize * 1.85,
            FlowDirection = FlowDirection.RightToLeft,
            TextAlignment = _alignment,
            TextWrapping = TextWrapping.Wrap,
        };
        _host = new Grid { FlowDirection = FlowDirection.LeftToRight };
        _host.Children.Add(_fallbackBlock);
        Content = _host;

        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
                UpdateLayoutFromWidth(e.NewSize.Width);
        };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            App.Theme.Changed += OnExternalChange;
            App.Quran.Changed += OnExternalChange;
            App.Settings.Changed += OnSettingsChanged;
            _subscribed = true;
        }
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            App.Theme.Changed -= OnExternalChange;
            App.Quran.Changed -= OnExternalChange;
            App.Settings.Changed -= OnSettingsChanged;
            _subscribed = false;
        }
        _verse = null;
        _wrappedLines = [];
        DetachCanvas();
    }

    private void OnExternalChange() => Refresh();

    private void OnSettingsChanged(AppSettings oldSettings, AppSettings newSettings)
    {
        if (oldSettings.MushafEdition != newSettings.MushafEdition ||
            oldSettings.ThemeMode != newSettings.ThemeMode ||
            oldSettings.BlackMode != newSettings.BlackMode)
        {
            Refresh();
        }
    }

    public void Refresh()
    {
        int gen = ++_loadGeneration;
        ApplyFallbackText();

        if (_surah <= 0 || _ayah <= 0 || App.Quran.Status != QuranService.State.Ready)
        {
            _verse = null;
            ShowFallback();
            return;
        }

        string edition = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
        int s = _surah;
        int a = _ayah;
        if (!MushafEditions.IsPageFontEdition(edition))
        {
            _verse = null;
            ShowFallback(edition);
            if (string.IsNullOrWhiteSpace(_fallbackText))
                LoadFallbackFromDbAsync(gen, edition, s, a);
            return;
        }

        bool isDark = App.Theme.IsDark;
        var inkColor = ThemeService.ToColor(App.Theme.Scheme.OnSurface);
        uint inkArgb = ((uint)inkColor.A << 24) | ((uint)inkColor.R << 16) | ((uint)inkColor.G << 8) | inkColor.B;

        _ = Task.Run(() =>
            {
                var glyphs = TryLoadVerseGlyphs(edition, s, a, isDark, inkArgb);
                string? dbFallback = glyphs == null && string.IsNullOrWhiteSpace(_fallbackText)
                    ? TryReadUthmaniText(s, a)
                    : null;
                return (glyphs, dbFallback);
            })
            .ContinueWith(t =>
            {
                App.Dispatcher.TryEnqueue(() =>
                {
                    if (gen != _loadGeneration || !IsLoaded) return;
                    if (t.Status == TaskStatus.RanToCompletion && t.Result.glyphs is { } loaded)
                    {
                        _verse = loaded;
                        AutomationProperties.SetName(this, loaded.SpokenText);
                        double initialHeight = MeasureVerseHeight(ActualWidth);
                        EnsureCanvas(initialHeight);
                        _fallbackBlock.Visibility = Visibility.Collapsed;
                        _canvas?.Invalidate();
                    }
                    else
                    {
                        _verse = null;
                        if (t.Status == TaskStatus.RanToCompletion && !string.IsNullOrWhiteSpace(t.Result.dbFallback))
                            _fallbackText = t.Result.dbFallback;
                        ShowFallback(edition);
                    }
                });
            }, TaskScheduler.Default);
    }

    private void LoadFallbackFromDbAsync(int gen, string edition, int surah, int ayah)
    {
        _ = Task.Run(() => TryReadUthmaniText(surah, ayah))
            .ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion || string.IsNullOrWhiteSpace(t.Result)) return;
                App.Dispatcher.TryEnqueue(() =>
                {
                    if (gen != _loadGeneration || !IsLoaded || _verse != null) return;
                    _fallbackText = t.Result;
                    ShowFallback(edition);
                });
            }, TaskScheduler.Default);
    }

    private static string? TryReadUthmaniText(int surah, int ayah)
    {
        try
        {
            return App.Quran.Database.Ayah(surah, ayah).TextUthmani;
        }
        catch
        {
            return null;
        }
    }

    private void ApplyFallbackText()
    {
        string text = _fallbackText ?? "";
        _fallbackBlock.Text = text;
        _fallbackBlock.FontSize = _glyphFontSize;
        _fallbackBlock.LineHeight = _glyphFontSize * 1.85;
        _fallbackBlock.TextAlignment = _alignment;
        _fallbackBlock.Foreground = new SolidColorBrush(ThemeService.ToColor(App.Theme.Scheme.OnSurface));
        if (!string.IsNullOrWhiteSpace(text))
            AutomationProperties.SetName(this, text);
    }

    private void ShowFallback(string? edition = null)
    {
        _fallbackBlock.FontFamily = MushafEditions.IsIndopak(edition) ? IndopakFont : AmiriFont;
        ApplyFallbackText();
        _fallbackBlock.Visibility = Visibility.Visible;
        if (_canvas != null)
            _canvas.Visibility = Visibility.Collapsed;
    }

    private void EnsureCanvas(double initialHeight)
    {
        double safeHeight = double.IsFinite(initialHeight) && initialHeight >= 28 ? initialHeight : 36;
        if (_canvas != null)
        {
            if (double.IsNaN(_canvas.Height) || Math.Abs(_canvas.Height - safeHeight) > 0.5)
                _canvas.Height = safeHeight;
            _canvas.Visibility = Visibility.Visible;
            return;
        }
        _canvas = new CanvasControl
        {
            Height = safeHeight,
            ClearColor = Microsoft.UI.Colors.Transparent,
            FlowDirection = FlowDirection.LeftToRight,
        };
        _canvas.Draw += OnDraw;
        _host.Children.Add(_canvas);
    }

    private void DetachCanvas()
    {
        if (_canvas == null) return;
        _canvas.Draw -= OnDraw;
        _host.Children.Remove(_canvas);
        _canvas.RemoveFromVisualTree();
        _canvas = null;
    }

    private double MeasureVerseHeight(double widthHint)
    {
        if (_verse == null) return 36;
        float textPx = (float)(_glyphFontSize * PageFontScale);
        float avail = (float)widthHint;
        if (!float.IsFinite(avail) || avail < 20)
            avail = Math.Max(220f, _verse.Words.Sum(w => w.EmWidth * textPx));

        var lines = new List<IReadOnlyList<VerseWord>>();
        var current = new List<VerseWord>();
        float used = 0;
        foreach (var word in _verse.Words)
        {
            float w = word.EmWidth * textPx;
            if (current.Count > 0 && used + w > avail)
            {
                lines.Add(current);
                current = [];
                used = 0;
            }
            current.Add(word);
            used += w;
        }
        if (current.Count > 0) lines.Add(current);

        _wrappedLines = lines;
        _lineHeight = (_verse.Ascent + _verse.Descent) * textPx * LinePitch;
        return Math.Clamp(Math.Ceiling(lines.Count * _lineHeight), 28, 4096);
    }

    private void UpdateLayoutFromWidth(double? widthOverride = null)
    {
        if (_verse == null || _canvas == null) return;
        double totalHeight = MeasureVerseHeight(widthOverride ?? ActualWidth);
        if (double.IsNaN(_canvas.Height) || Math.Abs(_canvas.Height - totalHeight) > 0.5)
            _canvas.Height = totalHeight;
        _canvas.Invalidate();
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_verse == null || _wrappedLines.Count == 0) return;
        var ds = args.DrawingSession;
        float width = (float)sender.ActualWidth;
        if (width <= 4) return;

        float textPx = (float)(_glyphFontSize * PageFontScale);
        var inkColor = ThemeService.ToColor(App.Theme.Scheme.OnSurface);
        using var ink = new CanvasSolidColorBrush(ds, inkColor);
        bool hasColorFont = _verse.Words.Any(w => w.Face.IsColorFont);
        Dictionary<Color, CanvasSolidColorBrush>? layerBrushes = hasColorFont ? new() : null;
        try
        {
            var glyphBuf = new CanvasGlyph[1];
            float topPad = (_lineHeight - (_verse.Ascent + _verse.Descent) * textPx) / 2f;
            for (int row = 0; row < _wrappedLines.Count; row++)
            {
                var words = _wrappedLines[row];
                float baseline = row * _lineHeight + topPad + _verse.Ascent * textPx;
                float lineWidth = words.Sum(w => w.EmWidth * textPx);
                float right = _alignment switch
                {
                    TextAlignment.Center => (width + lineWidth) / 2f,
                    TextAlignment.Left => Math.Min(width, lineWidth),
                    _ => width,
                };

                foreach (var word in words)
                {
                    float x = right;
                    for (int k = 0; k < word.Glyphs.Length; k++)
                    {
                        x -= word.Face.Advance(word.Glyphs[k]) * textPx;
                        MushafRenderer.DrawSingleGlyph(ds, word.Face, word.Glyphs[k], x, baseline, textPx, glyphBuf, ink, layerBrushes);
                    }
                    right -= word.EmWidth * textPx;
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

    private static VerseGlyphs? TryLoadVerseGlyphs(string edition, int surah, int ayah, bool isDark, uint inkArgb)
    {
        try
        {
            var db = App.Quran.Database;
            int firstPage = db.PageOf(surah, ayah);
            bool usesV4 = MushafEditions.UsesV4Fonts(edition);
            var table = usesV4 ? App.Quran.V4Glyphs : App.Quran.Glyphs;
            var words = new List<VerseWord>();
            var spoken = new List<string>();

            for (int pageNum = firstPage; pageNum <= Math.Min(firstPage + 1, QuranDatabase.PageCount); pageNum++)
            {
                string fontPath = App.Quran.ResolvePageFontPath(edition, pageNum, isDark, inkArgb);
                if (!File.Exists(fontPath)) return null;

                var page = db.Page(pageNum, edition);
                var glyphs = table.GlyphsFor(page);
                if (glyphs == null) return null;

                var face = MushafRenderer.FaceForPath(fontPath, isColorFont: usesV4);
                int idx = 0;
                bool lastInAyah = false;
                bool lastIsEnd = false;
                foreach (var line in page.Lines.Where(l => l.Type != MushafLineType.Empty).OrderBy(l => l.LineNumber))
                {
                    foreach (var w in line.Words)
                    {
                        int? wordSurah = w.Surah ?? line.Surah;
                        bool inAyah = w.Ayah == ayah && (wordSurah == null || wordSurah == surah);
                        if (inAyah)
                        {
                            string drawn = glyphs[idx];
                            words.Add(new VerseWord(face, drawn, face.Advance(drawn)));
                            if (!w.IsMarker) spoken.Add(w.Text);
                        }
                        lastInAyah = inAyah;
                        lastIsEnd = w.IsMarker;
                        idx++;
                    }
                }
                if (!lastInAyah || lastIsEnd) break;
            }

            if (words.Count == 0) return null;
            float ascent = words.Max(w => w.Face.Ascent);
            float descent = words.Max(w => w.Face.Descent);
            return new VerseGlyphs(words, ascent, descent, string.Join(" ", spoken));
        }
        catch
        {
            return null;
        }
    }
}
