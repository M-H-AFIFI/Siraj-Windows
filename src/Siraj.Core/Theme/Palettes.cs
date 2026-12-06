using Siraj.Core.Sky;

namespace Siraj.Core.Theme;

public readonly record struct PaletteRoles(
    uint Primary, uint OnPrimary, uint PrimaryContainer, uint OnPrimaryContainer,
    uint Background, uint Surface, uint SurfaceVariant, uint OnBackground, uint OnSurface);

public sealed record PaletteInfo(string Id, string NameKey, Argb LightSwatch, Argb DarkSwatch);

public sealed record ColorScheme(
    Argb Primary, Argb OnPrimary, Argb PrimaryContainer, Argb OnPrimaryContainer,
    Argb Secondary, Argb SecondaryContainer, Argb OnSecondaryContainer,
    Argb Background, Argb Surface, Argb SurfaceVariant, Argb OnBackground, Argb OnSurface, Argb OnSurfaceVariant,
    Argb Outline, Argb OutlineVariant,
    Argb SurfaceContainerLow, Argb SurfaceContainer, Argb SurfaceContainerHigh,
    Argb Gold, bool IsDark, Argb? TertiaryOverride = null)
{
    public Argb Tertiary => TertiaryOverride ?? Argb.Lerp(Primary, IsDark ? SurfaceVariant : OnSurface, 0.46f);
}

public static partial class Palettes
{
    public static readonly Argb SirajGold = Argb.Hex(0xFFD4AF37);
    public static readonly Argb SirajGoldDeep = Argb.Hex(0xFF8A6A16);

    public static IReadOnlyList<PaletteInfo> All { get; } = Names
        .Select(id => new PaletteInfo(id, NameKey(id), Swatch(id), Argb.Hex(Base[id].Dark.Primary)))
        .ToList();

    public static string NameKey(string name) => Resolve(name) switch
    {
        "Emerald" => "palette_emerald",
        "Lime" => "palette_lime",
        "Olive" => "palette_olive",
        "TealCaspian" => "palette_teal_caspian",
        "OceanBlue" => "palette_ocean_blue",
        "RoyalIndigo" => "palette_royal_indigo",
        "Slate" => "palette_slate",
        "Silver" => "palette_silver",
        "White" => "palette_white",
        "Rose" => "palette_rose",
        "Red" => "palette_red",
        "Burgundy" => "palette_burgundy",
        "Coffee" => "palette_coffee",
        "Sand" => "palette_sand",
        "Gold" => "palette_gold",
        "Colorful" => "palette_colorful",
        _ => "palette_emerald",
    };

    public static string Resolve(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Emerald";
        var trimmed = name.Trim();
        foreach (var id in Names)
        {
            if (string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase))
                return id;
        }
        return "Emerald";
    }

    public static Argb Swatch(string name)
    {
        var id = Resolve(name);
        return Argb.Hex(LightSwatches.TryGetValue(id, out var hex) ? hex : Base[id].Light.Primary);
    }

    public static ColorScheme Scheme(string palette, bool dark, bool black)
    {
        var id = Resolve(palette);
        bool isDark = dark || black;
        var roles = isDark ? Base[id].Dark : Base[id].Light;
        var primary = Argb.Hex(roles.Primary);
        var background = Argb.Hex(roles.Background);
        var surface = Argb.Hex(roles.Surface);
        var surfaceVariant = Argb.Hex(roles.SurfaceVariant);
        var onSurface = Argb.Hex(roles.OnSurface);
        if (black)
        {
            background = Argb.Hex(0xFF000000);
            surface = Argb.Hex(0xFF000000);
            surfaceVariant = Argb.Hex(0xFF121212);
        }

        Argb secondary;
        Argb secondaryContainer;
        Argb? tertiaryOverride = null;
        if (id == "Colorful")
        {
            secondary = Argb.Hex(isDark ? 0xFFF694B4u : 0xFFD94E78u);
            secondaryContainer = Argb.Hex(isDark ? 0xFF4A182Bu : 0xFFFCE7F0u);
            tertiaryOverride = Argb.Hex(isDark ? 0xFF5EEAD4u : 0xFF0D9488u);
        }
        else
        {
            secondary = Argb.Lerp(primary, isDark ? surfaceVariant : onSurface, 0.30f);
            secondaryContainer = Argb.Lerp(surface, primary, isDark ? 0.30f : 0.15f);
        }

        return new ColorScheme(
            Primary: primary,
            OnPrimary: Argb.Hex(roles.OnPrimary),
            PrimaryContainer: Argb.Hex(roles.PrimaryContainer),
            OnPrimaryContainer: Argb.Hex(roles.OnPrimaryContainer),
            Secondary: secondary,
            SecondaryContainer: secondaryContainer,
            OnSecondaryContainer: OnColorFor(secondaryContainer),
            Background: background,
            Surface: surface,
            SurfaceVariant: surfaceVariant,
            OnBackground: Argb.Hex(roles.OnBackground),
            OnSurface: onSurface,
            OnSurfaceVariant: Argb.Lerp(surface, onSurface, 0.70f),
            Outline: Argb.Lerp(surface, onSurface, 0.50f),
            OutlineVariant: Argb.Lerp(surface, onSurface, 0.20f),
            SurfaceContainerLow: isDark ? Argb.Lerp(background, surface, 0.5f) : Argb.Lerp(surface, background, 0.55f),
            SurfaceContainer: isDark ? surface : background,
            SurfaceContainerHigh: isDark ? Argb.Lerp(surface, surfaceVariant, 0.6f) : Argb.Lerp(background, surfaceVariant, 0.7f),
            Gold: isDark ? SirajGold : SirajGoldDeep,
            IsDark: isDark,
            TertiaryOverride: tertiaryOverride);
    }

    public static Argb OnColorFor(Argb background) =>
        background.Luminance > 0.45 ? Argb.Hex(0xFF1A1A1A) : Argb.Hex(0xFFFFFFFF);
}
