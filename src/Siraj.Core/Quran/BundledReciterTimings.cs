using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Siraj.Core.Quran;

public static partial class BundledReciterTimings
{
    private static readonly HashSet<string> Muqattaat =
    [
        "الم", "المر", "الر", "طسم", "طس", "كهيعص", "طه", "يس", "ص", "حم", "عسق", "ق", "ن",
    ];

    private static readonly Lazy<IReadOnlyDictionary<int, IReadOnlyList<(int Ayah, long From, long To)>>> HusaryKids =
        new(LoadHusaryKids);

    public static IReadOnlyList<(int Ayah, long From, long To)>? Segments(string reciterId, int surah)
    {
        if (!string.Equals(reciterId, "ar.husarykids", StringComparison.Ordinal))
            return null;
        return HusaryKids.Value.TryGetValue(surah, out var list) && list.Count > 0 ? list : null;
    }

    public static int MappedSurahCount => HusaryKids.Value.Count;

    public static IReadOnlyList<(int Ayah, long From, long To)> EstimateSegments(
        IReadOnlyList<Ayah> surahAyahs,
        int surahNumber,
        string reciterId)
    {
        if (surahAyahs.Count == 0) return [];
        bool slow = reciterId.Contains("luhaidan", StringComparison.OrdinalIgnoreCase)
            || reciterId.Contains("kamel", StringComparison.OrdinalIgnoreCase)
            || reciterId.Contains("mujawwad", StringComparison.OrdinalIgnoreCase)
            || reciterId.Contains("kids", StringComparison.OrdinalIgnoreCase);

        var weights = new long[surahAyahs.Count];
        for (int i = 0; i < surahAyahs.Count; i++)
        {
            var text = surahAyahs[i].TextUthmani.Trim();
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            int wordCount = words.Length;
            int charCount = text.Length;

            var clean = TashkeelRegex().Replace(text, "").Replace(" ", "");
            bool isMuqattaat = Muqattaat.Contains(clean) || (wordCount == 1 && clean.Length <= 5 && !clean.Contains("الله", StringComparison.Ordinal));
            long baseWeight;
            if (isMuqattaat)
            {
                baseWeight = Math.Max(1, clean.Length) * (slow ? 3200L : 2600L);
            }
            else
            {
                int madds = text.Count(c => c is '\u0653' or '\u0670' or 'آ');
                int shaddahs = text.Count(c => c == '\u0651');
                baseWeight = wordCount * (slow ? 650L : 500L)
                    + charCount * (slow ? 150L : 130L)
                    + madds * 350L
                    + shaddahs * 150L;
            }
            long pause = slow ? 1800L : 1400L;
            long intro = i == 0 && surahNumber > 1 && surahNumber != 9 ? (slow ? 5200L : 4500L) : 0L;
            weights[i] = Math.Max(2000L, baseWeight + pause + intro);
        }

        long cursor = 0;
        var result = new List<(int Ayah, long From, long To)>(surahAyahs.Count);
        for (int i = 0; i < surahAyahs.Count; i++)
        {
            long from = cursor;
            long to = cursor + weights[i];
            cursor = to;
            result.Add((surahAyahs[i].NumberInSurah, from, to));
        }
        return result;
    }

    private static IReadOnlyDictionary<int, IReadOnlyList<(int Ayah, long From, long To)>> LoadHusaryKids()
    {
        var map = new Dictionary<int, List<(int Ayah, long From, long To)>>();
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Siraj.Core.Data.ar.husarykids.tsv");
        if (stream == null) return new Dictionary<int, IReadOnlyList<(int, long, long)>>();
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var parts = line.Split('\t');
            if (parts.Length < 4) continue;
            if (!int.TryParse(parts[0], CultureInfo.InvariantCulture, out int surah) ||
                !int.TryParse(parts[1], CultureInfo.InvariantCulture, out int ayah) ||
                !long.TryParse(parts[2], CultureInfo.InvariantCulture, out long from) ||
                !long.TryParse(parts[3], CultureInfo.InvariantCulture, out long to))
            {
                continue;
            }
            if (!map.TryGetValue(surah, out var list)) map[surah] = list = [];
            list.Add((ayah, from, to));
        }
        return map.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<(int Ayah, long From, long To)>)kv.Value.OrderBy(x => x.Ayah).ToList());
    }

    [GeneratedRegex(@"[\u064B-\u065F\u0670\u0671\u06D6-\u06ED]")]
    private static partial Regex TashkeelRegex();
}
