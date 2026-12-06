using System.Net.Http;
using Siraj.App.Quran;
using Siraj.Core.Quran;

namespace Siraj.App.Services;

internal sealed class QuranService
{
    public enum State { Missing, Downloading, Ready, Failed }

    private readonly QuranAssets _assets = new(Path.Combine(AppPaths.Data, "quran"));
    private readonly object _gate = new();
    private readonly SemaphoreSlim _v4Gate = new(1, 1);
    private QuranDatabase? _db;
    private QcfGlyphs? _glyphs;
    private QcfGlyphs? _v4Glyphs;
    private CancellationTokenSource? _download;
    private Task<bool>? _v4DownloadTask;
    private volatile bool _downloadingV4;
    private int _fontsGeneration;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    public State Status { get; private set; }
    public DownloadProgress Progress { get; private set; }
    public string? Error { get; private set; }
    public int FontsGeneration => Volatile.Read(ref _fontsGeneration);

    public event Action? Changed;

    public QuranService()
    {
        Status = _assets.IsInstalled ? State.Ready : State.Missing;
    }

    public QuranDatabase? LoadedDatabase
    {
        get { lock (_gate) return _db; }
    }

    public QuranAssets Assets => _assets;

    public static long DownloadBytes => QuranAssets.TotalBytes;

    public QuranDatabase Database
    {
        get
        {
            lock (_gate)
            {
                if (Status != State.Ready) throw new InvalidOperationException("The Quran is not installed yet.");
                return _db ??= new QuranDatabase(_assets.DatabasePath);
            }
        }
    }

    public QcfGlyphs Glyphs
    {
        get
        {
            lock (_gate)
            {
                if (_glyphs != null) return _glyphs;
                using var reader = new StreamReader(AppPaths.Asset("Quran", "qcf_v1_glyphs.txt"));
                return _glyphs = QcfGlyphs.Load(reader);
            }
        }
    }

    public QcfGlyphs V4Glyphs
    {
        get
        {
            lock (_gate)
            {
                if (_v4Glyphs != null) return _v4Glyphs;
                using var reader = new StreamReader(AppPaths.Asset("Quran", "qcf_v4_glyphs.txt"));
                return _v4Glyphs = QcfGlyphs.LoadV4(reader);
            }
        }
    }

    public bool IsEditionReady(string editionId)
    {
        if (Status != State.Ready && !_assets.IsInstalled) return false;
        var resolved = MushafEditions.Resolve(editionId);
        return !MushafEditions.UsesV4Fonts(resolved) || _assets.IsV4Installed;
    }

    public bool IsDownloadingEdition(string editionId)
    {
        var resolved = MushafEditions.Resolve(editionId);
        return MushafEditions.UsesV4Fonts(resolved) && _downloadingV4;
    }

    public async Task<bool> DownloadEditionFontsAsync(string editionId, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var resolved = MushafEditions.Resolve(editionId);
        if (!MushafEditions.UsesV4Fonts(resolved) || _assets.IsV4Installed)
        {
            progress?.Report(1.0);
            return true;
        }

        Task<bool> activeTask;
        lock (_gate)
        {
            if (_v4DownloadTask != null && !_v4DownloadTask.IsCompleted)
            {
                activeTask = _v4DownloadTask;
            }
            else
            {
                activeTask = RunV4DownloadAsync(progress, ct);
                _v4DownloadTask = activeTask;
            }
        }
        return await activeTask;
    }

    private async Task<bool> RunV4DownloadAsync(IProgress<double>? progress, CancellationToken ct)
    {
        await _v4Gate.WaitAsync(ct);
        try
        {
            if (_assets.IsV4Installed)
            {
                progress?.Report(1.0);
                return true;
            }

            _downloadingV4 = true;
            NotifyChanged();

            await _assets.InstallV4FontsAsync(Http, progress, ct);
            Interlocked.Increment(ref _fontsGeneration);
            MushafPageView.ClearCache();
            MushafRenderer.TrimCache();
            Log.Info("Quran v4 page fonts installed");
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception e)
        {
            Log.Error("Quran v4 font download", e);
            return false;
        }
        finally
        {
            _downloadingV4 = false;
            _v4Gate.Release();
            NotifyChanged();
        }
    }

