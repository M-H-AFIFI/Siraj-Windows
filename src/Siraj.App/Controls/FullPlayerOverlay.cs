using System.Diagnostics;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Siraj.App.Services;
using Siraj.Core.Audio;

namespace Siraj.App.Controls;

public sealed class FullPlayerOverlay : UserControl
{
    private static readonly Stopwatch BreatheClock = Stopwatch.StartNew();

    private readonly Border _backdrop;
    private readonly Grid _cardHost;
    private readonly Border _card;
    private readonly Border _artHalo;
    private readonly TextBlock _sourceHeading = Kit.Text("", "SirajCaption", 12);
    private readonly TextBlock _sourceName = Kit.Text("", "SirajBody", 14, bold: true);
    private readonly ContentControl _artSlot = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _title = Kit.Text("", "SirajTitle", 22);
    private readonly TextBlock _artist = Kit.Text("", "SirajBody", 14.5, brush: Kit.B("SirajOnSurfaceVariantBrush"));
    private readonly StackPanel _pills = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly WavyProgressBar _scrubber = new();
    private readonly TextBlock _elapsed = Kit.Tabular(Kit.Text("0:00", "SirajCaption", 12));
    private readonly TextBlock _remaining = Kit.Tabular(Kit.Text("--:--", "SirajCaption", 12));
    private readonly Grid _scrubberBlock = new() { RowSpacing = 4 };
    private readonly StackPanel _ambientVolBlock = new() { Spacing = 4, Visibility = Visibility.Collapsed };
    private readonly TextBlock _ambientVolLabel = Kit.Tabular(Kit.Text("", "SirajCaption", 12));
    private readonly Slider _ambientVolSlider = new() { Minimum = 5, Maximum = 100, StepFrequency = 5 };
    private readonly StackPanel _transport = new() { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
    private readonly Button _shuffleBtn, _prevBtn, _back10Btn, _playBtn, _fwd10Btn, _nextBtn, _repeatBtn;
    private readonly SirajVectorIcon _playIcon;
    private readonly SirajVectorIcon _repeatIcon;
    private readonly StackPanel _extrasRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _speedBtn, _sleepBtn, _ambientBtn, _ambientPillBtn;
    private readonly SirajVectorIcon _ambientPillIcon;
    private readonly TextBlock _ambientPillText;
    private bool _breathing;
    private bool _syncingAmbientVol;
    private bool _isOpen;
    private bool _subscribed;
    private int _animToken;

    public bool IsOpen => _isOpen;

    public event Action<bool>? OpenChanged;

    public FullPlayerOverlay()
    {
        Visibility = Visibility.Collapsed;

        _title.HorizontalTextAlignment = TextAlignment.Center;
        _title.HorizontalAlignment = HorizontalAlignment.Center;
        _artist.HorizontalTextAlignment = TextAlignment.Center;
        _artist.HorizontalAlignment = HorizontalAlignment.Center;
        _sourceHeading.HorizontalAlignment = HorizontalAlignment.Center;
        _sourceName.HorizontalAlignment = HorizontalAlignment.Center;

        var topBar = new Grid();
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var closeBtn = CircleBtn("expand_more", 38, Close);
        ToolTipService.SetToolTip(closeBtn, Loc.Current["close"]);
        AutomationProperties.SetName(closeBtn, Loc.Current["close"]);
        topBar.Children.Add(closeBtn);

        var headingStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        headingStack.Children.Add(_sourceHeading);
        headingStack.Children.Add(_sourceName);
        Grid.SetColumn(headingStack, 1);
        topBar.Children.Add(headingStack);

        _ambientBtn = CircleBtn("ambient_fountain", 38, () => ShowAmbientFlyout(_ambientBtn!, FlyoutPlacementMode.BottomEdgeAlignedRight));
        Grid.SetColumn(_ambientBtn, 2);
        topBar.Children.Add(_ambientBtn);

        _scrubber.SeekRequested += f =>
        {
            if (App.Media.Duration > TimeSpan.Zero)
                App.Media.Seek(TimeSpan.FromMilliseconds(f * App.Media.Duration.TotalMilliseconds));
        };
        _scrubberBlock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _scrubberBlock.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _scrubberBlock.Children.Add(_scrubber);
        var timeRow = new Grid { FlowDirection = FlowDirection.LeftToRight };
        timeRow.Children.Add(_elapsed);
        _remaining.HorizontalAlignment = HorizontalAlignment.Right;
        timeRow.Children.Add(_remaining);
        Grid.SetRow(timeRow, 1);
        _scrubberBlock.Children.Add(timeRow);

        var volHeader = new Grid();
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        volHeader.Children.Add(Kit.Text(Loc.Current["ambient_volume"], "SirajCaption", 12));
        Grid.SetColumn(_ambientVolLabel, 1);
        volHeader.Children.Add(_ambientVolLabel);
        _ambientVolSlider.ValueChanged += (_, e) =>
        {
            if (_syncingAmbientVol) return;
            App.Media.SetAmbientVolume(e.NewValue / 100.0);
            _ambientVolLabel.Text = Loc.Current.Digitize($"{(int)Math.Round(e.NewValue)}%");
        };
        _ambientVolBlock.Children.Add(volHeader);
        _ambientVolBlock.Children.Add(_ambientVolSlider);

        _shuffleBtn = CircleBtn("shuffle", 38, () => App.Media.ToggleShuffle());
        _prevBtn = CircleBtn("skip_previous", 42, () => App.Media.Previous());
        _back10Btn = CircleBtn("replay_10", 38, () => App.Media.SeekBy(-10));
        _playIcon = Kit.Icon("play", 26, Kit.B("SirajOnPrimaryBrush"));
        _playBtn = new Button
        {
            Content = _playIcon, Width = 60, Height = 60, Padding = new Thickness(0), CornerRadius = new CornerRadius(30),
            Background = Kit.B("SirajPrimaryBrush"), BorderThickness = new Thickness(0),
            UseSystemFocusVisuals = false,
        };
        _playBtn.Click += (_, _) => App.Media.TogglePlayPause();
        Kit.Lift(_playBtn);
        _fwd10Btn = CircleBtn("forward_30", 38, () => App.Media.SeekBy(30));
        _nextBtn = CircleBtn("skip_next", 42, () => App.Media.Next());
        _repeatIcon = Kit.Icon("repeat", 18, Kit.B("SirajOnSurfaceBrush"));
        _repeatBtn = new Button
        {
            Content = _repeatIcon, Width = 38, Height = 38, Padding = new Thickness(0), CornerRadius = new CornerRadius(19),
            Background = Kit.B("SirajGlassPillBrush"), BorderBrush = Kit.B("SirajGlassBorderBrush"), BorderThickness = new Thickness(1),
            UseSystemFocusVisuals = false,
        };
        _repeatBtn.Click += (_, _) => App.Media.CycleRepeat();

        _transport.Children.Add(_shuffleBtn);
        _transport.Children.Add(_prevBtn);
        _transport.Children.Add(_back10Btn);
        _transport.Children.Add(_playBtn);
        _transport.Children.Add(_fwd10Btn);
        _transport.Children.Add(_nextBtn);
        _transport.Children.Add(_repeatBtn);

        _speedBtn = PillAction("1×", () => ShowSpeedFlyout(_speedBtn!));
        _sleepBtn = PillAction("", () => ShowSleepFlyout(_sleepBtn!));

        _ambientPillIcon = SirajVectorIcon.Make("ambient_fountain", 14, Kit.B("SirajOnSurfaceBrush"));
        _ambientPillText = Kit.Text("", "SirajCaption", 12.5, bold: true, brush: Kit.B("SirajOnSurfaceBrush"));
        var ambInner = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        ambInner.Children.Add(_ambientPillIcon);
        ambInner.Children.Add(_ambientPillText);
        _ambientPillBtn = new Button
        {
            Content = ambInner, CornerRadius = new CornerRadius(16), Padding = new Thickness(13, 6, 13, 6),
            Background = Kit.B("SirajGlassPillBrush"), BorderBrush = Kit.B("SirajGlassBorderBrush"), BorderThickness = new Thickness(1),
            UseSystemFocusVisuals = false,
        };
        _ambientPillBtn.Click += (_, _) => ShowAmbientFlyout(_ambientPillBtn, FlyoutPlacementMode.Top);

        _extrasRow.Children.Add(_speedBtn);
        _extrasRow.Children.Add(_ambientPillBtn);
        _extrasRow.Children.Add(_sleepBtn);

        var body = new StackPanel { Spacing = 13, MaxWidth = 500, HorizontalAlignment = HorizontalAlignment.Stretch };
        var grabber = new Border
        {
            Width = 40, Height = 4, CornerRadius = new CornerRadius(2),
            Background = Kit.B("SirajOutlineVariantBrush"), Opacity = 0.50,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -2, 0, -2),
        };
        body.Children.Add(grabber);
        body.Children.Add(topBar);

        _artHalo = new Border
        {
            Width = 196, Height = 196, CornerRadius = new CornerRadius(30),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = Kit.B("SirajPrimarySoftBrush"),
            BorderBrush = Kit.B("SirajPrimaryBorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7),
            Child = _artSlot,
        };
        _artHalo.CenterPoint = new Vector3(98, 98, 0);
        body.Children.Add(_artHalo);

        var info = new StackPanel { Spacing = 2 };
        info.Children.Add(_title);
        info.Children.Add(_artist);
        body.Children.Add(info);
        body.Children.Add(_pills);
        body.Children.Add(_scrubberBlock);
        body.Children.Add(_ambientVolBlock);
        body.Children.Add(_transport);
        body.Children.Add(_extrasRow);

        var scroller = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
            Padding = new Thickness(26, 18, 26, 22),
        };

        _card = new Border
        {
            CornerRadius = new CornerRadius(28),
            Padding = new Thickness(0),
            Background = Kit.B("SirajGlassElevatedBrush"),
            BorderBrush = Kit.B("SirajGlassBorderBrush"),
            BorderThickness = new Thickness(1),
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 32),
            MaxWidth = 548,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = scroller,
        };

