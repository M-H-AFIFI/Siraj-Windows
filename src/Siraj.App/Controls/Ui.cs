using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Siraj.App.Services;
using Siraj.Core.Theme;

namespace Siraj.App.Controls;

internal static class Ui
{
    private static ResourceDictionary R => Application.Current.Resources;

    public static Brush Brush(string key) => (Brush)R[key];

    public static TextBlock Text(string text, string style = "SirajBody") =>
        new() { Text = text, Style = (Style)R[style] };

    public static TextBlock Section(string title) => Text(title, "SirajSectionHeader");

    public static StackPanel SectionWithIcon(string title, string? iconKey = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6, 18, 6, 8), VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(iconKey))
        {
            var ic = SirajVectorIcon.Make(iconKey, 15, Brush("SirajOnSurfaceVariantBrush"));
            ic.Opacity = 0.85;
            ic.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(ic);
        }
        var label = Text(title, "SirajSectionHeader");
        label.Margin = new Thickness(0);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        return row;
    }

    public static Border Card(params UIElement[] children)
    {
        var stack = new StackPanel();
        for (int i = 0; i < children.Length; i++)
        {
            if (i > 0) stack.Children.Add(Hairline());
            stack.Children.Add(children[i]);
        }
        return new Border { Style = (Style)R["SirajCard"], Padding = new Thickness(0), Child = stack };
    }

    public static Border Hairline() => new()
    {
        Height = 1,
        Margin = new Thickness(20, 0, 20, 0),
        Background = Brush("SirajDividerBrush"),
    };

    public static Grid Row(string title, string? description, FrameworkElement? control, bool stack = false)
    {
        var grid = new Grid { Padding = new Thickness(20, 14, 20, 14), ColumnSpacing = 16, RowSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var titleTb = Text(title);
        titleTb.FontWeight = FontWeights.Medium;
        texts.Children.Add(titleTb);
        if (!string.IsNullOrEmpty(description)) texts.Children.Add(Text(description, "SirajCaption"));
        grid.Children.Add(texts);
        if (control != null)
        {
            if (stack)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(control, 1);
                Grid.SetColumnSpan(control, 2);
            }
            else
            {
                Grid.SetColumn(control, 1);
                control.VerticalAlignment = VerticalAlignment.Center;
            }
            AutomationProperties.SetName(control, title);
            grid.Children.Add(control);
        }
        return grid;
    }

    public static ToggleSwitch Toggle(bool on, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += (_, _) => changed(toggle.IsOn);
        return toggle;
    }

    public static ComboBox Choice<T>(IList<(T Value, string Label)> options, T selected, Action<T> changed, double width = 240)
    {
        var box = new ComboBox { MinWidth = width, MaxWidth = 360, CornerRadius = new CornerRadius(10) };
        foreach (var (_, label) in options) box.Items.Add(label);
        box.SelectedIndex = Math.Max(0, options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, selected)));
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) changed(options[box.SelectedIndex].Value);
        };
        return box;
    }

    public static FrameworkElement Segments<T>(IList<(T Value, string Label)> options, T selected, Action<T> changed) =>
        new SlidingPills<T>(options, selected, changed);

    public static Grid Swatches(string selected, Action<string> changed)
    {
        var loc = Loc.Current;
        var items = new List<UIElement>(Palettes.All.Count);
        foreach (var info in Palettes.All)
        {
            string name = info.Id;
            bool chosen = Palettes.Resolve(selected) == name;
            var swatchFill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = ThemeService.ToColor(info.LightSwatch), Offset = 0 },
                    new GradientStop { Color = ThemeService.ToColor(info.DarkSwatch), Offset = 1 },
                },
            };
            var dotInner = new Grid();
            if (chosen)
            {
                var checkColor = info.LightSwatch.Luminance > 0.65 && info.DarkSwatch.Luminance > 0.65
                    ? Microsoft.UI.Colors.Black
                    : Microsoft.UI.Colors.White;
                var check = SirajVectorIcon.Make("check", 13, new SolidColorBrush(checkColor));
                check.HorizontalAlignment = HorizontalAlignment.Center;
                check.VerticalAlignment = VerticalAlignment.Center;
                dotInner.Children.Add(check);
            }
            var dot = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13),
                Background = swatchFill,
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(chosen ? (byte)190 : (byte)50, 128, 128, 128)),
                BorderThickness = new Thickness(1),
                Child = dotInner,
            };
            string displayName = loc[info.NameKey];
            var label = Text(displayName, "SirajBody");
            label.FontSize = 13;
            label.FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal;
            label.Foreground = Brush(chosen ? "SirajOnSurfaceBrush" : "SirajOnSurfaceVariantBrush");
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.TextWrapping = TextWrapping.NoWrap;
            label.VerticalAlignment = VerticalAlignment.Center;

            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(dot);
            Grid.SetColumn(label, 1);
            row.Children.Add(label);

            var button = Kit.CardButton(row, () => changed(name), displayName,
                background: chosen ? "SirajPrimarySoftBrush" : "SirajGlassPillBrush",
                padding: new Thickness(12, 9, 12, 9), subtle: !chosen);
            button.CornerRadius = new CornerRadius(13);
            button.Height = 46;
            if (chosen)
            {
                var p = Kit.Clone("SirajPrimaryBrush");
                button.BorderBrush = p;
                button.BorderThickness = new Thickness(1.5);
                button.Resources["ButtonBorderBrush"] = Kit.Clone(p);
                button.Resources["ButtonBorderBrushPointerOver"] = Kit.Clone(p);
            }
            items.Add(button);
        }
        return Kit.Columns(170, 8, items);
    }

    public static string PaletteKey(string name) => Palettes.NameKey(name);

    public static Button Button(string text, Action click, bool primary = false)
    {
        var button = new Button { Content = text, Style = (Style)R[primary ? "SirajPrimaryButton" : "SirajButton"] };
        button.Click += (_, _) => click();
        return button;
    }
}
