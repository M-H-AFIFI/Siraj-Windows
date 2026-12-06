using System.Buffers.Binary;

namespace Siraj.Core.Quran;

public sealed record TajweedRuleInfo(
    string Id,
    string TitleKey,
    string DescKey,
    string ArabicSample,
    uint LightRgb,
    uint DarkRgb)
{
    public uint Argb(bool isDark) => 0xFF000000u | (isDark ? DarkRgb : LightRgb);
}

public static class TajweedRules
{
    internal static readonly int[] TextEntries = [0, 13, 14];

    private static readonly (TajweedRuleInfo Rule, int[] Entries)[] RuleEntries =
    [
        (new("madd_lazim", "tajweed_rule_madd_lazim", "tajweed_desc_madd_lazim", "آ", 0xB50000u, 0xFF4A4Au), [3]),
        (new("madd_hamza", "tajweed_rule_madd_hamza", "tajweed_desc_madd_hamza", "آ", 0xF40000u, 0xFF7FA6u), [9]),
        (new("madd_stop", "tajweed_rule_madd_stop", "tajweed_desc_madd_stop", "آ", 0xFF7B00u, 0xFF9A45u), [4]),
        (new("madd_natural", "tajweed_rule_madd_natural", "tajweed_desc_madd_natural", "ـٰ", 0xCE9E00u, 0xE6C040u), [5]),
        (new("ghunnah", "tajweed_rule_ghunnah", "tajweed_desc_ghunnah", "نّ", 0x09B000u, 0x4CCF78u), [6]),
        (new("tafkheem", "tajweed_rule_tafkheem", "tajweed_desc_tafkheem", "ر", 0x3F48E6u, 0x8F9BFFu), [7]),
        (new("qalqalah", "tajweed_rule_qalqalah", "tajweed_desc_qalqalah", "قْ", 0x2FADFFu, 0x4FD2FFu), [8]),
        (new("silent", "tajweed_rule_silent", "tajweed_desc_silent", "ٱ", 0xA5A5A5u, 0x8E9494u), [1, 2, 15]),
    ];

    private static readonly (int Entry, uint Rgb)[] MedallionLight =
    [
        (10, 0x2CA4ABu),
        (11, 0xFF0080u),
        (12, 0xD8E9D8u),
    ];

    private static readonly (int Entry, uint Rgb)[] MedallionDark =
    [
        (10, 0x009B68u),
        (11, 0xAA8A1Cu),
        (12, 0x2E544Fu),
    ];

    public static IReadOnlyList<TajweedRuleInfo> All { get; } = RuleEntries.Select(r => r.Rule).ToList();

    public static IReadOnlyDictionary<int, uint> BuildPalette(bool isDark, uint inkArgb, bool inColor = true)
    {
        var map = new Dictionary<int, uint>(16);
        foreach (int entry in TextEntries) map[entry] = inkArgb;
        foreach (var (rule, entries) in RuleEntries)
        {
            uint value = inColor ? rule.Argb(isDark) : inkArgb;
            foreach (int entry in entries) map[entry] = value;
        }
        foreach (var (entry, rgb) in isDark ? MedallionDark : MedallionLight)
            map[entry] = 0xFF000000u | rgb;
        return map;
    }
}

public static class TajweedFontPatch
{
    public static byte[]? PatchForEdition(ReadOnlySpan<byte> font, string editionId, bool isDark, uint inkArgb)
    {
        var palette = TajweedRules.BuildPalette(isDark, inkArgb, inColor: MushafEditions.IsTajweed(editionId));
        return Patch(font, palette);
    }

    public static byte[]? Patch(ReadOnlySpan<byte> font, IReadOnlyDictionary<int, uint> colors)
    {
        if (font.Length < 12) return null;
        var output = font.ToArray();
        if (!TryFindTable(output, "CPAL"u8, out int recordPos, out int offset, out int length))
            return null;
        if (length < 12) return null;

        int entries = BinaryPrimitives.ReadUInt16BigEndian(output.AsSpan(offset + 2, 2));
        int palettes = BinaryPrimitives.ReadUInt16BigEndian(output.AsSpan(offset + 4, 2));
        int records = BinaryPrimitives.ReadUInt16BigEndian(output.AsSpan(offset + 6, 2));
        uint recordsRel = BinaryPrimitives.ReadUInt32BigEndian(output.AsSpan(offset + 8, 4));
        if (12L + palettes * 2L > length) return null;
        long recordsAtLong = offset + (long)recordsRel;
        if (recordsAtLong < offset || recordsAtLong + records * 4L > offset + (long)length)
            return null;

        int recordsAt = (int)recordsAtLong;
        for (int p = 0; p < palettes; p++)
        {
            int first = BinaryPrimitives.ReadUInt16BigEndian(output.AsSpan(offset + 12 + p * 2, 2));
            foreach (var (entry, argb) in colors)
            {
                if (entry < 0 || entry >= entries || first + entry >= records) continue;
                int at = recordsAt + (first + entry) * 4;
                // OpenType CPAL ColorRecord layout is BGRA.
                output[at] = (byte)(argb & 0xFF);
                output[at + 1] = (byte)((argb >> 8) & 0xFF);
                output[at + 2] = (byte)((argb >> 16) & 0xFF);
                output[at + 3] = (byte)((argb >> 24) & 0xFF);
            }
        }

        // Recompute CPAL table checksum and head.checkSumAdjustment so DirectWrite validates the font.
        uint newCpalChecksum = ComputeTableChecksum(output.AsSpan(offset, length));
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(recordPos + 4, 4), newCpalChecksum);

        if (TryFindTable(output, "head"u8, out _, out int headOffset, out int headLength) && headLength >= 12)
        {
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(headOffset + 8, 4), 0u);
            uint wholeSum = ComputeTableChecksum(output);
            BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(headOffset + 8, 4), unchecked(0xB1B0AFBAu - wholeSum));
        }

        return output;
    }

    public static uint ComputeTableChecksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        int i = 0;
        int aligned = data.Length & ~3;
        for (; i < aligned; i += 4)
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data.Slice(i, 4)));
        if (i < data.Length)
        {
            Span<byte> tail = stackalloc byte[4];
            data[i..].CopyTo(tail);
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(tail));
        }
        return sum;
    }

    public static bool TryFindTable(ReadOnlySpan<byte> font, ReadOnlySpan<byte> tag, out int recordOffset, out int tableOffset, out int tableLength)
    {
        recordOffset = 0;
        tableOffset = 0;
        tableLength = 0;
        if (font.Length < 12 || tag.Length != 4) return false;
        int numTables = BinaryPrimitives.ReadUInt16BigEndian(font.Slice(4, 2));
        if (12L + numTables * 16L > font.Length) return false;

        for (int i = 0; i < numTables; i++)
        {
            int rec = 12 + i * 16;
            if (!font.Slice(rec, 4).SequenceEqual(tag)) continue;
            uint off = BinaryPrimitives.ReadUInt32BigEndian(font.Slice(rec + 8, 4));
            uint len = BinaryPrimitives.ReadUInt32BigEndian(font.Slice(rec + 12, 4));
            if (off > int.MaxValue || len > int.MaxValue || (long)off + len > font.Length) return false;
            recordOffset = rec;
            tableOffset = (int)off;
            tableLength = (int)len;
            return true;
        }
        return false;
    }
}
