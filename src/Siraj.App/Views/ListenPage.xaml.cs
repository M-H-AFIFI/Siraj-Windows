using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Siraj.App.Controls;
using Siraj.App.Services;
using Siraj.Core.Audio;
using Siraj.Core.Quran;

namespace Siraj.App.Views;

public sealed partial class ListenPage : Page
{
    private enum ListenFilter { All, Murattal, Mujawwad, Teachers, Riwayah }

    private sealed record HubCardParts(
        string ReciterId,
        Border Avatar,
        Grid NameRow,
        Border Pill,
        TextBlock PillText,
        Border OfflinePill,
        TextBlock OfflinePillText,
        Button PlayBtn,
        SirajVectorIcon PlayIcon,
        Button Card);

    private sealed record SurahCardParts(
        int SurahNumber,
        Border NumBox,
        TextBlock NumText,
        TextBlock TitleText,
        StackPanel Trailing,
        SirajVectorIcon TrailingIcon,
        Button DownloadBtn,
        SirajVectorIcon DownloadIcon,
        TextBlock DownloadPct,
        Button Card);

    private sealed record RareTrackParts(
        string CollectionId,
        int TrackIndex,
        Button DownloadBtn,
        SirajVectorIcon DownloadIcon,
        TextBlock DownloadPct);

    private ListenFilter _filter = ListenFilter.All;
    private string _query = "";
    private string _surahQuery = "";
    private Reciter? _selectedReciter;
    private RareCollection? _selectedRare;
    private StackPanel? _hubListHost;
    private StackPanel? _surahListHost;
    private Border? _reciterHeroAvatar;
    private Button? _downloadAllBtn;
    private Button? _deleteAllBtn;
    private ProgressBar? _batchProgressBar;
    private TextBlock? _ambientLabel;
    private Button? _ambientBtn;
    private readonly List<HubCardParts> _hubCards = [];
    private readonly List<SurahCardParts> _surahCards = [];
    private readonly List<RareTrackParts> _rareTrackParts = [];
    private string _builtStateKey = "";
    private bool _subscribed;
    private bool _listComplete = true;
    private int _fillGen;
    private int _surahGen;

