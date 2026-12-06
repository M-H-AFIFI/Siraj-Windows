using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Siraj.App.Controls;
using Siraj.App.Quran;
using Siraj.App.Services;
using Siraj.Core.Hijri;
using Siraj.Core.Prayer;
using Siraj.Core.Quran;
using Siraj.Core.Text;
using Windows.ApplicationModel.DataTransfer;

namespace Siraj.App.Views;

public sealed partial class PrayerPage : Page
{
    private sealed record RowParts(
        Border Row, Border Indicator, Border Badge, ContentControl BadgeContent, TextBlock Name,
        TextBlock Time, TextBlock Iqama, Button Bell, SirajVectorIcon BellIcon);

    private readonly Dictionary<PrayerType, RowParts> _rows = new();
    private readonly Dictionary<PrayerType, (bool IsFocus, bool Past, uint PrimaryKey, bool IsDark)> _rowMarkState = new();
    private readonly MoonDisc _moon = new();
    private bool _entered;
    private bool _subscribed;
    private string _lastDynamicKey = "";

    public PrayerPage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        Kit.Lift(MoonCard);

        BuildRows();
        MoonHost.Child = _moon;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, e) => Arrange(e.NewSize.Width);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            App.Clock.DayChanged += Refresh;
            App.Clock.Tick += RefreshMarks;
            App.Theme.Changed += OnThemeChanged;
            App.Settings.Changed += OnSettings;
            App.Quran.Changed += OnQuranChanged;
            App.Journal.Changed += OnQuranChanged;
            _subscribed = true;
        }
        Refresh();
        if (App.Quran.Status == QuranService.State.Ready && App.Quran.LoadedDatabase == null)
        {
            _ = Task.Run(() => { _ = App.Quran.Database.Surahs(); })
                .ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!IsLoaded) return;
                    _lastDynamicKey = "";
                    Refresh();
                }), TaskScheduler.Default);
        }
        if (!_entered)
        {
            _entered = true;
            Kit.PopIn(PrimaryColumn, 0);
            Kit.PopIn(Side, 1);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            App.Clock.DayChanged -= Refresh;
            App.Clock.Tick -= RefreshMarks;
            App.Theme.Changed -= OnThemeChanged;
            App.Settings.Changed -= OnSettings;
            App.Quran.Changed -= OnQuranChanged;
            App.Journal.Changed -= OnQuranChanged;
            _subscribed = false;
        }
    }

    private void OnThemeChanged()
    {
        _lastDynamicKey = "";
        _rowMarkState.Clear();
        Refresh();
    }

    private void OnQuranChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        _lastDynamicKey = "";
        Refresh();
    });

    private void OnSettings(Core.Settings.AppSettings old, Core.Settings.AppSettings updated) => DispatcherQueue.TryEnqueue(() =>
    {
        _lastDynamicKey = "";
        Refresh();
    });

    private void Arrange(double width)
    {
        bool wide = width >= 860;
        LeftColumn.Width = new GridLength(1.12, GridUnitType.Star);
        RightColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(Side, wide ? 1 : 0);
        Grid.SetRow(Side, wide ? 0 : 1);
    }

    private void BuildRows()
    {
        Rows.Children.Clear();
        _rows.Clear();
        _rowMarkState.Clear();
        var types = Enum.GetValues<PrayerType>();
        for (int i = 0; i < types.Length; i++)
        {
            var type = types[i];
            if (i > 0)
            {
                Rows.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(54, 1, 12, 1),
                    Background = Kit.B("SirajDividerBrush"),
                    Opacity = 0.55,
                });
            }

            var indicator = new Border
            {
                Width = 3, Height = 20, CornerRadius = new CornerRadius(1.5),
                Background = Kit.B("SirajPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(-4, 0, 0, 0), Opacity = 0,
            };
            var badgeContent = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            var badge = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(10),
                Background = Kit.B("SirajGlassPillBrush"),
                Child = badgeContent,
            };
            var name = new TextBlock { Style = (Style)Application.Current.Resources["SirajBody"], FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
            var iqama = Kit.Tabular(new TextBlock { Style = (Style)Application.Current.Resources["SirajCaption"], FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            var time = Kit.Tabular(new TextBlock { Style = (Style)Application.Current.Resources["SirajBody"], FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var bellIcon = SirajVectorIcon.Make("notifications", 15, Kit.B("SirajPrimaryBrush"));
            var bell = new Button
            {
                Width = 32, Height = 32, Padding = new Thickness(0), CornerRadius = new CornerRadius(10),
                Margin = new Thickness(8, 0, 0, 0), Tag = type, Content = bellIcon,
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                UseSystemFocusVisuals = false,
            };
            bell.Click += OnBell;

            var grid = new Grid { ColumnSpacing = 11, Padding = new Thickness(10, 9, 8, 9) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(indicator);
            Grid.SetColumn(badge, 1);
            grid.Children.Add(badge);
            Grid.SetColumn(name, 2);
            grid.Children.Add(name);
            Grid.SetColumn(iqama, 3);
            grid.Children.Add(iqama);
            Grid.SetColumn(time, 4);
            grid.Children.Add(time);
            Grid.SetColumn(bell, 5);
            grid.Children.Add(bell);

            var row = new Border
            {
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Colors.Transparent),
                Child = grid,
            };
            var rowType = type;
            row.PointerEntered += (_, _) =>
            {
                if (App.Clock.Focus?.Type != rowType)
                    row.Background = new SolidColorBrush(ThemeService.ToColor(App.Theme.Scheme.OnSurface, 0.04f));
            };
            row.PointerExited += (_, _) =>
            {
                if (App.Clock.Focus?.Type != rowType)
                    row.Background = new SolidColorBrush(Colors.Transparent);
            };
            Rows.Children.Add(row);
            _rows[type] = new RowParts(row, indicator, badge, badgeContent, name, time, iqama, bell, bellIcon);
        }
    }

    private void OnBell(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PrayerType type })
            App.Settings.Update(s => s.WithAlert(type, !s.AlertOn(type)));
    }

    private void Refresh()
    {
        var loc = Loc.Current;
        var settings = App.Settings.Current;
        var clock = App.Clock;
        bool eastern = Digits.UseEastern(settings.NumeralSystem, loc.Language);

        var place = clock.Place;
        var today = place?.Today(clock.Now) ?? DateOnly.FromDateTime(DateTime.Now);
        TimesTitle.Text = loc["today"];
        DateText.Text = HijriText.Gregorian(today, loc.Language, eastern, loc.Language == "en" ? "ddd, MMM d" : "d MMMM yyyy");
        MethodText.Text = CalculationMethods.ById(settings.CalculationMethod)?.Name(loc.Language) ?? "";

        foreach (var (type, r) in _rows)
        {
            var prayer = clock.Day?.Times.FirstOrDefault(t => t.Type == type);
            r.Name.Text = prayer != null ? loc.PrayerName(prayer) : loc.PrayerName(type);
            r.Time.Text = prayer != null ? loc.Time(prayer.Time) : "--:--";
            r.Iqama.Text = prayer?.Iqama is { } iq ? $"{loc["iqama"]} {loc.Time(iq)}" : "";
            bool on = settings.AlertOn(type);
            r.BellIcon.IconKey = on ? "notifications" : "notifications_off";
            r.BellIcon.Brush = Kit.B(on ? "SirajPrimaryBrush" : "SirajOnSurfaceVariantBrush");
            r.Bell.Background = on ? Kit.B("SirajPrimarySoftBrush") : new SolidColorBrush(Colors.Transparent);
            r.Bell.Opacity = on ? 1.0 : 0.45;
            ToolTipService.SetToolTip(r.Bell, loc.Format("dashboard_adhan_toggle", loc.PrayerName(type)));
            AutomationProperties.SetName(r.Bell, loc.Format("dashboard_adhan_toggle", loc.PrayerName(type)));
        }

        var khatma = App.Journal.Current.Khatma;
        string khatmaKey = khatma == null ? "none" : $"{khatma.StartDate}:{khatma.TargetDays}:{khatma.CompletedDays.Count}";
        string dynKey = $"{today}|{eastern}|{settings.ShowContinueReadingOnHome}|{settings.MushafEdition}|{settings.LastRead?.Page}:{settings.LastRead?.Surah}:{settings.LastRead?.Ayah}|{settings.Bookmarks.Count}|{khatmaKey}|{App.Quran.Status}|{App.Quran.FontsGeneration}|{App.Theme.Scheme.Primary}|{App.Theme.IsDark}|{App.Theme.IsGlass}";
        if (dynKey != _lastDynamicKey)
        {
            _lastDynamicKey = dynKey;
            BuildDynamicCards(today, eastern);
        }

        var moon = MoonPhase.At(clock.Now);
        _moon.Phase = moon;
        var hijriToday = HijriCalendars.Current.ToHijri(today);
        MoonTitle.Text = HijriText.Format(hijriToday, loc.Language, eastern);
        MoonPhaseText.Text = loc[MoonDisc.NameKey(moon.Name)];
        MoonText.Text = MoonDisc.Line(loc, moon, today, eastern);
        MoonChevron.IconKey = loc.IsRtl ? "chevron_left" : "chevron_right";

        RefreshMarks();
    }

    private void BuildDynamicCards(DateOnly today, bool eastern)
    {
        var s = App.Settings.Current;
        DynamicPrimarySlot.Children.Clear();
        DailyCardsSlot.Children.Clear();

        var upcoming = IslamicOccasions.Upcoming(today, HijriCalendars.Current).FirstOrDefault();
        if (upcoming != null && upcoming.DaysUntil <= 30)
            DynamicPrimarySlot.Children.Add(BuildOccasionBanner(upcoming, eastern));

        if (s.ShowContinueReadingOnHome)
            DailyCardsSlot.Children.Add(BuildContinueReadingCard(today));

        DailyCardsSlot.Children.Add(BuildDailyAyahCard(today));
    }

    private static UIElement BuildOccasionBanner(DatedOccasion occ, bool eastern)
    {
        var loc = Loc.Current;
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Kit.OccasionBadge(occ.Occasion.Id, 40, occ.IsToday));

        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Kit.Text(occ.Occasion.Title(loc.Language), "SirajHeading", 14.5));
        texts.Children.Add(Kit.Text(HijriText.Gregorian(occ.Date, loc.Language, eastern, "d MMMM yyyy"), "SirajCaption", 12));
        Grid.SetColumn(texts, 1);
        row.Children.Add(texts);

        string badge = occ.DaysUntil switch
        {
            0 => loc["calendar_countdown_today"],
            1 => loc["calendar_countdown_tomorrow"],
            _ => loc.Plural("calendar_countdown_days_left", occ.DaysUntil, loc.Number(occ.DaysUntil)),
        };
        var pill = Kit.Pill(badge, occ.IsToday ? "SirajPrimaryBrush" : "SirajGoldSoftBrush", occ.IsToday ? "SirajOnPrimaryBrush" : "SirajGoldBrush");
        Grid.SetColumn(pill, 2);
        row.Children.Add(pill);

        return Kit.CardButton(row, () => App.MainWindowInstance?.Navigate("calendar", drillIn: true), occ.Occasion.Title(loc.Language), padding: new Thickness(16, 13, 16, 13));
    }

    private static UIElement BuildContinueReadingCard(DateOnly today)
    {
        var loc = Loc.Current;
        var last = App.Settings.Current.LastRead;
        string edition = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
        int totalPages = MushafEditions.PageCount(edition);
        int page = Math.Clamp(last?.Page ?? 1, 1, totalPages);
        int surahNum = last?.Surah ?? 1;
        int ayahNum = last?.Ayah ?? 1;
        int juz = QuranDatabase.JuzOfPage(Math.Min(page, QuranDatabase.PageCount));
        string surahName = MediaHubService.SurahTitle(surahNum, loc.Language);

        var stack = new StackPanel { Spacing = 14 };
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Kit.Text(loc[last != null ? "quran_continue_reading" : "quran_reading"], "SirajCaption", 12, bold: true, brush: Kit.B("SirajPrimaryBrush")));
        left.Children.Add(Kit.Text(last != null ? surahName : loc["quran_start_journey"], "SirajHeading", 18));
        if (last != null)
            left.Children.Add(Kit.Tabular(Kit.Text(loc.Format("last_read_where", loc.Number(ayahNum), loc.Number(page), loc.Number(juz)), "SirajCaption", 12.5)));
        top.Children.Add(left);

        var arrowCircle = new Border
        {
            Width = 38, Height = 38, CornerRadius = new CornerRadius(19),
            Background = Kit.B("SirajPrimarySoftBrush"), VerticalAlignment = VerticalAlignment.Center,
            Child = Kit.Icon(loc.IsRtl ? "arrow_back" : "arrow_forward", 17, Kit.B("SirajPrimaryBrush")),
        };
        Grid.SetColumn(arrowCircle, 1);
        top.Children.Add(arrowCircle);
        stack.Children.Add(top);

        var progressRow = new Grid { ColumnSpacing = 10 };
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        double fraction = (double)page / totalPages;
        string pctLabel = loc.Digitize($"{Math.Round(fraction * 100):0}%");
        if (App.Journal.Current.Khatma is { } khatma)
        {
            var summary = KhatmaPlanner.Summarize(khatma, today);
            fraction = summary.Progress;
            pctLabel = $"{loc.Number(summary.CompletedDays)}/{loc.Number(summary.TargetDays)}";
        }

        var bar = Kit.Bar(fraction * 100, 100, "SirajPrimaryBrush");
        bar.VerticalAlignment = VerticalAlignment.Center;
        progressRow.Children.Add(bar);
        var pctTb = Kit.Tabular(Kit.Text(pctLabel, "SirajCaption", 12, bold: true));
        Grid.SetColumn(pctTb, 1);
        progressRow.Children.Add(pctTb);
        stack.Children.Add(progressRow);

        return Kit.CardButton(stack, () =>
        {
            if (App.Quran.Status == QuranService.State.Ready && last != null)
                App.MainWindowInstance?.OpenReader(new ReaderArgs(last.Page, (last.Surah, last.Ayah)));
            else
                App.MainWindowInstance?.Navigate("quran");
        }, loc["quran_continue_reading"], padding: new Thickness(20, 16, 20, 16));
    }

    private static UIElement BuildDailyAyahCard(DateOnly today)
    {
        var loc = Loc.Current;
        var v = DailyAyah.ForDay(today);
        var stack = new StackPanel { Spacing = 12 };

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Kit.Text(loc["ayah_of_the_day"], "SirajCaption", 12, bold: true, brush: Kit.B("SirajPrimaryBrush")));
        var refPill = Kit.Pill($"{v.SurahName(loc.Language)}{loc.Sep}{loc.Format("quran_ayah_label", loc.Number(v.Ayah))}", "SirajGlassPillBrush", "SirajOnSurfaceVariantBrush");
        Grid.SetColumn(refPill, 1);
        head.Children.Add(refPill);
        stack.Children.Add(head);

        var verseView = new MushafVerseView
        {
            Surah = v.Surah,
            Ayah = v.Ayah,
            GlyphFontSize = 23,
            FallbackText = v.Arabic,
            Alignment = TextAlignment.Right,
        };
        stack.Children.Add(verseView);

        string tr = v.Translation(loc.Language);
        if (!string.IsNullOrEmpty(tr))
            stack.Children.Add(Kit.Text(tr, "SirajCaption", 13));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        var copyBtn = Ui.Button(loc["quran_action_copy"], () =>
        {
            var pkg = new DataPackage();
            pkg.SetText($"{v.Arabic}\n{(string.IsNullOrEmpty(tr) ? "" : tr + "\n")}- {v.SurahName(loc.Language)} ({v.Surah}:{v.Ayah})");
            Clipboard.SetContent(pkg);
        });
        copyBtn.Padding = new Thickness(12, 5, 12, 5);
        actions.Children.Add(copyBtn);
        if (App.Quran.Status == QuranService.State.Ready)
        {
            var openBtn = Ui.Button(loc["open_quran"], () => App.MainWindowInstance?.OpenReader(new ReaderArgs(v.Page, (v.Surah, v.Ayah))));
            openBtn.Padding = new Thickness(12, 5, 12, 5);
            actions.Children.Add(openBtn);
        }
        stack.Children.Add(actions);

        return Kit.Card(stack, new Thickness(20, 16, 20, 16));
    }

    private void RefreshMarks()
    {
        var clock = App.Clock;
        var focus = clock.Focus;
        var now = clock.Now;
        var scheme = App.Theme.Scheme;
        uint primaryKey = (uint)(scheme.Primary.A << 24 | scheme.Primary.R << 16 | scheme.Primary.G << 8 | scheme.Primary.B);
        foreach (var (type, r) in _rows)
        {
            bool isFocus = focus?.Type == type;
            var prayer = clock.Day?.Times.FirstOrDefault(t => t.Type == type);
            bool past = prayer != null && !isFocus && prayer.Time < now && !(type == PrayerType.Fajr && prayer.Time.Date != now.Date);
            var markKey = (isFocus, past, primaryKey, scheme.IsDark);
            if (_rowMarkState.TryGetValue(type, out var prev) && prev == markKey)
                continue;
            _rowMarkState[type] = markKey;

            r.Row.Background = isFocus ? Kit.B("SirajPrimarySoftBrush") : new SolidColorBrush(Colors.Transparent);
            r.Row.BorderBrush = isFocus ? Kit.B("SirajPrimaryBorderBrush") : new SolidColorBrush(Colors.Transparent);
            r.Indicator.Opacity = isFocus ? 1.0 : 0.0;
            r.Badge.Background = isFocus ? Kit.B("SirajPrimaryBrush") : Kit.B("SirajGlassPillBrush");
            r.BadgeContent.Content = past
                ? Kit.Icon("check", 15, Kit.B("SirajPrimaryBrush"))
                : new PrayerGlyph { Prayer = type, Width = 19, Height = 19, Brush = Kit.B(isFocus ? "SirajOnPrimaryBrush" : "SirajPrimaryBrush") };

            var fg = Kit.B(isFocus ? "SirajPrimaryBrush" : "SirajOnSurfaceBrush");
            r.Name.Foreground = fg;
            r.Name.FontWeight = isFocus ? FontWeights.SemiBold : FontWeights.Normal;
            r.Time.Foreground = isFocus ? Kit.B("SirajPrimaryBrush") : Kit.B("SirajOnSurfaceBrush");
            r.Time.FontWeight = isFocus ? FontWeights.Bold : FontWeights.SemiBold;
            r.Row.Opacity = past ? 0.58 : 1.0;
        }
    }

    private void OnCalendar(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) =>
        App.MainWindowInstance?.Navigate("calendar", drillIn: true);
}
