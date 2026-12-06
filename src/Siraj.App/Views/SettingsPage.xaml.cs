using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Siraj.App.Controls;
using Siraj.App.Services;
using Siraj.App.Theme;
using Siraj.Core.Adhan;
using Siraj.Core.Audio;
using Siraj.Core.Hijri;
using Siraj.Core.Places;
using Siraj.Core.Prayer;
using Siraj.Core.Quran;
using Siraj.Core.Settings;
using Siraj.Core.Theme;

namespace Siraj.App.Views;

public sealed partial class SettingsPage : Page
{
    private int _activeTab;
    private StackPanel? _tabSlot;
    private TextBlock? _placeText;
    private TextBlock? _locateStatus;
    private ContentControl? _swatches;
    private ContentControl? _sceneGridSlot;
    private ContentControl? _previewSlot;
    private LiveBackdropControl? _previewBackdrop;
    private ContentControl? _voicePortraitSlot;
    private TextBlock? _voiceStatus;
    private Button? _listen;
    private ContentControl? _v4FontsSlot;
    private double _v4Progress;
    private ContentControl? _updateStatusSlot;
    private bool _subscribed;
    private bool _unloaded;
    private bool _thumbsComplete;
    private int _sceneGen;

    public SettingsPage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        BuildShell();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _unloaded = false;
        if (!_subscribed)
        {
            App.Settings.Changed += OnSettingsChanged;
            App.Adhan.PlayingChanged += OnPlaying;
            VoiceDownloads.Changed += UpdateVoiceStatus;
            App.Updates.StateChanged += RefreshUpdateCard;
            App.Quran.Changed += RefreshV4FontsSlot;
            _subscribed = true;
        }
        if (_activeTab == 0 && !_thumbsComplete) BuildSceneGrid();
        if (_activeTab == 2) RefreshV4FontsSlot();
        if (_activeTab == 3) RefreshUpdateCard();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;
        _sceneGen++;
        if (_subscribed)
        {
            App.Settings.Changed -= OnSettingsChanged;
            App.Adhan.PlayingChanged -= OnPlaying;
            VoiceDownloads.Changed -= UpdateVoiceStatus;
            App.Updates.StateChanged -= RefreshUpdateCard;
            App.Quran.Changed -= RefreshV4FontsSlot;
            _subscribed = false;
        }
    }

    private static AppSettings S => App.Settings.Current;
    private static void Set(Func<AppSettings, AppSettings> change) => App.Settings.Update(change);

    private void OnSettingsChanged(AppSettings old, AppSettings updated) => DispatcherQueue.TryEnqueue(() =>
    {
        if (old.Location != updated.Location) UpdatePlace();
        if (_activeTab == 0)
        {
            if (old.Palette != updated.Palette) BuildSwatches();
            if (old.Palette != updated.Palette || old.LiveScene != updated.LiveScene ||
                old.LiveBackground != updated.LiveBackground || old.LiveIntensity != updated.LiveIntensity ||
                old.LiveSkySync != updated.LiveSkySync || old.GlassUi != updated.GlassUi ||
                old.GlassFinish != updated.GlassFinish || old.ThemeMode != updated.ThemeMode ||
                old.BlackMode != updated.BlackMode)
            {
                BuildPreviewCard();
                BuildSceneGrid();
            }
        }
        else if (_activeTab == 1)
        {
            if (old.AdhanVoice != updated.AdhanVoice || old.FajrAdhan != updated.FajrAdhan)
            {
                UpdateVoiceStatus();
                UpdateVoicePortrait();
            }
            if (old.CalculationMethod != updated.CalculationMethod || old.Madhab != updated.Madhab || old.HijriMethod != updated.HijriMethod)
                BuildActiveTab(animate: false);
        }
        else if (_activeTab == 2)
        {
            if (old.MushafEdition != updated.MushafEdition)
                RefreshV4FontsSlot();
        }
    });

    private void BuildShell()
    {
        var loc = Loc.Current;
        ReleasePreview();
        Body.Children.Clear();

        var header = new Grid { ColumnSpacing = 16, Margin = new Thickness(2, 0, 2, 2) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var title = Ui.Text(loc["settings_title"], "SirajTitle");
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);

        var tabs = Ui.Segments<int>(
        [
            (0, loc["settings_tab_appearance"]),
            (1, loc["settings_tab_prayer"]),
            (2, loc["settings_tab_quran"]),
            (3, loc["settings_tab_system"]),
        ], _activeTab, idx =>
        {
            if (_activeTab == idx) return;
            _activeTab = idx;
            Scroller.ChangeView(null, 0, null, disableAnimation: true);
            BuildActiveTab(animate: true);
        });
        tabs.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(tabs, 1);
        header.Children.Add(tabs);
        Body.Children.Add(header);

        _tabSlot = new StackPanel { Spacing = 6 };
        Body.Children.Add(_tabSlot);
        BuildActiveTab(animate: false);
    }

    private void ReleasePreview()
    {
        _previewBackdrop?.ReleaseSwapChain();
        _previewBackdrop = null;
        _previewSlot = null;
        _swatches = null;
        _sceneGridSlot = null;
        _placeText = null;
        _locateStatus = null;
        _voicePortraitSlot = null;
        _voiceStatus = null;
        _listen = null;
        _v4FontsSlot = null;
        _updateStatusSlot = null;
        _sceneGen++;
    }

    private void BuildActiveTab(bool animate)
    {
        if (_tabSlot == null) return;
        ReleasePreview();
        _tabSlot.Children.Clear();

        switch (_activeTab)
        {
            case 0:
                BuildAppearanceTab(_tabSlot);
                break;
            case 1:
                BuildPrayerTab(_tabSlot);
                break;
            case 2:
                BuildQuranTab(_tabSlot);
                break;
            default:
                BuildSystemTab(_tabSlot);
                break;
        }

        if (animate)
            Kit.AnimateIn(_tabSlot, 0, 6, 1f, 110);
    }

    private void BuildAppearanceTab(StackPanel host)
    {
        var loc = Loc.Current;

        _previewSlot = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 8) };
        BuildPreviewCard();
        host.Children.Add(_previewSlot);

        _swatches = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        BuildSwatches();

        host.Children.Add(Ui.SectionWithIcon(loc["live_theme_appearance_title"], "palette"));
        host.Children.Add(Ui.Card(
            Ui.Row(loc["live_theme_mode_title"], loc["win_dark_mode_desc"],
                Ui.Segments<string>([("System", loc["live_theme_mode_system"]), ("Light", loc["live_theme_mode_light"]), ("Dark", loc["live_theme_mode_dark"])],
                    S.ThemeMode, v => Set(s => s with { ThemeMode = v }))),
            Ui.Row(loc["live_theme_classic_palettes_title"], loc["live_theme_classic_palettes_desc"], _swatches, stack: true),
            Ui.Row(loc["live_theme_amoled_title"], loc["live_theme_amoled_desc"],
                Ui.Toggle(S.BlackMode, v => Set(s => s with { BlackMode = v }))),
            Ui.Row(loc["appearance_glass_ui"], loc["appearance_glass_ui_desc"],
                Ui.Toggle(S.GlassUi, v => Set(s => s with { GlassUi = v }))),
            Ui.Row(loc["live_theme_glass_style_title"], loc["appearance_glass_mesh_desc"],
                Ui.Segments<string>(
                [
                    ("Clear", loc["live_theme_glass_style_clear"]),
                    ("Satin", loc["live_theme_glass_style_satin"]),
                    ("Frosted", loc["live_theme_glass_style_frosted"]),
                ], S.GlassFinish, v => Set(s => s with { GlassFinish = v })))));

        _sceneGridSlot = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        BuildSceneGrid();

        host.Children.Add(Ui.SectionWithIcon(loc["live_theme_section_title"], "nights_stay"));
        host.Children.Add(Ui.Card(
            Ui.Row(loc["live_theme_live_bg_title"], loc["live_theme_live_bg_desc"],
                Ui.Toggle(S.LiveBackground, v => Set(s => s with { LiveBackground = v }))),
            Ui.Row(loc["live_theme_section_title"], loc["live_theme_stage_tap_hint"], _sceneGridSlot, stack: true),
            Ui.Row(loc["live_theme_intensity_title"], loc["live_theme_intensity_desc"],
                Ui.Segments<string>(
                [
                    ("Subtle", loc["live_theme_intensity_subtle"]),
                    ("Balanced", loc["live_theme_intensity_balanced"]),
                    ("Vivid", loc["live_theme_intensity_vivid"]),
                ], S.LiveIntensity, v => Set(s => s with { LiveIntensity = v }))),
            Ui.Row(loc["live_theme_sky_sync_title"], loc["live_theme_sky_sync_desc"],
                Ui.Toggle(S.LiveSkySync, v => Set(s => s with { LiveSkySync = v }))),
            Ui.Row(loc["settings_reduce_motion"], loc["win_motion_desc"],
                Ui.Toggle(S.ReduceMotion, v => Set(s => s with { ReduceMotion = v })))));
    }

    private void BuildPrayerTab(StackPanel host)
    {
        var loc = Loc.Current;

        host.Children.Add(Ui.SectionWithIcon(loc["settings_location"], "location_on"));
        _placeText = Ui.Text("", "SirajHeading");
        _locateStatus = Ui.Text("", "SirajCaption");
        var search = new AutoSuggestBox
        {
            PlaceholderText = loc["settings_search_city_hint"],
            QueryIcon = SirajVectorIcon.MakePathIcon("search"),
            MinWidth = 280,
        };
        search.TextChanged += (box, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            box.ItemsSource = string.IsNullOrWhiteSpace(box.Text) ? null
                : Cities.Search(box.Text).Take(12).Select(c => new CityItem(c)).ToList();
        };
        search.SuggestionChosen += (box, args) =>
        {
            if (args.SelectedItem is CityItem item)
            {
                LocationService.Use(Place.FromCity(item.City), manual: true, recommendMethod: true);
                box.Text = "";
                box.ItemsSource = null;
            }
        };
        search.QuerySubmitted += (box, args) =>
        {
            var city = args.ChosenSuggestion is CityItem chosen ? chosen.City : Cities.Search(args.QueryText).FirstOrDefault();
            if (city == null) return;
            LocationService.Use(Place.FromCity(city), manual: true, recommendMethod: true);
            box.Text = "";
            box.ItemsSource = null;
        };
        var detect = Ui.Button(loc["win_location_detect"], async () => await Detect());
        var placeRow = new StackPanel { Spacing = 4, Padding = new Thickness(20, 16, 20, 16) };
        placeRow.Children.Add(_placeText);
        placeRow.Children.Add(_locateStatus);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(search);
        actions.Children.Add(detect);
        placeRow.Children.Add(actions);
        host.Children.Add(Ui.Card(placeRow));
        UpdatePlace();

        host.Children.Add(Ui.SectionWithIcon(loc["settings_prayer_calculation"], "nav_prayer"));
        var methods = CalculationMethods.All.Select(m => (m.Id, m.Name(loc.Language))).ToList();
        var method = Ui.Choice<string>(methods, CalculationMethods.CanonicalId(S.CalculationMethod), v => Set(s => s with { CalculationMethod = v }), 290);
        var methodInfo = CalculationMethods.ById(S.CalculationMethod);
        var calcRows = new List<UIElement>
        {
            Ui.Row(loc["settings_calc_method_title"],
                methodInfo != null ? loc.Format("settings_calc_used_in", methodInfo.Where(loc.Language)) : loc["settings_calc_method_desc"], method),
            Ui.Row(loc["settings_calc_madhab_title"], loc["settings_calc_madhab_desc"],
                Ui.Segments<string>([("Shafi", loc["settings_asr_standard"]), ("Hanafi", loc["settings_asr_hanafi"])], S.Madhab,
                    v => Set(s => s with { Madhab = v }))),
        };
        if (CalculationMethods.NeedsHighLatitudeRule(S.Location?.Latitude))
        {
            calcRows.Add(Ui.Row(loc["settings_calc_high_latitude_title"], loc["settings_calc_high_latitude_desc"],
                Ui.Choice<string>([("MiddleOfTheNight", loc["high_latitude_middle_of_the_night"]),
                    ("SeventhOfTheNight", loc["high_latitude_one_seventh"]), ("TwilightAngle", loc["high_latitude_angle_based"])],
                    S.HighLatitudeRule, v => Set(s => s with { HighLatitudeRule = v }))));
        }
        calcRows.Add(BuildOffsetsRow());
        host.Children.Add(Ui.Card([.. calcRows]));

        host.Children.Add(Ui.SectionWithIcon(loc["settings_reminders"], "notifications"));
        host.Children.Add(Ui.Card(BuildAlerts().ToArray()));

        host.Children.Add(Ui.SectionWithIcon(loc["hijri_setting_title"], "hijri_calendar"));
        var country = S.Location?.Country;
        var region = HijriRegion.ForCountry(country);
        string source = loc[region.Method switch
        {
            HijriMethod.Egypt => "hijri_source_egypt",
            HijriMethod.Turkey => "hijri_source_turkey",
            HijriMethod.Mabims => "hijri_source_mabims",
            HijriMethod.Sighting or HijriMethod.NakedEye => "hijri_source_sighting",
            _ => "hijri_source_umm_al_qura"
        }];
        host.Children.Add(Ui.Card(
            Ui.Row(loc["hijri_calendar_heading"], S.HijriMethod == HijriCalendars.MethodUmmAlQura
                    ? loc["hijri_mode_umm_al_qura_body"] : loc.Format("hijri_mode_auto_body", source),
                Ui.Segments<string>([(HijriCalendars.MethodAuto, loc["hijri_mode_auto"]), (HijriCalendars.MethodUmmAlQura, loc["hijri_mode_umm_al_qura"])],
                    S.HijriMethod, v => Set(s => s with { HijriMethod = v }))),
            Ui.Row(loc["hijri_adjust_title"], loc["hijri_adjust_body"],
                Ui.Choice<int>([(-2, loc["hijri_adjust_minus_two"]), (-1, loc["hijri_adjust_minus_one"]), (0, loc["hijri_adjust_none"]),
                    (1, loc["hijri_adjust_plus_one"]), (2, loc["hijri_adjust_plus_two"])], S.HijriAdjustment,
                    v => Set(s => s with { HijriAdjustment = v }), 200))));
    }

    private void BuildQuranTab(StackPanel host)
    {
        var loc = Loc.Current;

        var editions = MushafEditions.All.Select(id => (id, loc[MushafEditions.NameKey(id)])).ToList();
        var editionPicker = Ui.Choice<string>(editions, MushafEditions.Resolve(S.MushafEdition),
            v => Set(s => s with { MushafEdition = v }), 250);

        _v4FontsSlot = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        RefreshV4FontsSlot();

        var paceOptions = AutoScrollPace.Steps
            .Select(sec => (sec, loc.Digitize(AutoScrollPace.FormatPace(sec))))
            .ToList();
        var pacePicker = Ui.Choice<int>(paceOptions, AutoScrollPace.Clamp(S.QuranAutoScrollSeconds),
            v => Set(s => s with { QuranAutoScrollSeconds = v }), 140);

        host.Children.Add(Ui.SectionWithIcon(loc["mushaf_edition_label"], "nav_quran"));
        host.Children.Add(Ui.Card(
            Ui.Row(loc["mushaf_edition_label"], null, editionPicker),
            _v4FontsSlot,
            Ui.Row(loc["reader_page_curl_title"], loc["reader_page_curl_desc"],
                Ui.Toggle(S.QuranPageCurl, v => Set(s => s with { QuranPageCurl = v }))),
            Ui.Row(loc["win_two_pages"], null,
                Ui.Toggle(S.QuranSpread, v => Set(s => s with { QuranSpread = v }))),
            Ui.Row(loc["reader_auto_scroll_pace"], null, pacePicker),
            Ui.Row(loc["settings_show_last_bookmark"], loc["settings_show_last_bookmark_desc"],
                Ui.Toggle(S.ShowContinueReadingOnHome, v => Set(s => s with { ShowContinueReadingOnHome = v })))));

        var reciterOptions = Reciters.All.Select(r => (r.Id, r.Name(loc.Language))).ToList();
        var reciterPicker = Ui.Choice<string>(reciterOptions, Reciters.Find(S.ReciterId).Id,
            v => Set(s => s with { ReciterId = v }), 270);

        host.Children.Add(Ui.SectionWithIcon(loc["listen_reciters_title"], "quick_listen"));
        host.Children.Add(Ui.Card(
            Ui.Row(loc["listen_reciters_title"], null, reciterPicker),
            Ui.Row(loc["reader_continue_surah"], null,
                Ui.Toggle(S.QuranContinuous, v => Set(s => s with { QuranContinuous = v })))));
    }

    private void RefreshV4FontsSlot()
    {
        if (_v4FontsSlot == null) return;
        string edition = MushafEditions.Resolve(S.MushafEdition);
        if (!MushafEditions.UsesV4Fonts(edition) || App.Quran.IsEditionReady(edition))
        {
            _v4FontsSlot.Visibility = Visibility.Collapsed;
            _v4FontsSlot.Content = null;
            return;
        }

        _v4FontsSlot.Visibility = Visibility.Visible;
        var loc = Loc.Current;
        bool downloading = App.Quran.IsDownloadingEdition(edition);
        int pct = (int)Math.Round(_v4Progress * 100);
        var control = downloading
            ? (FrameworkElement)Kit.Pill(loc.Format("mushaf_fonts_downloading", loc.Number(pct)), "SirajPrimarySoftBrush", "SirajPrimaryBrush")
            : Ui.Button(loc["mushaf_fonts_download_btn"], () =>
            {
                _v4Progress = 0;
                var prog = new Progress<double>(p =>
                {
                    _v4Progress = p;
                    RefreshV4FontsSlot();
                });
                _ = App.Quran.DownloadEditionFontsAsync(edition, prog);
                RefreshV4FontsSlot();
            }, primary: true);

        _v4FontsSlot.Content = Ui.Row(loc["mushaf_fonts_download_title"], loc["mushaf_fonts_download_desc"], control);
    }

    private void BuildSystemTab(StackPanel host)
    {
        var loc = Loc.Current;

        host.Children.Add(Ui.SectionWithIcon(loc["settings_section_language"], "translate"));
        host.Children.Add(Ui.Card(
            Ui.Row(loc["settings_language"], null,
                Ui.Choice<string>([("en", "English"), ("ar", "العربية"), ("tr", "Türkçe"), ("ur", "اردو")], S.Language,
                    v => Set(s => s with { Language = v }), 200)),
            Ui.Row(loc["settings_numeral_system"], loc["settings_numeral_desc"],
                Ui.Segments<string>([("Auto", loc["settings_numeral_auto"]), ("Arabic", "١٢٣"), ("Western", "123")], S.NumeralSystem,
                    v => Set(s => s with { NumeralSystem = v }))),
            Ui.Row(loc["settings_hour_format"], null,
                Ui.Segments<string>([("System", loc["settings_hour_system"]), ("12", loc["settings_hour_12_sample"]), ("24", loc["settings_hour_24_sample"])],
                    S.HourFormat, v => Set(s => s with { HourFormat = v })))));

        host.Children.Add(Ui.SectionWithIcon(loc["win_settings_windows"], "desktop_windows"));
        host.Children.Add(Ui.Card(
            Ui.Row(loc["win_start_with_windows"], loc["win_start_with_windows_desc"],
                Ui.Toggle(S.StartWithWindows, v => Set(s => s with { StartWithWindows = v }))),
            Ui.Row(loc["win_close_to_tray"], loc["win_close_to_tray_desc"],
                Ui.Toggle(S.CloseToTray, v => Set(s => s with { CloseToTray = v }))),
            Ui.Row(loc["win_nav_widgets"], null,
                Ui.Button(loc["win_nav_widgets"], () => App.MainWindowInstance?.Navigate("widgets")))));

        host.Children.Add(Ui.SectionWithIcon(loc["win_update_section"], "system_update"));
        _updateStatusSlot = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        RefreshUpdateCard();
        host.Children.Add(Ui.Card(
            Ui.Row(loc["win_update_auto"], loc["win_update_auto_desc"],
                Ui.Toggle(S.AutoCheckUpdates, v => Set(s => s with { AutoCheckUpdates = v }))),
            _updateStatusSlot));

        host.Children.Add(Ui.SectionWithIcon(loc["settings_support_header"], "info"));
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.2.0";
        host.Children.Add(Ui.Card(
            Ui.Row(loc["win_about_windows"], loc.Format("about_version", loc.Digitize(version)), null),
            Ui.Row(loc["win_privacy_note"], null, null),
            Ui.Row(loc["win_open_logs"], null, Ui.Button(loc["win_open_logs"], () =>
            {
                Directory.CreateDirectory(AppPaths.Logs);
                _ = Windows.System.Launcher.LaunchFolderPathAsync(AppPaths.Logs);
            }))));
    }

    private void RefreshUpdateCard()
    {
        if (_updateStatusSlot == null || App.Updates == null) return;
        var loc = Loc.Current;
        var snap = App.Updates.Snapshot;
        string currentVer = $"v{loc.Digitize(App.Updates.CurrentVersion.ToString())}";
        string arch = App.Updates.Architecture;

        var container = new StackPanel { Padding = new Thickness(20, 14, 20, 14), Spacing = 10 };
        var topRow = new Grid { ColumnSpacing = 16 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

        switch (snap.State)
        {
            case UpdateState.Checking:
                left.Children.Add(Ui.Text(loc["win_update_checking"]));
                left.Children.Add(Ui.Text($"{currentVer} · {arch}", "SirajCaption"));
                actions.Children.Add(new ProgressRing { Width = 20, Height = 20, IsActive = true });
                break;

            case UpdateState.UpToDate:
                left.Children.Add(Ui.Text(loc.Format("win_update_up_to_date", currentVer)));
                left.Children.Add(Ui.Text($"{currentVer} · {arch}", "SirajCaption"));
                actions.Children.Add(Ui.Button(loc["win_update_check"], () => _ = App.Updates.CheckAsync(manual: true)));
                break;

            case UpdateState.Available when snap.Release is { } rel:
            {
                string nextVer = $"v{loc.Digitize(rel.Version.ToString())}";
                left.Children.Add(Ui.Text(loc.Format("win_update_available_title", nextVer)));
                left.Children.Add(Ui.Text(loc["win_update_available_body"], "SirajCaption"));
                actions.Children.Add(Ui.Button(loc["win_update_now"], () => _ = App.Updates.DownloadAndInstallAsync(), primary: true));
                break;
            }

            case UpdateState.Downloading when snap.Release is { } rel:
            {
                string nextVer = $"v{loc.Digitize(rel.Version.ToString())}";
                string pct = snap.TotalBytes > 0 ? loc.Digitize($"{(int)Math.Round(snap.Progress * 100)}%") : "";
                left.Children.Add(Ui.Text(loc.Format("win_update_downloading", nextVer, pct)));
                if (snap.TotalBytes > 0)
                {
                    double dlMb = snap.DownloadedBytes / (1024.0 * 1024.0);
                    double totMb = snap.TotalBytes / (1024.0 * 1024.0);
                    left.Children.Add(Ui.Text(loc.Digitize($"{dlMb:0.0} / {totMb:0.0} MB"), "SirajCaption"));
                }
                actions.Children.Add(Ui.Button(loc["win_update_cancel"], () => App.Updates.CancelDownload()));
                break;
            }

            case UpdateState.Verifying:
                left.Children.Add(Ui.Text(loc["win_update_verifying"]));
                actions.Children.Add(new ProgressRing { Width = 20, Height = 20, IsActive = true });
                break;

            case UpdateState.ReadyToInstall when snap.Release is { } rel:
            {
                string nextVer = $"v{loc.Digitize(rel.Version.ToString())}";
                left.Children.Add(Ui.Text(loc.Format("win_update_ready_title", nextVer)));
                left.Children.Add(Ui.Text(loc["win_update_available_body"], "SirajCaption"));
                actions.Children.Add(Ui.Button(loc["win_update_install_restart"], () => App.Updates.InstallNow(), primary: true));
                break;
            }

            case UpdateState.Installing:
                left.Children.Add(Ui.Text(loc["win_update_installing"]));
                actions.Children.Add(new ProgressRing { Width = 20, Height = 20, IsActive = true });
                break;

            case UpdateState.Failed:
                left.Children.Add(Ui.Text(loc[snap.ErrorKey ?? "win_update_failed"]));
                left.Children.Add(Ui.Text($"{currentVer} · {arch}", "SirajCaption"));
                if (snap.Release != null)
                    actions.Children.Add(Ui.Button(loc["win_update_now"], () => _ = App.Updates.DownloadAndInstallAsync(), primary: true));
                actions.Children.Add(Ui.Button(loc["win_update_check"], () => _ = App.Updates.CheckAsync(manual: true)));
                break;

            default:
                left.Children.Add(Ui.Text(snap.JustUpdated
                    ? loc.Format("win_update_completed", currentVer)
                    : loc.Format("about_version", loc.Digitize(App.Updates.CurrentVersion.ToString()))));
                left.Children.Add(Ui.Text($"{currentVer} · {arch}", "SirajCaption"));
                actions.Children.Add(Ui.Button(loc["win_update_check"], () => _ = App.Updates.CheckAsync(manual: true)));
                break;
        }

        topRow.Children.Add(left);
        Grid.SetColumn(actions, 1);
        topRow.Children.Add(actions);
        container.Children.Add(topRow);

        if (snap.State == UpdateState.Downloading)
        {
            container.Children.Add(new ProgressBar
            {
                Minimum = 0, Maximum = 100, Value = snap.Progress * 100,
                IsIndeterminate = snap.TotalBytes <= 0,
            });
        }
        else if (snap.State == UpdateState.Verifying)
        {
            container.Children.Add(new ProgressBar { IsIndeterminate = true });
        }
        else if (snap.State is UpdateState.Available or UpdateState.ReadyToInstall
            && snap.Release is { Notes.Length: > 0 } relWithNotes)
        {
            var notesTb = Ui.Text(relWithNotes.Notes, "SirajCaption");
            notesTb.TextWrapping = TextWrapping.Wrap;
            notesTb.MaxLines = 6;
            notesTb.TextTrimming = TextTrimming.CharacterEllipsis;
            container.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10),
                Background = Kit.B("SirajGlassPillBrush"),
                Child = notesTb,
            });
        }

        _updateStatusSlot.Content = container;
    }

    private void BuildPreviewCard()
    {
        if (_previewSlot == null) return;
        _previewBackdrop?.ReleaseSwapChain();
        _previewBackdrop = null;
        var loc = Loc.Current;
        var scene = LiveScenes.Find(S.LiveScene);
        var scheme = App.Theme.Scheme;
        bool isDark = scheme.IsDark;
        string paletteName = loc[Ui.PaletteKey(Palettes.Resolve(S.Palette))];
        string modeLabel = S.BlackMode && isDark
            ? loc["live_theme_amoled_title"]
            : S.ThemeMode switch
            {
                "Light" => loc["live_theme_mode_light"],
                "Dark" => loc["live_theme_mode_dark"],
                _ => loc["live_theme_mode_system"],
            };

        var stage = new Grid { MinHeight = 148 };

        var plainTop = Core.Sky.Argb.Lerp(scheme.Surface, scheme.PrimaryContainer, isDark ? 0.45f : 0.72f);
        var plainBot = isDark ? scheme.SurfaceContainerLow : scheme.Surface;
        stage.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = ThemeService.ToColor(plainTop), Offset = 0 },
                    new GradientStop { Color = ThemeService.ToColor(plainBot), Offset = 1 },
                },
            },
        });

        if (S.LiveBackground)
        {
            _previewBackdrop = new LiveBackdropControl
            {
                OverrideScene = S.LiveScene,
                OverrideLive = true,
                OverrideGlass = S.GlassUi,
                DrawVeil = true,
                Animate = true,
            };
            stage.Children.Add(_previewBackdrop);
        }

        var content = new StackPanel { Spacing = 12, Padding = new Thickness(20, 16, 20, 16), VerticalAlignment = VerticalAlignment.Center };

        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string sceneLabel = S.LiveBackground ? loc[scene.TitleKey] : loc["looks_background_plain"];
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        titleStack.Children.Add(Kit.Text(sceneLabel, "SirajHeading", 16));
        titleStack.Children.Add(Kit.Text($"{paletteName}{loc.Sep}{modeLabel}", "SirajCaption", 12));
        header.Children.Add(titleStack);

        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        pills.Children.Add(Kit.Pill(
            loc[S.LiveBackground ? "live_theme_stage_live_badge" : "live_theme_stage_static_badge"],
            "SirajPrimarySoftBrush", "SirajPrimaryBrush"));
        if (S.GlassUi)
        {
            string finishKey = S.GlassFinish switch
            {
                "Satin" => "live_theme_glass_style_satin",
                "Frosted" => "live_theme_glass_style_frosted",
                _ => "live_theme_glass_style_clear",
            };
            pills.Children.Add(Kit.Pill($"{loc["appearance_glass_badge"]} · {loc[finishKey]}", "SirajGlassElevatedBrush", "SirajOnSurfaceBrush"));
        }
        if (S.LiveSkySync && S.LiveBackground)
            pills.Children.Add(Kit.Pill(loc["live_theme_stage_sky_sync_badge"], "SirajGoldSoftBrush", "SirajGoldBrush"));
        Grid.SetColumn(pills, 1);
        header.Children.Add(pills);
        content.Children.Add(header);

        var ayahTb = Kit.Text(loc["appearance_preview_ayah"], "SirajBody", 14);
        ayahTb.TextAlignment = TextAlignment.Center;
        ayahTb.HorizontalAlignment = HorizontalAlignment.Center;

        var miniCard = new Border
        {
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(18, 12, 18, 12),
            Background = Kit.B("SirajGlassCardBrush"),
            BorderBrush = Kit.B("SirajGlassBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = ayahTb,
        };
        content.Children.Add(miniCard);
        stage.Children.Add(content);

        _previewSlot.Content = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderBrush = Kit.B("SirajGlassBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = stage,
        };
    }

    private void BuildSceneGrid()
    {
        if (_sceneGridSlot == null) return;
        int gen = ++_sceneGen;
        var loc = Loc.Current;
        var scheme = App.Theme.Scheme;
        string activeSceneId = LiveScenes.NormalizeId(S.LiveScene);
        var items = new List<UIElement>(LiveScenes.All.Count + 1);
        var pending = new List<(string SceneId, Image Target)>(LiveScenes.All.Count);

        {
            bool plainChosen = !S.LiveBackground;
            var plainTop = Core.Sky.Argb.Lerp(scheme.Surface, scheme.PrimaryContainer, scheme.IsDark ? 0.36f : 0.62f);
            var plainBot = scheme.IsDark ? scheme.SurfaceContainerLow : scheme.Surface;
            var plainFill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = ThemeService.ToColor(plainTop), Offset = 0 },
                    new GradientStop { Color = ThemeService.ToColor(plainBot), Offset = 1 },
                },
            };
            items.Add(BuildSceneTile(loc["looks_background_plain"], thumb: null, imageSlot: out _, fallbackFill: plainFill, plainChosen,
                lightLabel: scheme.IsDark, includeImageSlot: false, () => Set(s => s with { LiveBackground = false })));
        }

        foreach (var scene in LiveScenes.All)
        {
            bool chosen = S.LiveBackground && string.Equals(activeSceneId, scene.Id, StringComparison.OrdinalIgnoreCase);
            SceneThumbCache.TryGet(scene.Id, out var thumb);
            string sceneId = scene.Id;
            items.Add(BuildSceneTile(loc[scene.TitleKey], thumb: thumb, imageSlot: out var img, fallbackFill: Kit.B("SirajSurfaceContainerHighBrush"),
                chosen, lightLabel: true, includeImageSlot: true, () => Set(s => s with { LiveBackground = true, LiveScene = sceneId })));
            if (thumb == null && img != null)
                pending.Add((sceneId, img));
        }

        _sceneGridSlot.Content = Kit.Columns(136, 10, items);
        if (pending.Count == 0)
        {
            _thumbsComplete = true;
            return;
        }

        _thumbsComplete = false;
        int idx = 0;
        void PumpThumbs()
        {
            if (_unloaded || _sceneGen != gen) return;
            int end = Math.Min(idx + 3, pending.Count);
            for (int i = idx; i < end; i++)
            {
                var (id, target) = pending[i];
                target.Source = SceneThumbCache.Get(id);
            }
            idx = end;
            if (idx < pending.Count)
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PumpThumbs);
            else
                _thumbsComplete = true;
        }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, PumpThumbs);
    }

    private static Button BuildSceneTile(string title, ImageSource? thumb, out Image? imageSlot, Brush fallbackFill,
        bool chosen, bool lightLabel, bool includeImageSlot, Action click)
    {
        var tile = new Grid { Height = 84 };
        tile.Children.Add(new Border { Background = fallbackFill });
        if (includeImageSlot)
        {
            imageSlot = new Image { Source = thumb, Stretch = Stretch.UniformToFill };
            tile.Children.Add(imageSlot);
        }
        else
        {
            imageSlot = null;
        }

        if (chosen)
        {
            tile.Children.Add(new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10),
                Background = Kit.B("SirajPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 6, 0),
                Child = Kit.Icon("check", 12, Kit.B("SirajOnPrimaryBrush")),
            });
        }

        var nameTb = new TextBlock
        {
            Text = title,
            FontFamily = (FontFamily)Application.Current.Resources["SirajFont"],
            FontSize = 11.5, FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Medium,
            Foreground = lightLabel ? new SolidColorBrush(Colors.White) : Kit.B("SirajOnSurfaceBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 8, 6),
        };
        tile.Children.Add(nameTb);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(13),
            BorderBrush = Kit.B(chosen ? "SirajPrimaryBrush" : "SirajDividerBrush"),
            BorderThickness = new Thickness(chosen ? 2 : 0),
            Child = tile,
        };

        var btn = new Button
        {
            Content = frame, Padding = new Thickness(0), CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            UseSystemFocusVisuals = false,
        };
        AutomationProperties.SetName(btn, title);
        btn.Click += (_, _) => click();
        Kit.Lift(btn);
        return btn;
    }

    private UIElement BuildOffsetsRow()
    {
        var loc = Loc.Current;
        var wrap = new List<UIElement>(5);
        foreach (var type in new[] { PrayerType.Fajr, PrayerType.Dhuhr, PrayerType.Asr, PrayerType.Maghrib, PrayerType.Isha })
        {
            var pType = type;
            var valTb = Kit.Tabular(Kit.Text(FormatOffset(loc, S.OffsetOf(pType)), "SirajBody", 13, bold: true));
            valTb.MinWidth = 34;
            valTb.TextAlignment = TextAlignment.Center;
            valTb.VerticalAlignment = VerticalAlignment.Center;

            Button StepBtn(string glyph, int delta)
            {
                var b = new Button
                {
                    Content = glyph, Width = 26, Height = 26, Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(8),
                    Background = Kit.B("SirajSurfaceContainerHighBrush"),
                    BorderThickness = new Thickness(0),
                    FontFamily = (FontFamily)Application.Current.Resources["SirajFont"],
                    FontWeight = FontWeights.SemiBold,
                    UseSystemFocusVisuals = false,
                };
                b.Click += (_, _) =>
                {
                    int next = Math.Clamp(S.OffsetOf(pType) + delta, -30, 30);
                    Set(s => s.WithOffset(pType, next));
                    valTb.Text = FormatOffset(loc, next);
                };
                return b;
            }

            var stepper = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            stepper.Children.Add(StepBtn("-", -1));
            stepper.Children.Add(valTb);
            stepper.Children.Add(StepBtn("+", 1));

            var cell = new Grid { Padding = new Thickness(12, 8, 10, 8), ColumnSpacing = 8 };
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lbl = Kit.Text(loc.PrayerName(pType), "SirajCaption", 12.5, bold: true, brush: Kit.B("SirajOnSurfaceBrush"));
            lbl.VerticalAlignment = VerticalAlignment.Center;
            cell.Children.Add(lbl);
            Grid.SetColumn(stepper, 1);
            cell.Children.Add(stepper);

            wrap.Add(new Border
            {
                CornerRadius = new CornerRadius(11),
                Background = Kit.B("SirajGlassPillBrush"),
                Child = cell,
            });
        }
        return Ui.Row(loc["settings_calc_offsets_title"], loc["settings_calc_offsets_desc"], Kit.Columns(185, 8, wrap), stack: true);
    }

    private static string FormatOffset(Loc loc, int mins) =>
        mins > 0 ? $"+{loc.Number(mins)}" : loc.Number(mins);

    private IEnumerable<UIElement> BuildAlerts()
    {
        var loc = Loc.Current;
        var pills = new List<UIElement>(6);
        foreach (var type in Enum.GetValues<PrayerType>())
        {
            var pType = type;
            bool on = S.AlertOn(pType);
            var icon = SirajVectorIcon.Make(on ? "notifications" : "notifications_off", 14,
                Kit.B(on ? "SirajPrimaryBrush" : "SirajOnSurfaceVariantBrush"));
            var label = Kit.Text(loc.PrayerName(pType), "SirajCaption", 12.5, bold: on,
                brush: Kit.B(on ? "SirajPrimaryBrush" : "SirajOnSurfaceVariantBrush"));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(icon);
            row.Children.Add(label);

            Button? pillBtn = null;
            pillBtn = Kit.CardButton(row, () =>
            {
                bool next = !S.AlertOn(pType);
                Set(s => s.WithAlert(pType, next));
                icon.IconKey = next ? "notifications" : "notifications_off";
                icon.Brush = Kit.B(next ? "SirajPrimaryBrush" : "SirajOnSurfaceVariantBrush");
                label.Foreground = Kit.B(next ? "SirajPrimaryBrush" : "SirajOnSurfaceVariantBrush");
                label.FontWeight = next ? FontWeights.SemiBold : FontWeights.Normal;
                if (pillBtn != null)
                {
                    var bg = Kit.Clone(next ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush");
                    pillBtn.Background = bg;
                    pillBtn.Resources["ButtonBackground"] = Kit.Clone(bg);
                }
            }, loc.PrayerName(pType), background: on ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush",
                padding: new Thickness(12, 9, 12, 9), subtle: true);
            pillBtn.CornerRadius = new CornerRadius(11);
            pills.Add(pillBtn);
        }
        yield return Ui.Row(loc["onboarding_alerts_which"], null, Kit.Columns(130, 8, pills), stack: true);

        yield return Ui.Row(loc["win_alert_type"], null,
            Ui.Segments<string>([("azan", loc["reminders_mode_full_azan"]), ("notification", loc["reminders_mode_tone_only"]), ("silent", loc["reminders_mode_silent"])],
                S.AlertType, v => Set(s => s with { AlertType = v })));

        var voices = AdhanVoices.All.Select(v => (v.Id, v.Name(loc.Language))).ToList();
        var voice = Ui.Choice<string>(voices, AdhanVoices.Find(S.AdhanVoice).Id, v => Set(s => s with { AdhanVoice = v }), 250);
        _listen = Ui.Button(loc["reminders_preview_audio"], () =>
        {
            if (App.Adhan.IsPlaying) App.Adhan.Stop();
            else App.Adhan.Preview(AdhanVoices.Find(S.AdhanVoice));
        });
        _voiceStatus = Ui.Text("", "SirajCaption");
        _voicePortraitSlot = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        UpdateVoicePortrait();

        var voiceControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        voiceControls.Children.Add(_voicePortraitSlot);
        voiceControls.Children.Add(voice);
        voiceControls.Children.Add(_listen);
        var voiceRow = Ui.Row(loc["onboarding_alerts_voice"], null, voiceControls);
        ((StackPanel)voiceRow.Children[0]).Children.Add(_voiceStatus);
        UpdateVoiceStatus();
        yield return voiceRow;

        yield return Ui.Row(loc["fajr_adhan_title"], loc["win_fajr_adhan_desc"], Ui.Toggle(S.FajrAdhan, v => Set(s => s with { FajrAdhan = v })));

        var volume = new Slider { Minimum = 0, Maximum = 100, Value = S.AdhanVolume, Width = 200, StepFrequency = 5 };
        volume.ValueChanged += (_, args) => Set(s => s with { AdhanVolume = (int)args.NewValue });
        yield return Ui.Row(loc["win_volume"], null, volume);

        yield return Ui.Row(loc["win_reminder_before"], null,
            Ui.Choice<int>(PrePrayerReminder.Options.Select(m => (m, m == 0 ? loc["win_off"] : loc.Format("win_minutes_before", loc.Number(m)))).ToList(),
                PrePrayerReminder.Normalize(S.PrePrayerReminderMinutes), v => Set(s => s with { PrePrayerReminderMinutes = v }), 200));

        yield return Ui.Row(loc["adhan_screen_setting_title"], loc["win_adhan_window_desc"],
            Ui.Toggle(S.AdhanWindow, v => Set(s => s with { AdhanWindow = v })));

        yield return Ui.Row(loc["reminders_test_notification_title"], null, Ui.Button(loc["win_test_adhan"], TestAdhan));
    }

    private void UpdateVoicePortrait()
    {
        if (_voicePortraitSlot == null) return;
        var voice = AdhanVoices.Find(S.AdhanVoice);
        string? file = ListeningLibrary.PortraitForAdhan(voice.Id);
        _voicePortraitSlot.Content = PortraitAvatar.Create(file != null ? $"Portraits/{file}" : null, voice.Name(Loc.Current.Language), 38, 11);
    }

    private static void TestAdhan()
    {
        var next = App.Clock.Day?.Next ?? new PrayerTime(PrayerType.Dhuhr, DateTimeOffset.Now);
        var type = next.Type == PrayerType.Sunrise ? PrayerType.Dhuhr : next.Type;
        App.Adhan.Test(type);
    }

    private void UpdateVoiceStatus()
    {
        if (_voiceStatus == null) return;
        var loc = Loc.Current;
        var voice = AdhanVoices.Find(S.AdhanVoice);
        bool missing = AdhanVoices.WantedDownloads(voice, S.FajrAdhan).Any(r => !VoiceDownloads.Has(r));
        _voiceStatus.Text = missing ? loc["win_voice_clearer"] : loc["win_voice_ready"];
    }

    private void OnPlaying(PrayerType? prayer)
    {
        if (_listen != null) _listen.Content = App.Adhan.IsPlaying ? Loc.Current["reminders_stop_adhan"] : Loc.Current["reminders_preview_audio"];
    }

    private void BuildSwatches()
    {
        if (_swatches != null) _swatches.Content = Ui.Swatches(S.Palette, v => Set(s => s with { Palette = v }));
    }

    private void UpdatePlace()
    {
        if (_placeText == null) return;
        var loc = Loc.Current;
        var place = S.Location;
        _placeText.Text = place == null ? loc["settings_not_set"]
            : place.DisplayName(loc.Language) ?? loc["win_location_coordinates"];
        if (place != null && _locateStatus != null)
            _locateStatus.Text = loc.Digitize($"{place.Latitude:0.0000}, {place.Longitude:0.0000}") + loc.Sep + place.TimeZone;
    }

    private async Task Detect()
    {
        var loc = Loc.Current;
        if (_locateStatus != null) _locateStatus.Text = loc["win_location_detecting"];
        var (outcome, place) = await LocationService.LocateAsync();
        switch (outcome)
        {
            case LocationService.Outcome.Found:
                LocationService.Use(place!, manual: false, recommendMethod: true);
                break;
            case LocationService.Outcome.Denied:
                if (_locateStatus != null) _locateStatus.Text = loc["win_location_denied"];
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = loc["location_permission_needed_title"],
                    Content = loc["win_location_denied"],
                    PrimaryButtonText = loc["win_location_open_settings"],
                    CloseButtonText = loc["settings_close"],
                    FlowDirection = loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary) LocationService.OpenWindowsLocationSettings();
                break;
            default:
                if (_locateStatus != null) _locateStatus.Text = loc["location_gps_off_desc"];
                break;
        }
    }

    private sealed class CityItem(City city)
    {
        public City City { get; } = city;
        public override string ToString() =>
            $"{City.DisplayName(Loc.Current.Language)}, {City.DisplayCountry(Loc.Current.Language)}";
    }
}