    public ListenPage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            App.Media.Changed += OnMediaChanged;
            App.Media.DownloadsChanged += OnDownloadsChanged;
            App.Theme.Changed += OnThemeChanged;
            _subscribed = true;
        }
        string stateKey = CurrentStateKey();
        if (Content == null || stateKey != _builtStateKey || !_listComplete)
            RebuildView();
        else
        {
            UpdateAmbientChip();
            UpdateIndicatorsInPlace();
            UpdateDownloadVisualsInPlace();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _fillGen++;
        _surahGen++;
        if (_subscribed)
        {
            App.Media.Changed -= OnMediaChanged;
            App.Media.DownloadsChanged -= OnDownloadsChanged;
            App.Theme.Changed -= OnThemeChanged;
            _subscribed = false;
        }
    }

    private string CurrentStateKey() =>
        $"{App.Theme.Scheme.Primary}|{App.Theme.IsDark}|{App.Theme.IsGlass}|{_selectedReciter?.Id}|{_selectedRare?.Id}";

    private void OnThemeChanged()
    {
        _builtStateKey = "";
        RebuildView();
    }

    private void OnMediaChanged()
    {
        if (!IsLoaded) return;
        UpdateAmbientChip();
        if (_selectedRare != null)
        {
            ShowRareDetail(_selectedRare);
            return;
        }
        UpdateIndicatorsInPlace();
    }

    private void OnDownloadsChanged()
    {
        if (!IsLoaded) return;
        UpdateDownloadVisualsInPlace();
    }

    private void UpdateDownloadVisualsInPlace()
    {
        var loc = Loc.Current;
        if (_selectedReciter is { } rec)
        {
            UpdateReciterHeroDownloadUi(rec);
            foreach (var c in _surahCards)
            {
                string key = MediaHubService.SurahDownloadKey(rec.Id, c.SurahNumber);
                bool done = App.Media.IsSurahDownloaded(rec.Id, c.SurahNumber);
                double prog = App.Media.DownloadProgressOf(key);
                ApplyDownloadButtonState(c.DownloadBtn, c.DownloadIcon, c.DownloadPct, done, prog);
            }
            return;
        }
        if (_selectedRare != null)
        {
            foreach (var r in _rareTrackParts)
            {
                string key = MediaHubService.RareDownloadKey(r.CollectionId, r.TrackIndex);
                bool done = App.Media.IsRareDownloaded(r.CollectionId, r.TrackIndex);
                double prog = App.Media.DownloadProgressOf(key);
                ApplyDownloadButtonState(r.DownloadBtn, r.DownloadIcon, r.DownloadPct, done, prog);
            }
            return;
        }
        foreach (var h in _hubCards)
        {
            int saved = App.Media.DownloadedSurahCount(h.ReciterId);
            h.OfflinePill.Visibility = saved > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (saved > 0)
                h.OfflinePillText.Text = saved >= 114 ? loc["win_listen_offline_badge"] : loc.Format("win_listen_saved_count", loc.Number(saved));
        }
    }

    private static void ApplyDownloadButtonState(Button btn, SirajVectorIcon icon, TextBlock pctText, bool downloaded, double progress)
    {
        var loc = Loc.Current;
        if (progress >= 0)
        {
            icon.Visibility = Visibility.Collapsed;
            pctText.Visibility = Visibility.Visible;
            pctText.Text = progress > 0 ? loc.Digitize($"{(int)Math.Round(progress * 100)}%") : "…";
            btn.Background = Kit.B("SirajPrimarySoftBrush");
            ToolTipService.SetToolTip(btn, loc["win_listen_cancel_download"]);
        }
        else if (downloaded)
        {
            icon.Visibility = Visibility.Visible;
            pctText.Visibility = Visibility.Collapsed;
            icon.IconKey = "download_done";
            icon.Brush = Kit.B("SirajPrimaryBrush");
            btn.Background = Kit.B("SirajPrimarySoftBrush");
            ToolTipService.SetToolTip(btn, $"{loc["win_listen_downloaded"]} · {loc["win_listen_remove_download"]}");
        }
        else
        {
            icon.Visibility = Visibility.Visible;
            pctText.Visibility = Visibility.Collapsed;
            icon.IconKey = "download";
            icon.Brush = Kit.B("SirajOnSurfaceVariantBrush");
            btn.Background = new SolidColorBrush(Colors.Transparent);
            ToolTipService.SetToolTip(btn, loc["win_listen_download"]);
        }
    }

    private void UpdateReciterHeroDownloadUi(Reciter reciter)
    {
        if (_downloadAllBtn == null || _deleteAllBtn == null || _batchProgressBar == null) return;
        var loc = Loc.Current;
        int saved = App.Media.DownloadedSurahCount(reciter.Id);
        var batch = App.Media.BatchProgressOf(reciter.Id);

        if (batch is { } b)
        {
            _downloadAllBtn.Content = $"{loc.Format("win_listen_downloading_batch", loc.Number(b.Done), loc.Number(b.Total))} · {loc["settings_cancel"]}";
            _downloadAllBtn.IsEnabled = true;
            _batchProgressBar.Visibility = Visibility.Visible;
            _batchProgressBar.Value = b.Total > 0 ? (double)b.Done / b.Total * 100.0 : 0;
        }
        else if (saved >= 114)
        {
            _downloadAllBtn.Content = loc["win_listen_downloaded"];
            _downloadAllBtn.IsEnabled = false;
            _batchProgressBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            _downloadAllBtn.Content = saved > 0
                ? $"{loc["win_listen_download_all"]} ({loc.Number(saved)}/{loc.Number(114)})"
                : loc["win_listen_download_all"];
            _downloadAllBtn.IsEnabled = true;
            _batchProgressBar.Visibility = Visibility.Collapsed;
        }
        _deleteAllBtn.Visibility = saved > 0 && batch == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateIndicatorsInPlace()
    {
        bool isListen = App.Media.Kind == MediaKind.Listen;
        string? activeReciterId = isListen ? App.Media.CurrentTrack?.ReciterId : null;
        int? activeSurah = isListen ? App.Media.CurrentTrack?.SurahNumber : null;
        bool isPlaying = isListen && App.Media.IsPlaying;

        if (_selectedReciter != null)
        {
            if (_reciterHeroAvatar != null)
            {
                bool heroPlaying = activeReciterId == _selectedReciter.Id && isPlaying;
                _reciterHeroAvatar.BorderBrush = Kit.B(heroPlaying ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
                _reciterHeroAvatar.BorderThickness = new Thickness(heroPlaying ? 2.2 : 1);
            }
            foreach (var c in _surahCards)
            {
                bool isThis = activeReciterId == _selectedReciter.Id && activeSurah == c.SurahNumber;
                bool playingThis = isThis && isPlaying;
                c.NumBox.Background = Kit.B(isThis ? "SirajPrimaryBrush" : "SirajPrimarySoftBrush");
                c.NumText.Foreground = Kit.B(isThis ? "SirajOnPrimaryBrush" : "SirajPrimaryBrush");
                c.TitleText.Foreground = Kit.B(isThis ? "SirajPrimaryBrush" : "SirajOnSurfaceBrush");
                c.Card.BorderBrush = Kit.Clone(isThis ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
                c.Card.Resources["ButtonBorderBrush"] = Kit.Clone(isThis ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
                c.TrailingIcon.IconKey = playingThis ? "pause" : "play";
                bool hasEq = c.Trailing.Children.Count > 1 && c.Trailing.Children[0] is EqualizerBars;
                if (playingThis && !hasEq)
                    c.Trailing.Children.Insert(0, new EqualizerBars(14) { IsActive = true });
                else if (!playingThis && hasEq)
                {
                    ((EqualizerBars)c.Trailing.Children[0]).IsActive = false;
                    c.Trailing.Children.RemoveAt(0);
                }
            }
            return;
        }

        foreach (var c in _hubCards)
        {
            bool activeHere = activeReciterId == c.ReciterId;
            bool playingHere = activeHere && isPlaying;
            c.Avatar.BorderBrush = Kit.B(playingHere ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
            c.Avatar.BorderThickness = new Thickness(playingHere ? 2.2 : 1);
            c.Pill.Background = Kit.B(activeHere ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush");
            c.PillText.Foreground = Kit.B(activeHere ? "SirajPrimaryBrush" : "SirajOnSurfaceVariantBrush");
            c.PlayBtn.Background = Kit.B(playingHere ? "SirajPrimaryBrush" : "SirajPrimarySoftBrush");
            c.PlayIcon.IconKey = playingHere ? "pause" : "play";
            c.PlayIcon.Brush = Kit.B(playingHere ? "SirajOnPrimaryBrush" : "SirajPrimaryBrush");
            c.Card.BorderBrush = Kit.Clone(activeHere ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
            c.Card.Resources["ButtonBorderBrush"] = Kit.Clone(activeHere ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
            bool hasEq = c.NameRow.Children.Count > 1 && c.NameRow.Children[1] is EqualizerBars;
            if (playingHere && !hasEq)
            {
                var eq = new EqualizerBars(12) { IsActive = true, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(eq, 1);
                c.NameRow.Children.Add(eq);
            }
            else if (!playingHere && hasEq)
            {
                ((EqualizerBars)c.NameRow.Children[1]).IsActive = false;
                c.NameRow.Children.RemoveAt(1);
            }
        }
    }

    private void RebuildView()
    {
        if (!IsLoaded) return;
        _builtStateKey = CurrentStateKey();
        if (_selectedReciter != null) ShowReciterDetail(_selectedReciter);
        else if (_selectedRare != null) ShowRareDetail(_selectedRare);
        else ShowHub();
    }

    private void UpdateAmbientChip()
    {
        if (_ambientLabel == null || _ambientBtn == null) return;
        var loc = Loc.Current;
        _ambientLabel.Text = App.Media.ActiveAmbientId is { } aid && ListeningLibrary.AmbientSounds.FirstOrDefault(a => a.Id == aid) is { } amb
            ? $"{loc["ambient_title"]}: {loc[amb.TitleKey]}"
            : loc["ambient_title"];
        _ambientBtn.BorderBrush = Kit.B(App.Media.ActiveAmbientId != null ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
    }

    private void ShowHub()
    {
        var loc = Loc.Current;
        _surahListHost = null;
        _rareTrackParts.Clear();
        _downloadAllBtn = null;
        _deleteAllBtn = null;
        _batchProgressBar = null;
        var (root, body) = Kit.Page(loc["listen_title"], loc["win_listen_subtitle"], 1140);

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var ambientInner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        ambientInner.Children.Add(SirajVectorIcon.Make("ambient_fountain", 16, Kit.B("SirajPrimaryBrush")));
        _ambientLabel = Kit.Text(loc["ambient_title"], "SirajBody", 13.5, bold: true);
        ambientInner.Children.Add(_ambientLabel);
        _ambientBtn = new Button
        {
            Content = ambientInner, Style = (Style)Application.Current.Resources["SirajButton"],
        };
        _ambientBtn.Click += (_, _) => FullPlayerOverlay.ShowAmbientFlyout(_ambientBtn, Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft);
        UpdateAmbientChip();
        actionsRow.Children.Add(_ambientBtn);

        var radioInner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        radioInner.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 57, 53)), VerticalAlignment = VerticalAlignment.Center });
        radioInner.Children.Add(Kit.Text(loc["radio_stations_title"], "SirajBody", 13.5, bold: true));
        var radioBtn = new Button { Content = radioInner, Style = (Style)Application.Current.Resources["SirajButton"] };
        radioBtn.Click += (_, _) => App.MainWindowInstance?.Navigate("radio", drillIn: true);
        actionsRow.Children.Add(radioBtn);
        body.Children.Add(actionsRow);

        var searchBox = Kit.Search(loc["listen_search_hint"], q =>
        {
            _query = q;
            FillHubReciters();
        });
        searchBox.Text = _query;
        body.Children.Add(searchBox);

        body.Children.Add(Ui.Segments<ListenFilter>(
        [
            (ListenFilter.All, loc["listen_filter_all"]),
            (ListenFilter.Murattal, loc["listen_filter_murattal"]),
            (ListenFilter.Mujawwad, loc["listen_filter_mujawwad"]),
            (ListenFilter.Teachers, loc["listen_filter_teachers"]),
            (ListenFilter.Riwayah, $"{loc["listen_riwayah_warsh_short"]} / {loc["listen_riwayah_qalun_short"]}"),
        ], _filter, f =>
        {
            _filter = f;
            FillHubReciters();
        }));

        _hubListHost = new StackPanel { Spacing = 14 };
        body.Children.Add(_hubListHost);
        FillHubReciters();
        Content = root;
    }

    private void FillHubReciters()
    {
        if (_hubListHost == null) return;
        int gen = ++_fillGen;
        _hubListHost.Children.Clear();
        _hubCards.Clear();
        _surahCards.Clear();
        _reciterHeroAvatar = null;
        var loc = Loc.Current;

        if (_filter == ListenFilter.All)
        {
            var matchingRare = ListeningLibrary.RareCollections.Where(r =>
                string.IsNullOrWhiteSpace(_query) ||
                r.NameAr.Contains(_query, StringComparison.OrdinalIgnoreCase) ||
                r.NameEn.Contains(_query, StringComparison.OrdinalIgnoreCase)).ToList();

            if (matchingRare.Count > 0)
            {
                _hubListHost.Children.Add(Ui.SectionWithIcon(loc["listen_rare_title"], "library_music"));
                foreach (var rare in matchingRare)
                {
                    var grid = new Grid { ColumnSpacing = 16 };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    grid.Children.Add(PortraitAvatar.Create(rare.PortraitFile, rare.Name(loc.Language), 64, 18));

                    var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
                    var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    top.Children.Add(Kit.Text(rare.Name(loc.Language), "SirajHeading", 17, bold: true));
                    top.Children.Add(Kit.Pill(loc["listen_rare_badge"], "SirajGoldSoftBrush", "SirajGoldBrush"));
                    txt.Children.Add(top);
                    txt.Children.Add(Kit.Text(loc["listen_zaher_bio"], "SirajCaption", 12.5));
                    Grid.SetColumn(txt, 1);
                    grid.Children.Add(txt);

                    var playRare = new Button
                    {
                        Content = Kit.Icon("play", 20, Kit.B("SirajOnPrimaryBrush")),
                        Width = 44, Height = 44, Padding = new Thickness(0), CornerRadius = new CornerRadius(22),
                        Background = Kit.B("SirajPrimaryBrush"), BorderThickness = new Thickness(0),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var col = rare;
                    playRare.Click += (_, _) => App.Media.PlayRare(col, 0);
                    Grid.SetColumn(playRare, 2);
                    grid.Children.Add(playRare);

                    _hubListHost.Children.Add(Kit.CardButton(grid, () =>
                    {
                        _selectedRare = col;
                        RebuildView();
                    },
                        name: rare.Name(loc.Language), padding: new Thickness(18, 16, 18, 16)));
                }
            }
        }

        var reciters = ListeningLibrary.AllReciters.Where(MatchesFilter).ToList();
        _hubListHost.Children.Add(Ui.SectionWithIcon($"{loc["listen_reciters_title"]} ({loc.Number(reciters.Count)})", "quick_listen"));

        if (reciters.Count == 0)
        {
            _listComplete = true;
            _hubListHost.Children.Add(Kit.Card(Kit.Text(loc["listen_no_results"], "SirajCaption")));
            return;
        }

        _listComplete = reciters.Count <= 18;
        int builtCount = 0;

        UIElement BuildReciterCard(Reciter reciter)
        {
            bool activeHere = App.Media.Kind == MediaKind.Listen && App.Media.CurrentTrack?.ReciterId == reciter.Id;
            bool playingHere = activeHere && App.Media.IsPlaying;
            string? art = ListeningLibrary.PortraitFiles.TryGetValue(reciter.Id, out var f) ? $"Portraits/{f}" : null;

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avatar = PortraitAvatar.Create(art, reciter.Name(loc.Language), 50, 25, activeRing: playingHere);
            grid.Children.Add(avatar);

            var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
            var nameRow = new Grid { ColumnSpacing = 6 };
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var nameTb = Kit.Text(reciter.Name(loc.Language), "SirajHeading", 14.5, bold: true);
            nameTb.MaxLines = 1;
            nameTb.TextWrapping = TextWrapping.NoWrap;
            nameTb.TextTrimming = TextTrimming.CharacterEllipsis;
            nameRow.Children.Add(nameTb);
            if (playingHere)
            {
                var eq = new EqualizerBars(12) { IsActive = true, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(eq, 1);
                nameRow.Children.Add(eq);
            }
            txt.Children.Add(nameRow);

            string badge = reciter.IsTeacher
                ? loc["listen_filter_teachers"]
                : !string.IsNullOrEmpty(reciter.Riwayah) && !reciter.Riwayah.Contains("حفص")
                    ? reciter.Riwayah
                    : reciter.StyleName(loc.Language) ?? loc["listen_filter_murattal"];
            var pillRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var pill = Kit.Pill(badge, activeHere ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush",
                activeHere ? "SirajPrimaryBrush" : "SirajOnSurfaceVariantBrush");
            pillRow.Children.Add(pill);

            int savedCount = App.Media.DownloadedSurahCount(reciter.Id);
            string savedText = savedCount >= 114 ? loc["win_listen_offline_badge"] : loc.Format("win_listen_saved_count", loc.Number(savedCount));
            var offlinePill = Kit.Pill(savedText, "SirajPrimarySoftBrush", "SirajPrimaryBrush");
            offlinePill.Visibility = savedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            pillRow.Children.Add(offlinePill);
            txt.Children.Add(pillRow);
            Grid.SetColumn(txt, 1);
            grid.Children.Add(txt);

            var playIcon = Kit.Icon(playingHere ? "pause" : "play", 16,
                Kit.B(playingHere ? "SirajOnPrimaryBrush" : "SirajPrimaryBrush"));
            var play = new Button
            {
                Content = playIcon,
                Width = 36, Height = 36, Padding = new Thickness(0), CornerRadius = new CornerRadius(18),
                Background = Kit.B(playingHere ? "SirajPrimaryBrush" : "SirajPrimarySoftBrush"),
                BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
            };
            var r = reciter;
            play.Click += (_, _) =>
            {
                if (App.Media.Kind == MediaKind.Listen && App.Media.CurrentTrack?.ReciterId == r.Id)
                    App.Media.TogglePlayPause();
                else
                    App.Media.PlayReciterSurah(r, 1);
            };
            Grid.SetColumn(play, 2);
            grid.Children.Add(play);

            var card = Kit.CardButton(grid, () =>
            {
                _selectedReciter = r;
                _surahQuery = "";
                RebuildView();
            },
                name: reciter.Name(loc.Language), padding: new Thickness(14, 12, 14, 12));
            if (activeHere) card.BorderBrush = Kit.B("SirajPrimaryBrush");
            _hubCards.Add(new HubCardParts(reciter.Id, avatar, nameRow, pill, (TextBlock)pill.Child, offlinePill, (TextBlock)offlinePill.Child, play, playIcon, card));
            builtCount++;
            if (builtCount >= reciters.Count) _listComplete = true;
            return card;
        }

        _hubListHost.Children.Add(Kit.ChunkedColumns(
            310, 12, reciters, firstBatch: 18, batchSize: 18,
            BuildReciterCard,
            () => IsLoaded && _fillGen == gen,
            DispatcherQueue));
    }

    private void ShowReciterDetail(Reciter reciter)
    {
        var loc = Loc.Current;
        _hubListHost = null;
        _hubCards.Clear();
        var (root, body) = Kit.Page(reciter.Name(loc.Language), reciter.Riwayah ?? loc["listen_riwayah"], 980,
            back: () =>
            {
                _selectedReciter = null;
                RebuildView();
            });

        string? art = ListeningLibrary.PortraitFiles.TryGetValue(reciter.Id, out var f) ? $"Portraits/{f}" : null;
        bool playingReciter = App.Media.Kind == MediaKind.Listen && App.Media.CurrentTrack?.ReciterId == reciter.Id && App.Media.IsPlaying;

        var hero = new Grid { ColumnSpacing = 20 };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _reciterHeroAvatar = PortraitAvatar.Create(art, reciter.Name(loc.Language), 96, 26, activeRing: playingReciter);
        hero.Children.Add(_reciterHeroAvatar);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
        info.Children.Add(Kit.Text(reciter.Name(loc.Language), "SirajTitle", 24, bold: true));
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (reciter.StyleName(loc.Language) is { } style)
            pills.Children.Add(Kit.Pill(style, "SirajPrimarySoftBrush", "SirajPrimaryBrush"));
        pills.Children.Add(Kit.Pill(reciter.Riwayah ?? loc["listen_riwayah"], "SirajGlassPillBrush", "SirajOnSurfaceVariantBrush"));
        info.Children.Add(pills);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        btns.Children.Add(Ui.Button(loc["play"], () => App.Media.PlayReciterSurah(reciter, 1), primary: true));
        btns.Children.Add(Ui.Button(loc["listen_shuffle"], () =>
        {
            if (!App.Media.Shuffle) App.Media.ToggleShuffle();
            App.Media.PlayReciterSurah(reciter, Random.Shared.Next(1, 115));
        }));
        _downloadAllBtn = Ui.Button(loc["win_listen_download_all"], () =>
        {
            if (App.Media.IsBatchDownloading(reciter.Id))
                App.Media.CancelBatchDownload(reciter.Id);
            else
                App.Media.DownloadAllSurahs(reciter);
        });
        btns.Children.Add(_downloadAllBtn);

        _deleteAllBtn = new Button
        {
            Content = Kit.Icon("delete", 16, Kit.B("SirajOnSurfaceVariantBrush")),
            Width = 38, Height = 38, Padding = new Thickness(0), CornerRadius = new CornerRadius(12),
            Background = Kit.B("SirajGlassPillBrush"), BorderBrush = Kit.B("SirajGlassBorderBrush"), BorderThickness = new Thickness(1),
            UseSystemFocusVisuals = false, Visibility = Visibility.Collapsed,
        };
        ToolTipService.SetToolTip(_deleteAllBtn, loc["win_listen_delete_all"]);
        _deleteAllBtn.Click += (_, _) =>
        {
            var confirm = new MenuFlyout();
            var del = new MenuFlyoutItem { Text = loc["win_listen_delete_all"] };
            del.Click += (_, _) => App.Media.DeleteReciterDownloads(reciter.Id);
            confirm.Items.Add(del);
            confirm.ShowAt(_deleteAllBtn);
        };
        btns.Children.Add(_deleteAllBtn);
        info.Children.Add(btns);

        _batchProgressBar = new ProgressBar
        {
            Minimum = 0, Maximum = 100, Height = 5, CornerRadius = new CornerRadius(3),
            Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0),
            Foreground = Kit.B("SirajPrimaryBrush"), Background = Kit.B("SirajSurfaceContainerHighBrush"),
        };
        info.Children.Add(_batchProgressBar);
        UpdateReciterHeroDownloadUi(reciter);
        Grid.SetColumn(info, 1);
        hero.Children.Add(info);
        body.Children.Add(Kit.Card(hero, new Thickness(24)));

        var search = Kit.Search(loc["listen_search_surah_hint"], q =>
        {
            _surahQuery = q;
            FillReciterSurahs(reciter);
        });
        search.Text = _surahQuery;
        body.Children.Add(search);

        _surahListHost = new StackPanel { Spacing = 8 };
        body.Children.Add(_surahListHost);
        FillReciterSurahs(reciter);
        Content = root;
    }

    private void FillReciterSurahs(Reciter reciter)
    {
        if (_surahListHost == null) return;
        int gen = ++_surahGen;
        _surahListHost.Children.Clear();
        _surahCards.Clear();
        var loc = Loc.Current;
        bool ready = App.Quran.Status == QuranService.State.Ready;

        var matches = new List<(int Number, string Title, string Secondary)>(114);
        for (int n = 1; n <= 114; n++)
        {
            string title = MediaHubService.SurahTitle(n, loc.Language);
            string secondary = ready && !loc.IsRtl ? App.Quran.Database.Surah(n).Name : "";
            if (!string.IsNullOrWhiteSpace(_surahQuery))
            {
                bool match = title.Contains(_surahQuery, StringComparison.OrdinalIgnoreCase) ||
                             secondary.Contains(_surahQuery, StringComparison.OrdinalIgnoreCase) ||
                             n.ToString().Contains(_surahQuery.Trim());
                if (!match) continue;
            }
            matches.Add((n, title, secondary));
        }

        void AppendRange(int from, int to)
        {
            if (_surahListHost == null) return;
            for (int i = from; i < to; i++)
            {
                var (n, title, secondary) = matches[i];
                bool isThis = App.Media.Kind == MediaKind.Listen &&
                              App.Media.CurrentTrack?.ReciterId == reciter.Id &&
                              App.Media.CurrentTrack?.SurahNumber == n;
                bool playingThis = isThis && App.Media.IsPlaying;

                var row = new Grid { ColumnSpacing = 14 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var numText = Kit.Text(loc.Number(n), "SirajCaption", 12.5, bold: true,
                    brush: Kit.B(isThis ? "SirajOnPrimaryBrush" : "SirajPrimaryBrush"));
                numText.HorizontalAlignment = HorizontalAlignment.Center;
                numText.VerticalAlignment = VerticalAlignment.Center;
                var num = new Border
                {
                    Width = 36, Height = 36, CornerRadius = new CornerRadius(11),
                    Background = Kit.B(isThis ? "SirajPrimaryBrush" : "SirajPrimarySoftBrush"),
                    Child = numText,
                };
                row.Children.Add(num);

                var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
                var titleTb = Kit.Text(title, "SirajHeading", 15, bold: true,
                    brush: Kit.B(isThis ? "SirajPrimaryBrush" : "SirajOnSurfaceBrush"));
                txt.Children.Add(titleTb);
                if (!string.IsNullOrEmpty(secondary)) txt.Children.Add(Kit.Text(secondary, "SirajCaption", 12.5));
                Grid.SetColumn(txt, 1);
                row.Children.Add(txt);

                var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                if (playingThis) trailing.Children.Add(new EqualizerBars(14) { IsActive = true });

                int surahNum = n;
                var dlIcon = Kit.Icon("download", 16, Kit.B("SirajOnSurfaceVariantBrush"));
                var dlPct = Kit.Tabular(Kit.Text("", "SirajCaption", 11, bold: true, brush: Kit.B("SirajPrimaryBrush")));
                dlPct.Visibility = Visibility.Collapsed;
                var dlHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                dlHost.Children.Add(dlIcon);
                dlHost.Children.Add(dlPct);
                var dlBtn = new Button
                {
                    Content = dlHost, Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17),
                    Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                    UseSystemFocusVisuals = false,
                };
                string dlKey = MediaHubService.SurahDownloadKey(reciter.Id, surahNum);
                ApplyDownloadButtonState(dlBtn, dlIcon, dlPct, App.Media.IsSurahDownloaded(reciter.Id, surahNum), App.Media.DownloadProgressOf(dlKey));
                dlBtn.Click += (_, _) =>
                {
                    if (App.Media.IsDownloading(dlKey))
                    {
                        App.Media.CancelDownload(dlKey);
                    }
                    else if (App.Media.IsSurahDownloaded(reciter.Id, surahNum))
                    {
                        var menu = new MenuFlyout();
                        var rm = new MenuFlyoutItem { Text = loc["win_listen_remove_download"] };
                        rm.Click += (_, _) => App.Media.DeleteSurahDownload(reciter.Id, surahNum);
                        menu.Items.Add(rm);
                        menu.ShowAt(dlBtn);
                    }
                    else
                    {
                        _ = App.Media.DownloadSurahAsync(reciter, surahNum);
                    }
                };
                trailing.Children.Add(dlBtn);

                var trailingIcon = Kit.Icon(playingThis ? "pause" : "play", 17, Kit.B("SirajPrimaryBrush"));
                trailing.Children.Add(trailingIcon);
                Grid.SetColumn(trailing, 2);
                row.Children.Add(trailing);

                var card = Kit.CardButton(row, () =>
                {
                    if (App.Media.Kind == MediaKind.Listen &&
                        App.Media.CurrentTrack?.ReciterId == reciter.Id &&
                        App.Media.CurrentTrack?.SurahNumber == surahNum)
                    {
                        App.Media.TogglePlayPause();
                    }
                    else
                    {
                        App.Media.PlayReciterSurah(reciter, surahNum);
                    }
                }, name: title, padding: new Thickness(14, 10, 16, 10));
                if (isThis) card.BorderBrush = Kit.B("SirajPrimaryBrush");
                _surahCards.Add(new SurahCardParts(surahNum, num, numText, titleTb, trailing, trailingIcon, dlBtn, dlIcon, dlPct, card));
                _surahListHost.Children.Add(card);
            }
        }

        int initial = Math.Min(20, matches.Count);
        _listComplete = initial >= matches.Count;
        AppendRange(0, initial);
        if (initial < matches.Count)
        {
            int next = initial;
            void Pump()
            {
                if (!IsLoaded || _surahGen != gen || _selectedReciter?.Id != reciter.Id) return;
                int end = Math.Min(next + 24, matches.Count);
                AppendRange(next, end);
                next = end;
                if (next < matches.Count)
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Pump);
                else
                    _listComplete = true;
            }
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Pump);
        }
    }

    private void ShowRareDetail(RareCollection collection)
    {
        var loc = Loc.Current;
        _hubListHost = null;
        _surahListHost = null;
        _rareTrackParts.Clear();
        _downloadAllBtn = null;
        _deleteAllBtn = null;
        _batchProgressBar = null;
        var (root, body) = Kit.Page(collection.Name(loc.Language), loc["listen_zaher_bio"], 980,
            back: () =>
            {
                _selectedRare = null;
                RebuildView();
            });

        var hero = new Grid { ColumnSpacing = 20 };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hero.Children.Add(PortraitAvatar.Create(collection.PortraitFile, collection.Name(loc.Language), 96, 26));
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
        info.Children.Add(Kit.Pill(loc["listen_rare_label"], "SirajGoldSoftBrush", "SirajGoldBrush"));
        info.Children.Add(Kit.Text(loc["listen_zaher_bio"], "SirajBody"));
        var playAll = Ui.Button(loc["play"], () => App.Media.PlayRare(collection, 0), primary: true);
        playAll.HorizontalAlignment = HorizontalAlignment.Left;
        info.Children.Add(playAll);
        Grid.SetColumn(info, 1);
        hero.Children.Add(info);
        body.Children.Add(Kit.Card(hero, new Thickness(24)));

        var list = new StackPanel { Spacing = 8 };
        for (int i = 0; i < collection.Tracks.Count; i++)
        {
            var tr = collection.Tracks[i];
            string id = $"{collection.Id}:{i}";
            bool isThis = App.Media.Kind == MediaKind.Listen && App.Media.CurrentTrack?.Id == id;
            bool playingThis = isThis && App.Media.IsPlaying;
            string title = string.Join(" · ", tr.Surahs.Select(s => MediaHubService.SurahTitle(s, loc.Language)));
            string dur = loc.Format("listen_duration_m", loc.Number(Math.Max(1, tr.DurationSec / 60)));

            var row = new Grid { ColumnSpacing = 14 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var txt = new StackPanel { Spacing = 3 };
            txt.Children.Add(Kit.Text(title, "SirajHeading", 15.5, bold: true,
                brush: Kit.B(isThis ? "SirajPrimaryBrush" : "SirajOnSurfaceBrush")));
            var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            meta.Children.Add(Kit.Text(dur, "SirajCaption", 12));
            if (tr.WholeSurah) meta.Children.Add(Kit.Pill(loc["listen_rare_whole_badge"], "SirajPrimarySoftBrush", "SirajPrimaryBrush"));
            txt.Children.Add(meta);
            row.Children.Add(txt);

            var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (playingThis) trailing.Children.Add(new EqualizerBars(14) { IsActive = true });

            int idx = i;
            var rDlIcon = Kit.Icon("download", 16, Kit.B("SirajOnSurfaceVariantBrush"));
            var rDlPct = Kit.Tabular(Kit.Text("", "SirajCaption", 11, bold: true, brush: Kit.B("SirajPrimaryBrush")));
            rDlPct.Visibility = Visibility.Collapsed;
            var rDlHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            rDlHost.Children.Add(rDlIcon);
            rDlHost.Children.Add(rDlPct);
            var rDlBtn = new Button
            {
                Content = rDlHost, Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(17),
                Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
                UseSystemFocusVisuals = false,
            };
            string rKey = MediaHubService.RareDownloadKey(collection.Id, idx);
            ApplyDownloadButtonState(rDlBtn, rDlIcon, rDlPct, App.Media.IsRareDownloaded(collection.Id, idx), App.Media.DownloadProgressOf(rKey));
            rDlBtn.Click += (_, _) =>
            {
                if (App.Media.IsDownloading(rKey))
                    App.Media.CancelDownload(rKey);
                else if (App.Media.IsRareDownloaded(collection.Id, idx))
                {
                    var menu = new MenuFlyout();
                    var rm = new MenuFlyoutItem { Text = loc["win_listen_remove_download"] };
                    rm.Click += (_, _) => App.Media.DeleteRareDownload(collection.Id, idx);
                    menu.Items.Add(rm);
                    menu.ShowAt(rDlBtn);
                }
                else
                    _ = App.Media.DownloadRareTrackAsync(collection, idx);
            };
            trailing.Children.Add(rDlBtn);
            _rareTrackParts.Add(new RareTrackParts(collection.Id, idx, rDlBtn, rDlIcon, rDlPct));

            trailing.Children.Add(Kit.Icon(playingThis ? "pause" : "play", 18, Kit.B("SirajPrimaryBrush")));
            Grid.SetColumn(trailing, 1);
            row.Children.Add(trailing);

            var btn = Kit.CardButton(row, () =>
            {
                if (isThis) App.Media.TogglePlayPause();
                else App.Media.PlayRare(collection, idx);
            }, name: title, padding: new Thickness(18, 12, 18, 12));
            if (isThis) btn.BorderBrush = Kit.B("SirajPrimaryBrush");
            list.Children.Add(btn);
        }
        body.Children.Add(list);
        Content = root;
    }

    private bool MatchesFilter(Reciter r)
    {
        if (!string.IsNullOrWhiteSpace(_query))
        {
            var q = _query.Trim();
            if (!r.NameAr.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !r.NameEn.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !(r.NameTr?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) &&
                !(r.NameUr?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
                return false;
        }
        return _filter switch
        {
            ListenFilter.Murattal => !r.IsTeacher && string.Equals(r.Style, "Murattal", StringComparison.OrdinalIgnoreCase) && (r.Riwayah == null || r.Riwayah.Contains("حفص")),
            ListenFilter.Mujawwad => !r.IsTeacher && (string.Equals(r.Style, "Mujawwad", StringComparison.OrdinalIgnoreCase) || string.Equals(r.Style, "Muallim", StringComparison.OrdinalIgnoreCase)),
            ListenFilter.Teachers => r.IsTeacher,
            ListenFilter.Riwayah => r.Riwayah != null && !r.Riwayah.Contains("حفص"),
            _ => true,
        };
    }
}
