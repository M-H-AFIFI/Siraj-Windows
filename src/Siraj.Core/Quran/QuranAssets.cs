using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Siraj.Core.Quran;

public readonly record struct DownloadProgress(long Received, long Total, int Item, int Items)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Received / Total, 0, 1);
}

public sealed class QuranAssets(string root)
{
    public const string AssetVersion = "2";
    public const long V4FontsBytes = 68_636_287;

    private const string ReleaseBase = "https://github.com/M-H-AFIFI/Siraj-assets/releases/download/v1.0.0/";
    private const string V4ArchiveName = "quran-page-fonts-v4.zip";

    private sealed record Payload(string RemoteName, long Bytes, string? Sha256, bool Zip);

    private static readonly Payload[] Payloads =
    [
        new("quran_data.db.gz", 40_249_980, "0e3608ceeae6f520520082fe799ed4cd0f165f8aa3a765764bdf06382207a647", Zip: false),
        new("quran-page-fonts.zip", 54_554_047, "b289ba0ffa875f57cb89edf7c0a3871d603329dff8e89955b98c291ad3778d4a", Zip: true),
    ];

    private static readonly Payload V4Payload = new(V4ArchiveName, V4FontsBytes, Sha256: null, Zip: true);

    public static long TotalBytes => Payloads.Sum(p => p.Bytes);

    public string Root { get; } = root;
    public string DatabasePath => Path.Combine(Root, "quran_data.db");
    public string FontsDirectory => Path.Combine(Root, "quran-pages");
    public string V4FontsDirectory => Path.Combine(Root, "quran-pages-v4");
    public string PatchedFontsDirectory => Path.Combine(Root, "quran-pages-patched");
    private string Marker => Path.Combine(Root, ".installed");

    public bool IsInstalled =>
        File.Exists(Marker) && File.ReadAllText(Marker).Trim() == AssetVersion &&
        File.Exists(DatabasePath) && File.Exists(Path.Combine(FontsDirectory, "QCF_P604.ttf")) && File.Exists(Path.Combine(FontsDirectory, "QCF_BSML.ttf"));

    public bool IsV4Installed =>
        File.Exists(Path.Combine(V4FontsDirectory, "QCF4_P001.ttf")) &&
        File.Exists(Path.Combine(V4FontsDirectory, "QCF4_P604.ttf"));

    public string PageFont(int page) => Path.Combine(FontsDirectory, $"QCF_P{page:000}.ttf");
    public string V4PageFont(int page) => Path.Combine(V4FontsDirectory, $"QCF4_P{page:000}.ttf");
    public string BasmalahFont => Path.Combine(FontsDirectory, "QCF_BSML.ttf");

    public async Task InstallAsync(HttpClient http, IProgress<DownloadProgress>? progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(Root);
        long done = 0;
        for (int i = 0; i < Payloads.Length; i++)
        {
            var payload = Payloads[i];
            var archive = Path.Combine(Root, payload.RemoteName);
            long before = done;
            await DownloadAsync(http, payload, archive, received => progress?.Report(new DownloadProgress(before + received, TotalBytes, i + 1, Payloads.Length)), cancel);
            done += payload.Bytes;
            if (payload.Zip) UnzipToDirectory(archive, FontsDirectory, cancel);
            else Gunzip(archive, DatabasePath, cancel);
            File.Delete(archive);
        }
        File.WriteAllText(Marker, AssetVersion);
    }

    public async Task InstallV4FontsAsync(HttpClient http, IProgress<double>? progress, CancellationToken cancel)
    {
        if (IsV4Installed)
        {
            progress?.Report(1.0);
            return;
        }

        Directory.CreateDirectory(Root);
        var archive = Path.Combine(Root, V4Payload.RemoteName);
        await DownloadAsync(
            http,
            V4Payload,
            archive,
            received => progress?.Report(Math.Clamp((double)received / V4FontsBytes, 0, 0.96)),
            cancel);

        try
        {
            UnzipToDirectory(archive, V4FontsDirectory, cancel);
            if (!IsV4Installed)
                throw new InvalidDataException("Extracted v4 font archive is incomplete.");
        }
        catch
        {
            if (File.Exists(archive)) File.Delete(archive);
            throw;
        }

        File.Delete(archive);
        progress?.Report(1.0);
    }