        // Keep Composition translation/scale animations on _cardHost so they never clash with _card's ThemeShadow Translation.
        _cardHost = new Grid
        {
            Margin = new Thickness(24, 14, 24, 20),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _cardHost.Children.Add(_card);
        ElementCompositionPreview.SetIsTranslationEnabled(_cardHost, true);

        _backdrop = new Border
        {
            Background = new SolidColorBrush(ColorHelper.FromArgb(156, 4, 8, 14)),
        };
        _backdrop.Tapped += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, _backdrop)) Close();
        };

        var root = new Grid();
        root.Children.Add(_backdrop);
        root.Children.Add(_cardHost);
        KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
        Content = root;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void ReleaseResources()
    {
        _isOpen = false;
        _animToken++;
        Visibility = Visibility.Collapsed;
        SetBreathing(false);
        _artSlot.Content = null;
        _pills.Children.Clear();
        _scrubber.IsPlaying = false;
        _scrubber.ReleaseSwapChain();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            App.Media.Changed += Refresh;
            App.Media.PositionTick += UpdateProgress;
            Views.MainWindow.ActiveChanged += OnActiveChanged;
            _subscribed = true;
        }
        if (_isOpen) Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            App.Media.Changed -= Refresh;
            App.Media.PositionTick -= UpdateProgress;
            Views.MainWindow.ActiveChanged -= OnActiveChanged;
            _subscribed = false;
        }
        SetBreathing(false);
    }

    private void SetBreathing(bool on)
    {
        if (_breathing == on) return;
        _breathing = on;
        if (on)
        {
            CompositionTarget.Rendering += OnRenderBreathe;
        }
        else
        {
            CompositionTarget.Rendering -= OnRenderBreathe;
            _artHalo.Scale = Vector3.One;
        }
    }

    private void OnRenderBreathe(object? sender, object e)
    {
        if (!_isOpen || Visibility != Visibility.Visible || !Views.MainWindow.IsActive || !App.Media.IsAnyPlaying || !Kit.Motion)
        {
            SetBreathing(false);
            return;
        }
        float s = 1f + 0.016f * MathF.Sin((float)BreatheClock.Elapsed.TotalSeconds * 1.45f);
        _artHalo.Scale = new Vector3(s, s, 1f);
    }

    private void OnActiveChanged()
    {
        if (!_isOpen) return;
        bool activePlay = Views.MainWindow.IsActive && App.Media.IsAnyPlaying;
        _scrubber.IsPlaying = Views.MainWindow.IsActive && App.Media.IsPlaying && App.Media.Kind == MediaKind.Listen;
        SetBreathing(activePlay && Kit.Motion);
    }

    public void Open()
    {
        if (!App.Media.HasAnyAudio) return;
        _isOpen = true;
        _animToken++;
        Visibility = Visibility.Visible;
        Refresh();
        OpenChanged?.Invoke(true);
        Kit.AnimateIn(_backdrop, 0, 0, 1f, 115);
        Kit.AnimateIn(_cardHost, 0, 14, 0.975f, 150);
        SetBreathing(Views.MainWindow.IsActive && App.Media.IsAnyPlaying && Kit.Motion);
    }

    public void Close()
    {
        if (!_isOpen && Visibility == Visibility.Collapsed) return;
        _isOpen = false;
        _scrubber.IsPlaying = false;
        SetBreathing(false);
        OpenChanged?.Invoke(false);
        int token = ++_animToken;
        Kit.FadeTo(_backdrop, 0f, 100);
        Kit.AnimateOut(_cardHost, 0, 12, 0.975f, 100, () =>
        {
            if (_animToken == token && !_isOpen) Visibility = Visibility.Collapsed;
        });
    }

    private void Refresh()
    {
        if (!App.Media.HasAnyAudio)
        {
            Close();
            return;
        }
        if (!_isOpen)
        {
            _scrubber.IsPlaying = false;
            SetBreathing(false);
            return;
        }
        var loc = Loc.Current;
        bool hasMedia = App.Media.HasMedia;
        bool isRadio = hasMedia && App.Media.Kind == MediaKind.Radio;
        bool isAmbientOnly = !hasMedia && App.Media.HasAmbient;

        _pills.Children.Clear();
        if (isRadio && App.Media.CurrentStation is { } st)
        {
            _sourceHeading.Text = loc["radio_live_badge"];
            _sourceName.Text = st.HasPlace ? st.Location(loc.Language) : loc["radio_stations_title"];
            _artSlot.Content = PortraitAvatar.Create(st.ArtworkFile, st.Name(loc.Language), 182, 24, activeRing: App.Media.IsPlaying);
            _title.Text = st.Name(loc.Language);
            _artist.Text = st.Description(loc.Language);
            _pills.Children.Add(Kit.Pill(App.Media.IsBuffering ? loc["radio_connecting"] : loc["radio_live_badge"], "SirajPrimarySoftBrush", "SirajPrimaryBrush"));
        }
        else if (hasMedia && App.Media.CurrentTrack is { } tr)
        {
            _sourceHeading.Text = loc["listen_playing_from"];
            _sourceName.Text = tr.Subtitle;
            _artSlot.Content = PortraitAvatar.Create(tr.Artwork, tr.Subtitle, 182, 24, activeRing: App.Media.IsPlaying);
            _title.Text = tr.Title;
            _artist.Text = tr.Subtitle;
            bool offline = App.Media.IsCurrentTrackOffline;
            _pills.Children.Add(Kit.Pill(offline ? loc["win_listen_offline_badge"] : loc["listen_streaming"], "SirajPrimarySoftBrush", "SirajPrimaryBrush"));
        }
        else if (isAmbientOnly && App.Media.ActiveAmbientId is { } onlyId &&
                 ListeningLibrary.AmbientSounds.FirstOrDefault(a => a.Id == onlyId) is { } onlyAmb)
        {
            _sourceHeading.Text = loc["ambient_title"];
            _sourceName.Text = loc[onlyAmb.TitleKey];
            _artSlot.Content = new Border
            {
                Width = 182, Height = 182, CornerRadius = new CornerRadius(24),
                Background = Kit.B("SirajPrimarySoftBrush"),
                Child = SirajVectorIcon.Make(onlyAmb.IconKey, 64, Kit.B("SirajPrimaryBrush")),
            };
            _title.Text = loc[onlyAmb.TitleKey];
            _artist.Text = App.Media.AmbientLoading ? loc["win_ambient_loading"] : loc["ambient_subtitle"];
            _pills.Children.Add(Kit.Pill(loc["ambient_title"], "SirajPrimarySoftBrush", "SirajPrimaryBrush"));
        }

        AmbientSoundInfo? activeAmb = App.Media.ActiveAmbientId is { } ambId
            ? ListeningLibrary.AmbientSounds.FirstOrDefault(a => a.Id == ambId)
            : null;
        if (!isAmbientOnly && activeAmb != null)
            _pills.Children.Add(Kit.Pill(loc[activeAmb.TitleKey], "SirajSecondaryContainerBrush", "SirajOnSecondaryContainerBrush"));
        if (App.Media.HasSleepTimer)
        {
            string label = App.Media.SleepAtEndOfTrack
                ? loc["player_sleep_at_end"]
                : loc.Format("player_sleep_remaining", FormatClock(App.Media.SleepRemaining ?? TimeSpan.Zero));
            _pills.Children.Add(Kit.Pill(label, "SirajGoldSoftBrush", "SirajGoldBrush"));
        }

        bool isPlayingNow = App.Media.IsAnyPlaying;
        _playIcon.IconKey = isPlayingNow ? "pause" : "play";
        bool activePlay = isPlayingNow && Views.MainWindow.IsActive;
        _scrubber.IsPlaying = !isRadio && !isAmbientOnly && activePlay;
        SetBreathing(Visibility == Visibility.Visible && activePlay && Kit.Motion);

        bool showListenControls = hasMedia && !isRadio;
        _scrubberBlock.Visibility = showListenControls ? Visibility.Visible : Visibility.Collapsed;
        _ambientVolBlock.Visibility = isAmbientOnly ? Visibility.Visible : Visibility.Collapsed;
        if (isAmbientOnly)
        {
            _syncingAmbientVol = true;
            double pct = Math.Round(App.Media.AmbientVolume * 100);
            _ambientVolSlider.Value = pct;
            _ambientVolLabel.Text = loc.Digitize($"{(int)pct}%");
            _syncingAmbientVol = false;
        }

        _shuffleBtn.Visibility = showListenControls ? Visibility.Visible : Visibility.Collapsed;
        _prevBtn.Visibility = showListenControls ? Visibility.Visible : Visibility.Collapsed;
        _back10Btn.Visibility = showListenControls ? Visibility.Visible : Visibility.Collapsed;
        _fwd10Btn.Visibility = showListenControls ? Visibility.Visible : Visibility.Collapsed;
        _nextBtn.Visibility = showListenControls ? Visibility.Visible : Visibility.Collapsed;
        _repeatBtn.Visibility = showListenControls ? Visibility.Visible : Visibility.Collapsed;
        _speedBtn.Visibility = showListenControls ? Visibility.Visible : Visibility.Collapsed;

        _shuffleBtn.Background = Kit.B(App.Media.Shuffle ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush");
        _repeatBtn.Background = Kit.B(App.Media.Repeat != RepeatMode.Off ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush");
        _repeatIcon.IconKey = App.Media.Repeat == RepeatMode.One ? "repeat_one" : "repeat";

        bool ambActive = activeAmb != null;
        _ambientBtn.Background = Kit.B(ambActive ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush");
        _ambientBtn.BorderBrush = Kit.B(ambActive ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
        ToolTipService.SetToolTip(_ambientBtn, ambActive ? $"{loc["ambient_title"]}: {loc[activeAmb!.TitleKey]}" : loc["ambient_title"]);
        AutomationProperties.SetName(_ambientBtn, loc["ambient_title"]);

        _ambientPillBtn.Background = Kit.B(ambActive ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush");
        _ambientPillBtn.BorderBrush = Kit.B(ambActive ? "SirajPrimaryBrush" : "SirajGlassBorderBrush");
        _ambientPillIcon.IconKey = activeAmb?.IconKey ?? "ambient_fountain";
        _ambientPillIcon.Brush = Kit.B(ambActive ? "SirajPrimaryBrush" : "SirajOnSurfaceBrush");
        _ambientPillText.Foreground = Kit.B(ambActive ? "SirajPrimaryBrush" : "SirajOnSurfaceBrush");
        _ambientPillText.Text = activeAmb != null ? loc[activeAmb.TitleKey] : loc["ambient_title"];

        _speedBtn.Content = $"{App.Media.Speed:0.##}×";
        _sleepBtn.Content = loc["player_sleep_timer"];
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        if (!_isOpen || Visibility != Visibility.Visible || App.Media.Kind != MediaKind.Listen) return;
        var pos = App.Media.Position;
        var dur = App.Media.Duration;
        _scrubber.IsPlaying = App.Media.IsPlaying && Views.MainWindow.IsActive;
        _scrubber.Fraction = dur > TimeSpan.Zero ? pos.TotalMilliseconds / dur.TotalMilliseconds : 0;
        _elapsed.Text = Loc.Current.Digitize(FormatClock(pos));
        _remaining.Text = dur > TimeSpan.Zero ? "-" + Loc.Current.Digitize(FormatClock(dur > pos ? dur - pos : TimeSpan.Zero)) : "--:--";
    }

    private static string FormatClock(TimeSpan ts) =>
        ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes}:{ts.Seconds:D2}";

    private static Button CircleBtn(string iconKey, double size, Action click)
    {
        var b = new Button
        {
            Content = Kit.Icon(iconKey, 18, Kit.B("SirajOnSurfaceBrush")),
            Width = size, Height = size, Padding = new Thickness(0), CornerRadius = new CornerRadius(size / 2),
            Background = Kit.B("SirajGlassPillBrush"), BorderBrush = Kit.B("SirajGlassBorderBrush"), BorderThickness = new Thickness(1),
            UseSystemFocusVisuals = false,
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static Button PillAction(string text, Action click)
    {
        var b = new Button
        {
            Content = text, CornerRadius = new CornerRadius(16), Padding = new Thickness(13, 6, 13, 6),
            Background = Kit.B("SirajGlassPillBrush"), BorderBrush = Kit.B("SirajGlassBorderBrush"), BorderThickness = new Thickness(1),
            FontFamily = (FontFamily)Application.Current.Resources["SirajFont"], FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            UseSystemFocusVisuals = false,
        };
        b.Click += (_, _) => click();
        return b;
    }

    private static void ShowSpeedFlyout(FrameworkElement anchor)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
        foreach (double sp in new[] { 0.75, 1.0, 1.25, 1.5, 2.0 })
        {
            double speed = sp;
            var item = new RadioMenuFlyoutItem
            {
                Text = $"{speed:0.##}×",
                GroupName = "player_speed",
                IsChecked = Math.Abs(App.Media.Speed - speed) < 0.01,
            };
            item.Click += (_, _) => App.Media.SetSpeed(speed);
            menu.Items.Add(item);
        }
        menu.ShowAt(anchor);
    }

    private static void ShowSleepFlyout(FrameworkElement anchor)
    {
        var loc = Loc.Current;
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
        void Add(string label, int? mins, bool end = false)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += (_, _) => App.Media.SetSleepTimer(mins, end);
            menu.Items.Add(item);
        }
        Add(loc["player_sleep_off"], null);
        Add(loc.Format("player_sleep_minutes", loc.Number(15)), 15);
        Add(loc.Format("player_sleep_minutes", loc.Number(30)), 30);
        Add(loc.Format("player_sleep_minutes", loc.Number(45)), 45);
        Add(loc.Format("player_sleep_minutes", loc.Number(60)), 60);
        if (App.Media.HasMedia)
            Add(loc["player_sleep_end_of_track"], null, end: true);
        menu.ShowAt(anchor);
    }

    public static void ShowAmbientFlyout(FrameworkElement anchor, FlyoutPlacementMode placement = FlyoutPlacementMode.Bottom)
    {
        var flyout = BuildAmbientFlyout(placement);
        flyout.ShowAt(anchor);
    }

    public static Flyout BuildAmbientFlyout(FlyoutPlacementMode placement = FlyoutPlacementMode.Bottom)
    {
        var loc = Loc.Current;
        var stack = new StackPanel { Spacing = 12, Width = 316 };
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(Kit.Text(loc["ambient_title"], "SirajHeading", 15.5));
        header.Children.Add(Kit.Text(loc["ambient_subtitle"], "SirajCaption", 12));
        stack.Children.Add(header);

        var statusText = Kit.Text("", "SirajCaption", 12, brush: Kit.B("SirajPrimaryBrush"));
        statusText.Visibility = Visibility.Collapsed;
        stack.Children.Add(statusText);

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int c = 0; c < 3; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (ListeningLibrary.AmbientSounds.Count + 2) / 3;
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var buttons = new Dictionary<string, (Button Btn, SirajVectorIcon Icon, TextBlock Label)>();

        void SyncSelection()
        {
            foreach (var (id, item) in buttons)
            {
                bool active = App.Media.ActiveAmbientId == id;
                var bg = Kit.Clone(active ? "SirajPrimarySoftBrush" : "SirajSurfaceContainerHighBrush");
                var bd = Kit.Clone(active ? "SirajPrimaryBrush" : "SirajOutlineVariantBrush");
                item.Btn.Background = bg;
                item.Btn.BorderBrush = bd;
                item.Btn.Resources["ButtonBackground"] = Kit.Clone(bg);
                item.Btn.Resources["ButtonBackgroundPointerOver"] = Kit.Clone(active ? "SirajPrimarySoftBrush" : "SirajPrimarySoftBrush");
                item.Btn.Resources["ButtonBorderBrush"] = Kit.Clone(bd);
                item.Icon.Brush = Kit.B(active ? "SirajPrimaryBrush" : "SirajOnSurfaceVariantBrush");
                item.Label.Foreground = Kit.B(active ? "SirajPrimaryBrush" : "SirajOnSurfaceBrush");
                item.Label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
            if (App.Media.AmbientLoading)
            {
                statusText.Text = loc["win_ambient_loading"];
                statusText.Foreground = Kit.B("SirajPrimaryBrush");
                statusText.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrEmpty(App.Media.AmbientError))
            {
                statusText.Text = App.Media.AmbientError;
                statusText.Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 57, 53));
                statusText.Visibility = Visibility.Visible;
            }
            else
            {
                statusText.Visibility = Visibility.Collapsed;
            }
        }

        for (int i = 0; i < ListeningLibrary.AmbientSounds.Count; i++)
        {
            var sound = ListeningLibrary.AmbientSounds[i];
            var icon = SirajVectorIcon.Make(sound.IconKey, 19, Kit.B("SirajOnSurfaceVariantBrush"));
            var lbl = Kit.Text(loc[sound.TitleKey], "SirajCaption", 11.5);
            lbl.HorizontalAlignment = HorizontalAlignment.Center;
            lbl.TextAlignment = TextAlignment.Center;
            lbl.MaxLines = 1;
            lbl.TextTrimming = TextTrimming.CharacterEllipsis;
            var inner = new StackPanel { Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center };
            inner.Children.Add(icon);
            inner.Children.Add(lbl);
            var btn = new Button
            {
                Content = inner, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 9, 6, 9),
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
                UseSystemFocusVisuals = false,
            };
            btn.Click += (_, _) =>
            {
                App.Media.SetAmbient(sound.Id);
                SyncSelection();
            };
            buttons[sound.Id] = (btn, icon, lbl);
            Grid.SetColumn(btn, i % 3);
            Grid.SetRow(btn, i / 3);
            grid.Children.Add(btn);
        }
        SyncSelection();
        stack.Children.Add(grid);

        var volHeader = new Grid();
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        volHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        volHeader.Children.Add(Kit.Text(loc["ambient_volume"], "SirajCaption", 12));
        var volVal = Kit.Tabular(Kit.Text(loc.Digitize($"{(int)Math.Round(App.Media.AmbientVolume * 100)}%"), "SirajCaption", 12));
        Grid.SetColumn(volVal, 1);
        volHeader.Children.Add(volVal);

        var volRow = new StackPanel { Spacing = 2 };
        volRow.Children.Add(volHeader);
        var slider = new Slider { Minimum = 5, Maximum = 100, Value = Math.Round(App.Media.AmbientVolume * 100), StepFrequency = 5 };
        slider.ValueChanged += (_, e) =>
        {
            App.Media.SetAmbientVolume(e.NewValue / 100.0);
            volVal.Text = loc.Digitize($"{(int)Math.Round(e.NewValue)}%");
        };
        volRow.Children.Add(slider);
        stack.Children.Add(volRow);

        var off = Ui.Button(loc["ambient_off"], () =>
        {
            App.Media.SetAmbient(null);
            SyncSelection();
        });
        off.HorizontalAlignment = HorizontalAlignment.Stretch;
        stack.Children.Add(off);

        var flyout = new Flyout
        {
            Content = stack,
            Placement = placement,
            ShouldConstrainToRootBounds = false,
        };
        Action onMediaChanged = SyncSelection;
        flyout.Opened += (_, _) =>
        {
            App.Media.Changed += onMediaChanged;
            SyncSelection();
        };
        flyout.Closed += (_, _) => App.Media.Changed -= onMediaChanged;
        return flyout;
    }
}