    public string ResolvePageFontPath(string editionId, int page, bool isDark) =>
        ResolvePageFontPath(editionId, page, isDark, isDark ? 0xFFE2E2E6u : 0xFF1E1B18u);

    public string ResolvePageFontPath(string editionId, int page, bool isDark, uint inkArgb)
    {
        var resolved = MushafEditions.Resolve(editionId);
        if (!MushafEditions.UsesV4Fonts(resolved))
            return _assets.PageFont(page);

        string rawPath = _assets.V4PageFont(page);
        if (!File.Exists(rawPath) && page is 1 or 2)
        {
            string sample = AppPaths.Asset("Quran", $"QCF4_P{page:000}.ttf");
            if (File.Exists(sample)) rawPath = sample;
        }
        if (!File.Exists(rawPath))
            return rawPath;

        uint opaqueInk = 0xFF000000u | (inkArgb & 0x00FFFFFFu);
        string bucket = Path.Combine(
            _assets.PatchedFontsDirectory,
            $"{resolved}_{(isDark ? "dark" : "light")}_{opaqueInk:X8}");
        string cachedPath = Path.Combine(bucket, $"QCF4_P{page:000}.ttf");
        if (File.Exists(cachedPath))
            return cachedPath;

        lock (_gate)
        {
            if (File.Exists(cachedPath))
                return cachedPath;
            Directory.CreateDirectory(bucket);
            var sourceBytes = File.ReadAllBytes(rawPath);
            var patched = TajweedFontPatch.PatchForEdition(sourceBytes, resolved, isDark, opaqueInk);
            if (patched == null)
                return rawPath;
            string temp = $"{cachedPath}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temp, patched);
            File.Move(temp, cachedPath, overwrite: true);
            return cachedPath;
        }
    }

    private void NotifyChanged()
    {
        if (App.Dispatcher != null)
            App.Dispatcher.TryEnqueue(() => Changed?.Invoke());
        else
            Changed?.Invoke();
    }

    public void TrimMemory()
    {
        QuranDatabase? db;
        lock (_gate)
        {
            db = _db;
            _db = null;
            _glyphs = null;
            _v4Glyphs = null;
        }
        if (db != null)
        {
            db.TrimMemory();
            db.Dispose();
        }
    }

    public void StartDownload()
    {
        CancellationToken token;
        lock (_gate)
        {
            if (Status is State.Downloading or State.Ready) return;
            _download?.Cancel();
            _download?.Dispose();
            _download = new CancellationTokenSource();
            token = _download.Token;
            Status = State.Downloading;
            Error = null;
        }
        Changed?.Invoke();
        var progress = new Progress<DownloadProgress>(p =>
        {
            Progress = p;
            Changed?.Invoke();
        });
        _ = Task.Run(async () =>
        {
            try
            {
                await _assets.InstallAsync(Http, progress, token);
                Log.Info("Quran assets installed");
                App.Dispatcher.TryEnqueue(() =>
                {
                    Status = State.Ready;
                    Changed?.Invoke();
                });
            }
            catch (OperationCanceledException)
            {
                App.Dispatcher.TryEnqueue(() =>
                {
                    Status = State.Missing;
                    Changed?.Invoke();
                });
            }
            catch (Exception e)
            {
                Log.Error("Quran download", e);
                App.Dispatcher.TryEnqueue(() =>
                {
                    Status = State.Failed;
                    Error = e.Message;
                    Changed?.Invoke();
                });
            }
        }, token);
    }

    public void CancelDownload()
    {
        lock (_gate)
        {
            try
            {
                _download?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void SavePosition(int page, int surah, int ayah) =>
        App.Settings.Update(s => s with { LastRead = new QuranPosition(page, surah, ayah) });

    public bool IsBookmarked(int surah, int ayah) => App.Settings.Current.Bookmarks.Any(b => b.Surah == surah && b.Ayah == ayah);

    public void ToggleBookmark(int surah, int ayah, int page) => App.Settings.Update(s =>
    {
        var list = s.Bookmarks.Where(b => !(b.Surah == surah && b.Ayah == ayah)).ToList();
        if (list.Count == s.Bookmarks.Count) list.Insert(0, new Bookmark(surah, ayah, page, DateTimeOffset.Now));
        return s with { Bookmarks = list };
    });
}
