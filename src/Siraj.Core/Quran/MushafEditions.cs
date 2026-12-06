namespace Siraj.Core.Quran;

public static class MushafEditions
{
    public const string Madinah = "kfgqpc_v1";
    public const string Madinah1441 = "madinah_1441";
    public const string Tajweed = "tajweed_v4";
    public const string Indopak = "indopak";
    public const string Shamarly = "shamarly";
    public const string DefaultId = Madinah;

    public static readonly IReadOnlyList<string> All = [Madinah, Madinah1441, Tajweed, Indopak, Shamarly];

    public static string Resolve(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return Madinah;
        var value = stored.Trim();
        if (value.Contains("indo", StringComparison.OrdinalIgnoreCase) || value.Contains("nastaleeq", StringComparison.OrdinalIgnoreCase))
            return Indopak;
        if (value.Contains("shamarly", StringComparison.OrdinalIgnoreCase))
            return Shamarly;
        if (value.Contains("tajweed", StringComparison.OrdinalIgnoreCase))
            return Tajweed;
        if (value.Contains("1441", StringComparison.Ordinal))
            return Madinah1441;
        return Madinah;
    }

    public static bool UsesV4Fonts(string id) => id is "madinah_1441" or "tajweed_v4";

    public static bool IsTajweed(string id) => id == "tajweed_v4";

    public static bool IsMadinah1441(string? id) => id != null && id.Contains("1441", StringComparison.Ordinal);

    public static bool IsIndopak(string? id) => id != null && id.Contains("indo", StringComparison.OrdinalIgnoreCase);

    public static bool IsShamarly(string? id) => id != null && id.Contains("shamarly", StringComparison.OrdinalIgnoreCase);

    public static bool HasOwnPagination(string? id) => IsIndopak(id) || IsShamarly(id);

    public static bool IsPageFontEdition(string? id) => Resolve(id) is Madinah or Madinah1441 or Tajweed;

    public static int PageCount(string? id) => Resolve(id) switch
    {
        Indopak => 610,
        Shamarly => 521,
        _ => 604,
    };

    public static string DbScriptType(string? id) => Resolve(id) switch
    {
        Madinah1441 or Tajweed => Tajweed,
        Indopak => Indopak,
        Shamarly => Shamarly,
        _ => Madinah,
    };

    public static string NameKey(string? id) => Resolve(id) switch
    {
        Madinah1441 => "mushaf_madinah_1441",
        Tajweed => "mushaf_tajweed_1441",
        Indopak => "mushaf_indopak",
        Shamarly => "mushaf_shamarly",
        _ => "mushaf_madinah_1405",
    };
}
