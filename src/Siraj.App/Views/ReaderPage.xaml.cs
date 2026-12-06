using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Siraj.App.Controls;
using Siraj.App.Native;
using Siraj.App.Quran;
using Siraj.App.Services;
using Siraj.Core.Quran;
using Siraj.Core.Settings;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Siraj.App.Views;

internal sealed record ReaderArgs(int Page, (int Surah, int Ayah)? Ayah = null);

public sealed partial class ReaderPage : Page
{
    private int _page = 1;
    private (int Surah, int Ayah)? _selected;
    private bool _subscribed;
    private bool _turnRemoved;
    private bool _autoScrollOpen;
    private bool _autoScrollPlaying;
    private double _autoScrollElapsedSec;
    private long _autoScrollLastTick;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _autoScrollTimer;
    private double _v4DownloadProgress;
    private MushafColors _mushafColors = MushafColors.For("Light", "Creamy", false, false, Colors.Green);

    private int MaxPage => MushafEditions.PageCount(App.Settings.Current.MushafEdition);

    public ReaderPage()
    {
        InitializeComponent();
        Kit.Tabular(SubtitleText);
        Kit.Tabular(AutoScrollStatus);
        Kit.Tabular(PaceText);

        LeftPage.AyahClicked += ayah => Select(ayah, LeftPage.PageNumber);
        RightPage.AyahClicked += ayah => Select(ayah, RightPage.PageNumber);
        Pages.SizeChanged += (_, _) => Arrange();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            App.QuranPlayer.Changed += OnPlayer;
            App.Theme.Changed += ApplyColors;
            App.Settings.Changed += OnSettingsChanged;
            App.Quran.Changed += OnQuranAssetsChanged;
            MainWindow.ActiveChanged += UpdateScreenAwake;
            _subscribed = true;
        }
        UpdateScreenAwake();
        Focus(FocusState.Programmatic);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            App.QuranPlayer.Changed -= OnPlayer;
            App.Theme.Changed -= ApplyColors;
            App.Settings.Changed -= OnSettingsChanged;
            App.Quran.Changed -= OnQuranAssetsChanged;
            MainWindow.ActiveChanged -= UpdateScreenAwake;
            _subscribed = false;
        }
        StopAutoScrollTimer();
        Win32.SetKeepDisplayAwake(false);
        FinishTurnNow();
        if (!_turnRemoved)
        {
            _turnRemoved = true;
            TurnLayer.RemoveFromVisualTree();
        }
    }

    private void UpdateScreenAwake()
    {
        Win32.SetKeepDisplayAwake(IsLoaded && MainWindow.IsActive);
    }

    private void OnSettingsChanged(AppSettings old, AppSettings updated) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        if (old.MushafEdition != updated.MushafEdition)
        {
            BuildEditionMenu();
            UpdateTajweedKeyUi();
            Arrange();
        }
        if (old.QuranAutoScrollSeconds != updated.QuranAutoScrollSeconds)
            UpdateAutoScrollUi();
        if (old.ReciterId != updated.ReciterId)
            UpdateReciterAvatar();
    });

    private void OnQuranAssetsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        RefreshFontsCard();
        ShowPage(_page);
    });

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var loc = Loc.Current;
        if (e.Parameter is ReaderArgs args)
        {
            _page = Math.Clamp(args.Page, 1, MaxPage);
            _selected = args.Ayah;
        }
        else if (App.Settings.Current.LastRead is { } last)
        {
            _page = Math.Clamp(last.Page, 1, MaxPage);
        }

        BackIcon.IconKey = loc.IsRtl ? "arrow_forward" : "arrow_back";
        Label(BackButton, loc["win_back"]);
        Label(HeaderJumpButton, loc["win_go_to_page"]);
        Label(EditionButton, loc["mushaf_edition_label"]);
        Label(AutoScrollToggle, loc["reader_auto_scroll"]);
        Label(SpreadToggle, loc["win_two_pages"]);
        Label(PaperButton, loc["settings_mushaf_appearance_header"]);
        Label(PreviousButton, loc["previous"]);
        Label(NextButton, loc["next"]);
        Label(StopButton, loc["rdl_action_stop"]);
        Label(CloseSideButton, loc["close"]);
        Label(OptionsButton, loc["reader_continue_surah"]);

        SpreadToggle.IsChecked = App.Settings.Current.QuranSpread;
        TajweedKeyLabel.Text = loc["tajweed_key_button"];
        PlayFromButton.Content = loc["quran_polish_play_from_here"];
        CopyButton.Content = loc["quran_action_copy"];
        TafsirTitle.Text = loc["win_tafsir_muyassar"];
        FontsTitle.Text = loc["mushaf_fonts_download_title"];
        FontsDesc.Text = loc["mushaf_fonts_download_desc"];

        BuildJumpFlyout();
        BuildTajweedKeyFlyout();
        BuildEditionMenu();
        BuildPaperMenu();
        BuildReciters();
        BuildOptionsFlyout();
        UpdateTajweedKeyUi();
        UpdateAutoScrollUi();
        ApplyColors();
        ShowPage(_page);
        if (_selected is { } ayah) Select(ayah, _page);
        UpdatePlayer();
    }

    private static void Label(FrameworkElement control, string name)
    {
        ToolTipService.SetToolTip(control, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, name);
    }

    private bool TwoPages => App.Settings.Current.QuranSpread && Pages.ActualWidth >= 1.1 * Pages.ActualHeight && Pages.ActualWidth >= 700;

    private bool NeedsFontPackForCurrentView()
    {
        string edition = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
        if (!MushafEditions.UsesV4Fonts(edition) || App.Quran.IsEditionReady(edition))
            return false;
        // Pages 1 and 2 ship bundled sample QCF4 fonts so users can preview them right away.
        int maxShown = TwoPages ? Math.Min(MaxPage, (_page % 2 == 1 ? _page : _page - 1) + 1) : _page;
        return maxShown > 2;
    }

    private void RefreshFontsCard()
    {
        string edition = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
        bool show = NeedsFontPackForCurrentView();
        FontsCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Spread.Opacity = show ? 0.08 : 1.0;
        Spread.IsHitTestVisible = !show;
        if (!show) return;

        var loc = Loc.Current;
        bool busy = App.Quran.IsDownloadingEdition(edition);
        FontsBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        FontsBar.Value = _v4DownloadProgress;
        FontsDownloadBtn.IsEnabled = !busy;
        int pct = (int)Math.Round(_v4DownloadProgress * 100);
        FontsDownloadBtn.Content = busy
            ? loc.Format("mushaf_fonts_downloading", loc.Number(pct))
            : loc["mushaf_fonts_download_btn"];
    }

    private void OnDownloadFonts(object sender, RoutedEventArgs e)
    {
        string edition = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
        _v4DownloadProgress = 0;
        var prog = new Progress<double>(p =>
        {
            _v4DownloadProgress = p;
            RefreshFontsCard();
        });
        _ = App.Quran.DownloadEditionFontsAsync(edition, prog);
        RefreshFontsCard();
    }

    private void BuildJumpFlyout()
    {
        var loc = Loc.Current;
        var box = new NumberBox
        {
            Minimum = 1,
            Maximum = MaxPage,
            Value = _page,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Width = 150,
        };
        LocalNumbers.Apply(box);
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var goBtn = Ui.Button(loc["win_go_to_page"], () =>
        {
            if (!double.IsNaN(box.Value))
                TurnTo((int)Math.Round(box.Value));
            flyout.Hide();
        }, primary: true);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && !double.IsNaN(box.Value))
            {
                TurnTo((int)Math.Round(box.Value));
                flyout.Hide();
                e.Handled = true;
            }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(box);
        row.Children.Add(goBtn);
        flyout.Opening += (_, _) =>
        {
            box.Maximum = MaxPage;
            box.Value = _page;
        };
        flyout.Content = row;
        HeaderJumpButton.Flyout = flyout;
    }

    private void BuildEditionMenu()
    {
        var loc = Loc.Current;
        string current = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
        EditionLabel.Text = loc[MushafEditions.NameKey(current)];
        EditionMenu.Items.Clear();

        foreach (var id in MushafEditions.All)
        {
            string editionId = id;
            var item = new RadioMenuFlyoutItem
            {
                Text = loc[MushafEditions.NameKey(editionId)],
                GroupName = "edition",
                IsChecked = current == editionId,
            };
            item.Click += (_, _) =>
            {
                App.Settings.Update(s => s with { MushafEdition = editionId });
                EditionLabel.Text = loc[MushafEditions.NameKey(editionId)];
                UpdateTajweedKeyUi();
                Arrange();
            };
            EditionMenu.Items.Add(item);
        }

        EditionMenu.Items.Add(new MenuFlyoutSeparator());
        var curlItem = new ToggleMenuFlyoutItem
        {
            Text = loc["reader_page_curl_title"],
            IsChecked = App.Settings.Current.QuranPageCurl,
        };
        curlItem.Click += (_, _) => App.Settings.Update(s => s with { QuranPageCurl = curlItem.IsChecked });
        EditionMenu.Items.Add(curlItem);
    }

    private void UpdateTajweedKeyUi()
    {
        bool isTajweed = MushafEditions.IsTajweed(MushafEditions.Resolve(App.Settings.Current.MushafEdition));
        TajweedKeyButton.Visibility = isTajweed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BuildTajweedKeyFlyout()
    {
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        flyout.Opening += (_, _) =>
        {
            var loc = Loc.Current;
            bool dark = _mushafColors.IsDark;
            var stack = new StackPanel { Spacing = 10, Width = 320, Padding = new Thickness(4) };
            stack.Children.Add(Kit.Text(loc["tajweed_key_title"], "SirajHeading", 15));

            foreach (var rule in TajweedRules.All)
            {
                uint argb = rule.Argb(dark);
                var swatchColor = Windows.UI.Color.FromArgb(255, (byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(8, 6, 8, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                row.Children.Add(new Ellipse
                {
                    Width = 12, Height = 12,
                    Fill = new SolidColorBrush(swatchColor),
                    VerticalAlignment = VerticalAlignment.Center,
                });

                var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(Kit.Text(loc[rule.TitleKey], "SirajBody", 13, bold: true));
                texts.Children.Add(Kit.Text(loc[rule.DescKey], "SirajCaption", 11.5));
                Grid.SetColumn(texts, 1);
                row.Children.Add(texts);

                var sample = Kit.Arabic(rule.ArabicSample, 20, new SolidColorBrush(swatchColor));
                sample.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(sample, 2);
                row.Children.Add(sample);

                stack.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = Kit.B("SirajGlassPillBrush"),
                    Child = row,
                });
            }
            flyout.Content = stack;
        };
        TajweedKeyButton.Flyout = flyout;
    }

    private void OnAutoScrollToggle(object sender, RoutedEventArgs e)
    {
        _autoScrollOpen = AutoScrollToggle.IsChecked == true;
        AutoScrollDock.Visibility = _autoScrollOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_autoScrollOpen)
        {
            _autoScrollElapsedSec = 0;
            StartAutoScrollPlaying();
        }
        else
        {
            PauseAutoScroll();
        }
        UpdateAutoScrollUi();
    }

    private void OnAutoScrollPlayPause(object sender, RoutedEventArgs e)
    {
        if (_autoScrollPlaying) PauseAutoScroll();
        else StartAutoScrollPlaying();
        UpdateAutoScrollUi();
    }

    private void StartAutoScrollPlaying()
    {
        _autoScrollPlaying = true;
        _autoScrollLastTick = Stopwatch.GetTimestamp();
        if (_autoScrollTimer == null)
        {
            _autoScrollTimer = DispatcherQueue.CreateTimer();
            _autoScrollTimer.Interval = TimeSpan.FromMilliseconds(200);
            _autoScrollTimer.Tick += OnAutoScrollTick;
        }
        _autoScrollTimer.Start();
    }

    private void PauseAutoScroll()
    {
        _autoScrollPlaying = false;
        _autoScrollTimer?.Stop();
    }

    private void StopAutoScrollTimer()
    {
        _autoScrollPlaying = false;
        if (_autoScrollTimer != null)
        {
            _autoScrollTimer.Stop();
            _autoScrollTimer.Tick -= OnAutoScrollTick;
            _autoScrollTimer = null;
        }
    }

    private void OnAutoScrollTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = Stopwatch.GetElapsedTime(_autoScrollLastTick, now).TotalSeconds;
        _autoScrollLastTick = now;

        // Hold countdown while dragging a curl, viewing side pane, or waiting on font download.
        if (_dragId != null || _selected != null || NeedsFontPackForCurrentView() || !MainWindow.IsActive)
            return;

        int totalSec = AutoScrollPace.EffectiveSeconds(App.Settings.Current.QuranAutoScrollSeconds, TwoPages);
        _autoScrollElapsedSec += Math.Min(dt, 1.0);
        if (_autoScrollElapsedSec >= totalSec)
        {
            _autoScrollElapsedSec = 0;
            int next = ForwardOf(Heading);
            if (SpreadOf(next) == SpreadOf(_page))
            {
                PauseAutoScroll();
            }
            else
            {
                TurnTo(next);
            }
        }
        UpdateAutoScrollUi();
    }

    private void OnPaceFaster(object sender, RoutedEventArgs e)
    {
        int next = AutoScrollPace.Faster(App.Settings.Current.QuranAutoScrollSeconds);
        App.Settings.Update(s => s with { QuranAutoScrollSeconds = next });
        _autoScrollElapsedSec = 0;
        UpdateAutoScrollUi();
    }

    private void OnPaceSlower(object sender, RoutedEventArgs e)
    {
        int next = AutoScrollPace.Slower(App.Settings.Current.QuranAutoScrollSeconds);
        App.Settings.Update(s => s with { QuranAutoScrollSeconds = next });
        _autoScrollElapsedSec = 0;
        UpdateAutoScrollUi();
    }

    private void UpdateAutoScrollUi()
    {
        if (!_autoScrollOpen) return;
        var loc = Loc.Current;
        int baseSec = AutoScrollPace.Clamp(App.Settings.Current.QuranAutoScrollSeconds);
        int totalSec = AutoScrollPace.EffectiveSeconds(baseSec, TwoPages);
        double frac = totalSec > 0 ? Math.Clamp(_autoScrollElapsedSec / totalSec, 0, 1) : 0;
        int remain = Math.Max(0, (int)Math.Ceiling(totalSec - _autoScrollElapsedSec));

        AutoScrollRing.Fraction = frac;
        AutoScrollPlayIcon.IconKey = _autoScrollPlaying ? "pause" : "play";
        AutoScrollStatus.Text = _autoScrollPlaying
            ? loc.Format("reader_auto_scroll_next", loc.Digitize(AutoScrollPace.FormatPace(remain)))
            : loc["reader_auto_scroll_paused"];
        PaceText.Text = loc.Digitize(AutoScrollPace.FormatPace(baseSec));
    }

    private void Arrange()
    {
        bool two = TwoPages;
        var (frameW, frameH) = MushafPageView.Frame(0, 0, two ? PageSide.Left : PageSide.Single);
        double height = Pages.ActualHeight - 8 - frameH;
        if (height <= 0) return;
        FinishTurnNow();
        double sheetWidth = Math.Min(height * 0.66, (Pages.ActualWidth - 32 - (two ? 2 * frameW : frameW)) / (two ? 2 : 1));
        double sheetHeight = Math.Min(height, sheetWidth / 0.66);
        LeftPage.Side = PageSide.Left;
        RightPage.Side = two ? PageSide.Right : PageSide.Single;
        foreach (var view in new[] { LeftPage, RightPage })
        {
            var (w, h) = MushafPageView.Frame(Math.Max(200, sheetWidth), Math.Max(300, sheetHeight), view.Side);
            view.Width = w;
            view.Height = h;
        }
        LeftPage.Visibility = two ? Visibility.Visible : Visibility.Collapsed;
        ShowPage(_page);
    }

    private void ShowPage(int page)
    {
        int max = MaxPage;
        _page = Math.Clamp(page, 1, max);
        _autoScrollElapsedSec = 0;
        RefreshFontsCard();

        bool two = TwoPages;
        if (!NeedsFontPackForCurrentView())
        {
            if (two)
            {
                int right = _page % 2 == 1 ? _page : _page - 1;
                RightPage.Show(right);
                if (right + 1 <= max)
                {
                    LeftPage.Show(right + 1);
                    LeftPage.Visibility = Visibility.Visible;
                }
                else
                {
                    LeftPage.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                RightPage.Show(_page);
            }
        }

        var db = App.Quran.Database;
        string edition = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
        int madaniPage = MushafEditions.HasOwnPagination(edition)
            ? Math.Clamp((int)Math.Round((double)_page * QuranDatabase.PageCount / max), 1, QuranDatabase.PageCount)
            : _page;
        var first = db.Ayahs().First(a => a.Page >= madaniPage);
        var surah = db.Surah(first.Surah);
        var loc = Loc.Current;
        TitleText.Text = loc.IsRtl ? surah.Name : $"{surah.EnglishName} · {surah.Name}";
        SubtitleText.Text = $"{loc.Format("quran_page_label", loc.Number(_page))}{loc.Sep}{loc.Format("quran_juz_label", loc.Number(QuranDatabase.JuzOfPage(madaniPage)))}";
        App.Quran.SavePosition(_page, first.Surah, first.NumberInSurah);
        RefreshHighlights();
        UpdateAutoScrollUi();

        if (!NeedsFontPackForCurrentView())
        {
            int spread = SpreadOf(_page), step = two ? 2 : 1;
            for (int k = -step; k < 2 * step; k++) if (k < 0 || k >= step) MushafPageView.Prefetch(spread + k);
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox or NumberBox) return;
        switch (e.Key)
        {
            case VirtualKey.Left or VirtualKey.PageDown or VirtualKey.Down or VirtualKey.Space:
                Forward();
                break;
            case VirtualKey.Right or VirtualKey.PageUp or VirtualKey.Up:
                Back();
                break;
            case VirtualKey.Home:
                TurnTo(1);
                break;
            case VirtualKey.End:
                TurnTo(MaxPage);
                break;
            case VirtualKey.Escape:
                CloseSide();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnSpread(object sender, RoutedEventArgs e)
    {
        App.Settings.Update(s => s with { QuranSpread = SpreadToggle.IsChecked == true });
        Arrange();
    }

    private void OnBack(object sender, RoutedEventArgs e) => App.MainWindowInstance?.Navigate("quran", force: true);

    private void Select((int Surah, int Ayah) ayah, int page)
    {
        _selected = ayah;
        _page = page;
        var loc = Loc.Current;
        var db = App.Quran.Database;
        var a = db.Ayah(ayah.Surah, ayah.Ayah);
        var surah = db.Surah(ayah.Surah);
        SideTitle.Text = $"{(loc.IsRtl ? surah.Name : surah.EnglishName)} {loc.Number(ayah.Surah)}:{loc.Number(ayah.Ayah)}";
        AyahVerseView.FallbackText = a.TextUthmani;
        AyahVerseView.Surah = ayah.Surah;
        AyahVerseView.Ayah = ayah.Ayah;
        AyahVerseView.Refresh();
        TafsirText.Text = db.Tafsir(a.Number) ?? "";
        UpdateBookmarkButton();
        Side.Visibility = Visibility.Visible;
        SideColumn.Width = new GridLength(370);
        Arrange();
        RefreshHighlights();
    }

    private void CloseSide()
    {
        _selected = null;
        Side.Visibility = Visibility.Collapsed;
        SideColumn.Width = new GridLength(0);
        Arrange();
        RefreshHighlights();
    }

    private void OnCloseSide(object sender, RoutedEventArgs e) => CloseSide();

    private void UpdateBookmarkButton()
    {
        if (_selected is not { } s) return;
        BookmarkButton.Content = Loc.Current[App.Quran.IsBookmarked(s.Surah, s.Ayah) ? "quran_action_remove_bookmark" : "quran_action_add_bookmark"];
    }

    private void OnBookmark(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } s) return;
        App.Quran.ToggleBookmark(s.Surah, s.Ayah, _page);
        UpdateBookmarkButton();
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } s) return;
        var db = App.Quran.Database;
        var surah = db.Surah(s.Surah);
        var package = new DataPackage();
        package.SetText($"{db.Ayah(s.Surah, s.Ayah).TextUthmani}\n[{surah.Name} {s.Ayah}]");
        Clipboard.SetContent(package);
        CopyButton.Content = Loc.Current["quran_polish_action_copied"];
    }

    private void OnPlayFrom(object sender, RoutedEventArgs e)
    {
        if (_selected is { } s) App.QuranPlayer.Play(s.Surah, s.Ayah);
    }

    private void BuildReciters()
    {
        var loc = Loc.Current;
        string currentId = App.Settings.Current.ReciterId;
        ReciterMenu.Items.Clear();
        foreach (var r in Reciters.All)
        {
            var reciter = r;
            var style = reciter.StyleName(loc.Language);
            string label = style != null && !reciter.Name(loc.Language).Contains(style)
                ? $"{reciter.Name(loc.Language)} · {style}"
                : reciter.Name(loc.Language);
            var item = new RadioMenuFlyoutItem
            {
                Text = label,
                GroupName = "reciter",
                IsChecked = reciter.Id == currentId,
            };
            item.Click += (_, _) =>
            {
                if (reciter.Id == App.Settings.Current.ReciterId) return;
                App.Settings.Update(s => s with { ReciterId = reciter.Id });
                UpdateReciterAvatar();
                if (App.QuranPlayer.Current is { } at && App.QuranPlayer.IsPlaying)
                    App.QuranPlayer.Play(at.Surah, at.Ayah);
            };
            ReciterMenu.Items.Add(item);
        }
        UpdateReciterAvatar();
    }

    private void UpdateReciterAvatar()
    {
        var loc = Loc.Current;
        var reciter = Reciters.Find(App.Settings.Current.ReciterId);
        ReciterNameText.Text = reciter.Name(loc.Language);
        string? art = Core.Audio.ListeningLibrary.PortraitFiles.TryGetValue(reciter.Id, out var f) ? $"Portraits/{f}" : null;
        ReciterAvatarSlot.Content = PortraitAvatar.Create(art, reciter.Name(loc.Language), 26, 13, activeRing: App.QuranPlayer.IsPlaying);
    }

    private void BuildOptionsFlyout()
    {
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight };
        flyout.Opening += (_, _) =>
        {
            var loc = Loc.Current;
            var stack = new StackPanel { Spacing = 8, Width = 280 };
            stack.Children.Add(Ui.Row(loc["reader_continue_surah"], null,
                Ui.Toggle(App.Settings.Current.QuranContinuous, v => App.Settings.Update(s => s with { QuranContinuous = v }))));
            stack.Children.Add(Ui.Hairline());
            stack.Children.Add(Ui.Row(loc["reader_page_curl_title"], null,
                Ui.Toggle(App.Settings.Current.QuranPageCurl, v => App.Settings.Update(s => s with { QuranPageCurl = v }))));
            flyout.Content = stack;
        };
        OptionsButton.Flyout = flyout;
    }

    private void OnPlay(object sender, RoutedEventArgs e)
    {
        var player = App.QuranPlayer;
        if (player.IsPlaying) player.Pause();
        else if (player.IsActive) player.Resume();
        else
        {
            var start = _selected ?? FirstAyahOnPage();
            player.Play(start.Surah, start.Ayah);
        }
    }

    private (int Surah, int Ayah) FirstAyahOnPage()
    {
        int targetPage = TwoPages ? (_page % 2 == 1 ? _page : _page - 1) : _page;
        string edition = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
        if (MushafEditions.HasOwnPagination(edition))
            targetPage = Math.Clamp((int)Math.Round((double)targetPage * QuranDatabase.PageCount / MaxPage), 1, QuranDatabase.PageCount);
        var a = App.Quran.Database.Ayahs().FirstOrDefault(x => x.Page == targetPage)
                ?? App.Quran.Database.Ayahs().First(x => x.Page >= targetPage);
        return (a.Surah, a.NumberInSurah);
    }

    private void OnPrevious(object sender, RoutedEventArgs e) => App.QuranPlayer.Previous();
    private void OnNext(object sender, RoutedEventArgs e) => App.QuranPlayer.Next();
    private void OnStop(object sender, RoutedEventArgs e) => App.QuranPlayer.Stop();

    private void OnPlayer()
    {
        UpdatePlayer();
        // When auto-scroll is actively turning pages, let auto-scroll drive page movement.
        if (!(_autoScrollOpen && _autoScrollPlaying) && App.QuranPlayer.Current is { } at)
        {
            string edition = MushafEditions.Resolve(App.Settings.Current.MushafEdition);
            bool visible = TwoPages
                ? RightPage.Shows(at) || LeftPage.Shows(at)
                : RightPage.Shows(at);
            if (!visible && !MushafEditions.HasOwnPagination(edition))
            {
                int page = App.Quran.Database.PageOf(at.Surah, at.Ayah);
                bool samePage = TwoPages ? page == RightPage.PageNumber || page == LeftPage.PageNumber : page == _page;
                if (!samePage) TurnTo(page);
            }
        }
        RefreshHighlights();
    }

    private void UpdatePlayer()
    {
        var player = App.QuranPlayer;
        var loc = Loc.Current;
        PlayIcon.IconKey = player.IsPlaying ? "pause" : "play";
        StopButton.Visibility = player.IsActive ? Visibility.Visible : Visibility.Collapsed;
        Label(PlayButton, loc[player.IsPlaying ? "pause" : "play"]);
        UpdateReciterAvatar();
        if (player.Error != null) NowText.Text = player.Error;
        else if (player.Current is { } at)
        {
            var surah = App.Quran.Database.Surah(at.Surah);
            NowText.Text = $"{Reciters.Find(App.Settings.Current.ReciterId).Name(loc.Language)}{loc.Sep}{(loc.IsRtl ? surah.Name : surah.EnglishName)} {loc.Number(at.Ayah)}";
        }
        else NowText.Text = "";
    }

    private void RefreshHighlights()
    {
        var playing = App.QuranPlayer.Current;
        LeftPage.SetHighlights(playing, _selected);
        RightPage.SetHighlights(playing, _selected);
    }

    private void BuildPaperMenu()
    {
        var loc = Loc.Current;
        PaperMenu.Items.Clear();
        foreach (var (key, label) in new[] { ("System", "settings_mushaf_theme_system_title"), ("Light", "settings_mushaf_theme_light_title"), ("Dark", "settings_mushaf_theme_dark_title") })
        {
            var item = new RadioMenuFlyoutItem { Text = loc[label], GroupName = "theme", IsChecked = App.Settings.Current.QuranTheme == key };
            item.Click += (_, _) =>
            {
                App.Settings.Update(s => s with { QuranTheme = key });
                ApplyColors();
            };
            PaperMenu.Items.Add(item);
        }
        PaperMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (key, label) in new[] { ("Creamy", "settings_mushaf_color_yellowish_title"), ("White", "settings_mushaf_color_white_title"), ("Sepia", "settings_mushaf_color_sepia_title") })
        {
            var item = new RadioMenuFlyoutItem { Text = loc[label], GroupName = "paper", IsChecked = App.Settings.Current.QuranPaper == key };
            item.Click += (_, _) =>
            {
                App.Settings.Update(s => s with { QuranPaper = key });
                ApplyColors();
            };
            PaperMenu.Items.Add(item);
        }
        ToolTipService.SetToolTip(PaperButton, loc["settings_mushaf_appearance_header"]);
    }

    private void ApplyColors()
    {
        var s = App.Settings.Current;
        var colors = MushafColors.For(s.QuranTheme, s.QuranPaper, App.Theme.IsDark, s.BlackMode, ThemeService.ToColor(App.Theme.Scheme.Primary));
        _mushafColors = colors;
        LeftPage.SetColors(colors);
        RightPage.SetColors(colors);
    }
}