    private static async Task DownloadAsync(HttpClient http, Payload payload, string target, Action<long> onBytes, CancellationToken cancel)
    {
        var part = target + ".part";
        if (File.Exists(target) && (payload.Sha256 == null ? new FileInfo(target).Length >= payload.Bytes : await HashMatches(target, payload.Sha256, cancel)))
        {
            onBytes(payload.Bytes);
            return;
        }

        for (int attempt = 1; ; attempt++)
        {
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have > payload.Bytes && payload.Sha256 != null)
            {
                File.Delete(part);
                have = 0;
            }
            try
            {
                long expectedTotal = payload.Bytes;
                if (have < payload.Bytes)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseBase + payload.RemoteName);
                    if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
                    if (have > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                    {
                        long? serverTotal = response.Content.Headers.ContentRange?.Length;
                        if (serverTotal.HasValue && serverTotal.Value == have)
                        {
                            expectedTotal = have;
                        }
                        else
                        {
                            File.Delete(part);
                            continue;
                        }
                    }
                    else
                    {
                        // Server ignored Range header; restart from byte 0.
                        if (have > 0 && response.StatusCode != HttpStatusCode.PartialContent) have = 0;
                        response.EnsureSuccessStatusCode();
                        expectedTotal = have > 0
                            ? (response.Content.Headers.ContentRange?.Length ?? payload.Bytes)
                            : (response.Content.Headers.ContentLength ?? payload.Bytes);
                        await using var source = await response.Content.ReadAsStreamAsync(cancel);
                        await using var file = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                        var buffer = new byte[1 << 16];
                        long received = have;
                        int read;
                        while ((read = await source.ReadAsync(buffer, cancel)) > 0)
                        {
                            await file.WriteAsync(buffer.AsMemory(0, read), cancel);
                            received += read;
                            onBytes(received);
                        }
                        if (expectedTotal > 0 && received < expectedTotal)
                            throw new IOException($"Incomplete transfer for {payload.RemoteName} ({received}/{expectedTotal}).");
                    }
                }
                if (payload.Sha256 != null && !await HashMatches(part, payload.Sha256, cancel))
                {
                    File.Delete(part);
                    throw new InvalidDataException($"SHA-256 mismatch for {payload.RemoteName}.");
                }
                File.Move(part, target, overwrite: true);
                return;
            }
            catch (Exception e) when (e is HttpRequestException or IOException && attempt < 4 && !cancel.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1.5 * attempt), cancel);
            }
        }
    }

    private static async Task<bool> HashMatches(string path, string expected, CancellationToken cancel)
    {
        await using var file = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(file, cancel);
        return Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static void Gunzip(string archive, string target, CancellationToken cancel)
    {
        var temp = target + ".tmp";
        using (var source = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress))
        using (var file = File.Create(temp))
        {
            source.CopyTo(file);
        }
        cancel.ThrowIfCancellationRequested();
        File.Move(temp, target, overwrite: true);
    }

    private static void UnzipToDirectory(string archive, string destinationDirectory, CancellationToken cancel)
    {
        var staging = destinationDirectory + ".tmp";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        var stagingFull = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
        using (var zip = ZipFile.OpenRead(archive))
        {
            foreach (var entry in zip.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var destination = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                if (!destination.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Invalid archive entry path: {entry.FullName}");
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
            }
        }
        if (Directory.Exists(destinationDirectory)) Directory.Delete(destinationDirectory, recursive: true);
        Directory.Move(staging, destinationDirectory);
    }
}
