using System.Net.Http;
using Microsoft.UI.Dispatching;
using Siraj.Core.Audio;
using Siraj.Core.Quran;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace Siraj.App.Services;

public enum MediaKind { None, Listen, Radio }

public enum RepeatMode { Off, All, One }

public sealed record ListenTrack(string Id, string Title, string Subtitle, Uri Url, string? Artwork, int? SurahNumber = null, string? ReciterId = null);

internal sealed class MediaHubService : IDisposable
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(10) };

    private readonly DispatcherQueue _ui;
    private readonly MediaPlayer _player = new();
    private readonly MediaPlayer _ambientPlayer = new() { IsLoopingEnabled = true };
    private readonly DispatcherQueueTimer _tick;
    private readonly List<ListenTrack> _queue = [];
    private int _queueIndex = -1;
    private DateTimeOffset? _sleepAt;
    private bool _sleepEndOfTrack;
    private CancellationTokenSource? _radioCts;
    private CancellationTokenSource? _ambientCts;
    private readonly object _dlGate = new();
    private readonly Dictionary<string, HashSet<int>> _downloadedSurahs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<int>> _downloadedRare = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CancellationTokenSource Cts, double Progress)> _activeDownloads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (CancellationTokenSource Cts, int Done, int Total)> _batchDownloads = new(StringComparer.Ordinal);
    private bool _disposed;

    public MediaKind Kind { get; private set; } = MediaKind.None;
    public ListenTrack? CurrentTrack => _queueIndex >= 0 && _queueIndex < _queue.Count ? _queue[_queueIndex] : null;
    public RadioStation? CurrentStation { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool IsBuffering { get; private set; }
    public string? Error { get; private set; }
    public TimeSpan Position
    {
        get
        {
            if (_disposed) return TimeSpan.Zero;
            try { return _player.PlaybackSession?.Position ?? TimeSpan.Zero; }
            catch { return TimeSpan.Zero; }
        }
    }
    public TimeSpan Duration
    {
        get
        {
            if (_disposed) return TimeSpan.Zero;
            try { return _player.PlaybackSession?.NaturalDuration ?? TimeSpan.Zero; }
            catch { return TimeSpan.Zero; }
        }
    }
    public bool Shuffle { get; private set; }
    public RepeatMode Repeat { get; private set; } = RepeatMode.Off;
    public double Speed { get; private set; } = 1.0;
    public bool HasSleepTimer => _sleepAt != null || _sleepEndOfTrack;
    public TimeSpan? SleepRemaining => _sleepAt is { } at ? (at > DateTimeOffset.Now ? at - DateTimeOffset.Now : TimeSpan.Zero) : null;
    public bool SleepAtEndOfTrack => _sleepEndOfTrack;

    public string? ActiveAmbientId { get; private set; }
    public bool AmbientLoading { get; private set; }
    public bool IsAmbientPlaying { get; private set; }
    public string? AmbientError { get; private set; }
    public double AmbientVolume { get; private set; } = 0.35;

    public bool HasMedia => Kind != MediaKind.None && (CurrentTrack != null || CurrentStation != null);
    public bool HasAmbient => ActiveAmbientId != null;
    public bool HasAnyAudio => HasMedia || HasAmbient;
    public bool IsAnyPlaying => HasMedia ? IsPlaying : IsAmbientPlaying;
    public bool IsCurrentTrackOffline => CurrentTrack is { } tr && ResolveLocalTrackPath(tr) != null;

    public event Action? Changed;
    public event Action? PositionTick;
    public event Action? DownloadsChanged;

    public MediaHubService(DispatcherQueue ui)
    {
        _ui = ui;
        AmbientVolume = Math.Clamp(App.Settings.Current.AmbientVolume, 0.05, 1.0);
        _ambientPlayer.Volume = AppPaths.Muted ? 0 : AmbientVolume;
        _player.Volume = AppPaths.Muted ? 0 : 1.0;
        _player.PlaybackSession.PlaybackStateChanged += (_, _) => _ui.TryEnqueue(SyncPlaybackState);
        _ambientPlayer.PlaybackSession.PlaybackStateChanged += (_, _) => _ui.TryEnqueue(SyncAmbientState);
        _ambientPlayer.MediaFailed += (_, e) => _ui.TryEnqueue(() =>
        {
            if (_disposed) return;
            Log.Error($"ambient media failed: {e.Error} {e.ErrorMessage}");
            IsAmbientPlaying = false;
            AmbientLoading = false;
            AmbientError = e.ErrorMessage;
            UpdateTickTimer();
            Changed?.Invoke();
        });
        _player.MediaEnded += (_, _) => _ui.TryEnqueue(OnEnded);
        _player.MediaFailed += (_, e) => _ui.TryEnqueue(() =>
        {
            if (_disposed) return;
            Log.Error($"media failed: {e.Error} {e.ErrorMessage}");
            IsPlaying = false;
            IsBuffering = false;
            Error = e.ErrorMessage;
            UpdateTickTimer();
            Changed?.Invoke();
        });
        _player.CommandManager.IsEnabled = true;
        App.Adhan.PlayingChanged += p =>
        {
            if (p != null && IsPlaying)
                _ui.TryEnqueue(Pause);
        };

        _tick = _ui.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(500);
        _tick.Tick += (_, _) =>
        {
            if (_disposed)
            {
                _tick.Stop();
                return;
            }
            if (_sleepAt is { } at && DateTimeOffset.Now >= at)
            {
                _sleepAt = null;
                Pause();
                Changed?.Invoke();
                return;
            }
            if (IsPlaying || HasSleepTimer) PositionTick?.Invoke();
            else _tick.Stop();
        };
    }

    private void UpdateTickTimer()
    {
        if (_disposed)
        {
            _tick.Stop();
            return;
        }
        bool need = IsPlaying || IsAmbientPlaying || HasSleepTimer;
        if (need && !_tick.IsRunning) _tick.Start();
        else if (!need && _tick.IsRunning) _tick.Stop();
    }

    private void CancelRadioPending()
    {
        try { _radioCts?.Cancel(); } catch { }
        _radioCts?.Dispose();
        _radioCts = null;
    }

    private void CancelAmbientPending()
    {
        try { _ambientCts?.Cancel(); } catch { }
        _ambientCts?.Dispose();
        _ambientCts = null;
    }

    private void SyncPlaybackState()
    {
        if (_disposed) return;
        var state = _player.PlaybackSession.PlaybackState;
        IsPlaying = state == MediaPlaybackState.Playing;
        IsBuffering = state is MediaPlaybackState.Opening or MediaPlaybackState.Buffering;
        if (IsPlaying) Error = null;
        if (ActiveAmbientId != null)
        {
            if (IsPlaying && _ambientPlayer.PlaybackSession.PlaybackState != MediaPlaybackState.Playing && _ambientPlayer.Source != null)
                _ambientPlayer.Play();
            else if (!IsPlaying && _ambientPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
                _ambientPlayer.Pause();
        }
        UpdateTickTimer();
        Changed?.Invoke();
    }

    private void SyncAmbientState()
    {
        if (_disposed) return;
        IsAmbientPlaying = ActiveAmbientId != null && _ambientPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
        UpdateTickTimer();
        Changed?.Invoke();
    }

    private void OnEnded()
    {
        if (_disposed || Kind != MediaKind.Listen) return;
        if (_sleepEndOfTrack)
        {
            _sleepEndOfTrack = false;
            IsPlaying = false;
            UpdateTickTimer();
            Changed?.Invoke();
            return;
        }
        if (Repeat == RepeatMode.One)
        {
            Seek(TimeSpan.Zero);
            _player.Play();
            return;
        }
        Next(auto: true);
    }

    public void PlayReciterSurah(Reciter reciter, int surahNumber)
    {
        var loc = Loc.Current;
        var surahs = Enumerable.Range(1, 114).Select(n =>
        {
            string name = SurahTitle(n, loc.Language);
            return new ListenTrack(
                $"{reciter.Id}:{n}",
                name,
                reciter.Name(loc.Language),
                Reciters.SurahUrl(reciter, n),
                ListeningLibrary.PortraitFiles.TryGetValue(reciter.Id, out var f) ? $"Portraits/{f}" : null,
                SurahNumber: n,
                ReciterId: reciter.Id);
        }).ToList();
        App.Settings.Update(s => s with { LastListenReciterId = reciter.Id, LastListenSurah = surahNumber });
        PlayQueue(surahs, Math.Clamp(surahNumber - 1, 0, surahs.Count - 1));
    }

    public void PlayRare(RareCollection collection, int trackIndex = 0)
    {
        var loc = Loc.Current;
        var tracks = collection.Tracks.Select((tr, idx) =>
        {
            string title = string.Join(" · ", tr.Surahs.Select(s => SurahTitle(s, loc.Language)));
            return new ListenTrack($"{collection.Id}:{idx}", title, collection.Name(loc.Language), tr.Url, collection.PortraitFile, tr.Surahs.FirstOrDefault());
        }).ToList();
        PlayQueue(tracks, Math.Clamp(trackIndex, 0, tracks.Count - 1));
    }

    public void PlayQueue(IReadOnlyList<ListenTrack> tracks, int startIndex)
    {
        if (_disposed || tracks.Count == 0) return;
        CancelRadioPending();
        App.QuranPlayer.Stop();
        _queue.Clear();
        _queue.AddRange(tracks);
        _queueIndex = Math.Clamp(startIndex, 0, _queue.Count - 1);
        CurrentStation = null;
        Kind = MediaKind.Listen;
        Error = null;
        OpenCurrentTrack();
    }

    public async void PlayRadio(RadioStation station)
    {
        if (_disposed) return;
        CancelRadioPending();
        var cts = new CancellationTokenSource();
        _radioCts = cts;
        var ct = cts.Token;

        App.QuranPlayer.Stop();
        Kind = MediaKind.Radio;
        CurrentStation = station;
        _queue.Clear();
        _queueIndex = -1;
        Error = null;
        IsBuffering = true;
        App.Settings.Update(s => s with { LastRadioStationId = station.Id });
        Changed?.Invoke();

        try
        {
            var url = await ResolveStreamUrlAsync(station.StreamUrl, ct);
            if (_disposed || ct.IsCancellationRequested || Kind != MediaKind.Radio || CurrentStation?.Id != station.Id) return;
            _ui.TryEnqueue(() =>
            {
                if (_disposed || ct.IsCancellationRequested || Kind != MediaKind.Radio || CurrentStation?.Id != station.Id) return;
                try
                {
                    _player.Source = MediaSource.CreateFromUri(url);
                    _player.PlaybackSession.PlaybackRate = 1.0;
                    _player.Volume = AppPaths.Muted ? 0 : 1.0;
                    _player.Play();
                    UpdateSmtc(station.Name(Loc.Current.Language), station.Location(Loc.Current.Language));
                }
                catch (Exception e)
                {
                    Log.Error("radio play", e);
                    Error = e.Message;
                    IsBuffering = false;
                    Changed?.Invoke();
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Log.Error("radio resolve", e);
            _ui.TryEnqueue(() =>
            {
                if (_disposed || CurrentStation?.Id != station.Id) return;
                Error = e.Message;
                IsBuffering = false;
                Changed?.Invoke();
            });
        }
    }

    private static async Task<Uri> ResolveStreamUrlAsync(string raw, CancellationToken ct)
    {
        var uri = new Uri(raw);
        if (!raw.Contains("radiojar.com", StringComparison.OrdinalIgnoreCase)) return uri;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location is { } loc)
            {
                var target = loc.IsAbsoluteUri ? loc : new Uri(uri, loc);
                if (target.Scheme == Uri.UriSchemeHttp)
                {
                    var b = new UriBuilder(target) { Scheme = Uri.UriSchemeHttps, Port = -1 };
                    return b.Uri;
                }
                return target;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
        }
        return uri;
    }

    private void OpenCurrentTrack()
    {
        var track = CurrentTrack;
        if (track == null) return;
        IsBuffering = true;
        Error = null;
        try
        {
            var localPath = ResolveLocalTrackPath(track);
            var sourceUri = localPath != null ? new Uri(localPath) : track.Url;
            _player.Source = MediaSource.CreateFromUri(sourceUri);
            _player.PlaybackSession.PlaybackRate = Speed;
            _player.Volume = AppPaths.Muted ? 0 : 1.0;
            _player.Play();
            if (localPath != null) IsBuffering = false;
            if (track.ReciterId != null && track.SurahNumber is { } s)
                App.Settings.Update(st => st with { LastListenReciterId = track.ReciterId, LastListenSurah = s });
            UpdateSmtc(track.Title, track.Subtitle);
        }
        catch (Exception e)
        {
            Log.Error("listen play", e);
            Error = e.Message;
            IsBuffering = false;
        }
        Changed?.Invoke();
    }

    private void UpdateSmtc(string title, string artist)
    {
        try
        {
            var smtc = _player.SystemMediaTransportControls;
            var updater = smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = title;
            updater.MusicProperties.Artist = artist;
            updater.Update();
        }
        catch { }
    }

    public void TogglePlayPause()
    {
        if (HasMedia)
        {
            if (IsPlaying) Pause();
            else
            {
                App.QuranPlayer.Stop();
                _player.Play();
            }
            return;
        }
        if (HasAmbient)
        {
            if (IsAmbientPlaying)
            {
                _ambientPlayer.Pause();
                IsAmbientPlaying = false;
            }
            else if (_ambientPlayer.Source != null)
            {
                _ambientPlayer.Volume = AppPaths.Muted ? 0 : AmbientVolume;
                _ambientPlayer.Play();
                IsAmbientPlaying = true;
            }
            else if (ActiveAmbientId is { } id)
            {
                var target = id;
                ActiveAmbientId = null;
                SetAmbient(target);
                return;
            }
            UpdateTickTimer();
            Changed?.Invoke();
        }
    }

    public void Pause()
    {
        if (_disposed) return;
        _player.Pause();
        if (_ambientPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) _ambientPlayer.Pause();
        IsPlaying = false;
        IsAmbientPlaying = false;
        UpdateTickTimer();
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (_disposed) return;
        CancelRadioPending();
        bool hadMedia = HasMedia;
        _player.Pause();
        _player.Source = null;
        Kind = MediaKind.None;
        CurrentStation = null;
        _queue.Clear();
        _queueIndex = -1;
        IsPlaying = false;
        IsBuffering = false;
        Error = null;
        if (!hadMedia)
        {
            CancelAmbientPending();
            _ambientPlayer.Pause();
            _ambientPlayer.Source = null;
            ActiveAmbientId = null;
            AmbientLoading = false;
            IsAmbientPlaying = false;
            AmbientError = null;
            App.Settings.Update(s => s with { AmbientSound = null });
        }
        else
        {
            _ambientPlayer.Pause();
            IsAmbientPlaying = false;
        }
        _sleepAt = null;
        _sleepEndOfTrack = false;
        UpdateTickTimer();
        Changed?.Invoke();
    }

    public void Next(bool auto = false)
    {
        if (Kind != MediaKind.Listen || _queue.Count == 0) return;
        if (Shuffle && _queue.Count > 1)
        {
            _queueIndex = Random.Shared.Next(_queue.Count);
            OpenCurrentTrack();
            return;
        }
        if (_queueIndex + 1 < _queue.Count)
        {
            _queueIndex++;
            OpenCurrentTrack();
        }
        else if (Repeat == RepeatMode.All || !auto)
        {
            _queueIndex = 0;
            OpenCurrentTrack();
        }
        else
        {
            IsPlaying = false;
            Changed?.Invoke();
        }
    }

    public void Previous()
    {
        if (Kind != MediaKind.Listen || _queue.Count == 0) return;
        if (Position.TotalSeconds > 4)
        {
            Seek(TimeSpan.Zero);
            return;
        }
        _queueIndex = (_queueIndex - 1 + _queue.Count) % _queue.Count;
        OpenCurrentTrack();
    }

    public void Seek(TimeSpan to)
    {
        if (Kind != MediaKind.Listen || Duration <= TimeSpan.Zero) return;
        var clamped = TimeSpan.FromMilliseconds(Math.Clamp(to.TotalMilliseconds, 0, Duration.TotalMilliseconds));
        _player.PlaybackSession.Position = clamped;
        PositionTick?.Invoke();
    }

    public void SeekBy(int seconds) => Seek(Position + TimeSpan.FromSeconds(seconds));

    public void ToggleShuffle()
    {
        Shuffle = !Shuffle;
        Changed?.Invoke();
    }

    public void CycleRepeat()
    {
        Repeat = Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        Changed?.Invoke();
    }

    public void SetSpeed(double speed)
    {
        Speed = Math.Clamp(speed, 0.75, 2.0);
        if (Kind == MediaKind.Listen) _player.PlaybackSession.PlaybackRate = Speed;
        Changed?.Invoke();
    }

    public void SetSleepTimer(int? minutes, bool endOfTrack = false)
    {
        if (_disposed) return;
        _sleepEndOfTrack = endOfTrack;
        _sleepAt = minutes is > 0 ? DateTimeOffset.Now.AddMinutes(minutes.Value) : null;
        UpdateTickTimer();
        Changed?.Invoke();
    }

    public async void SetAmbient(string? soundId)
    {
        if (_disposed) return;
        CancelAmbientPending();
        if (string.IsNullOrEmpty(soundId) || soundId == ActiveAmbientId)
        {
            ActiveAmbientId = null;
            AmbientLoading = false;
            IsAmbientPlaying = false;
            AmbientError = null;
            _ambientPlayer.Pause();
            _ambientPlayer.Source = null;
            App.Settings.Update(s => s with { AmbientSound = null });
            UpdateTickTimer();
            Changed?.Invoke();
            return;
        }
        var info = ListeningLibrary.AmbientSounds.FirstOrDefault(a => a.Id == soundId);
        if (info == null) return;
        var cts = new CancellationTokenSource();
        _ambientCts = cts;
        var ct = cts.Token;

        ActiveAmbientId = soundId;
        AmbientLoading = true;
        AmbientError = null;
        App.Settings.Update(s => s with { AmbientSound = soundId });
        Changed?.Invoke();

        string? tmp = null;
        try
        {
            var dir = Path.Combine(AppPaths.Data, "ambient");
            Directory.CreateDirectory(dir);
            var local = Path.Combine(dir, info.FileName);
            if (!File.Exists(local))
            {
                tmp = local + ".tmp";
                using var resp = await DownloadHttp.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 32768, useAsync: true))
                {
                    await src.CopyToAsync(dst, ct);
                }
                File.Move(tmp, local, overwrite: true);
                tmp = null;
            }
            if (_disposed || ct.IsCancellationRequested || ActiveAmbientId != soundId) return;
            _ui.TryEnqueue(() =>
            {
                if (_disposed || ct.IsCancellationRequested || ActiveAmbientId != soundId) return;
                AmbientLoading = false;
                AmbientError = null;
                _ambientPlayer.Source = MediaSource.CreateFromUri(new Uri(local));
                _ambientPlayer.Volume = AppPaths.Muted ? 0 : AmbientVolume;
                if (IsPlaying || !HasMedia)
                {
                    _ambientPlayer.Play();
                    IsAmbientPlaying = true;
                }
                UpdateTickTimer();
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException)
        {
            if (tmp != null) try { File.Delete(tmp); } catch { }
        }
        catch (Exception e)
        {
            if (tmp != null) try { File.Delete(tmp); } catch { }
            Log.Error("ambient download", e);
            _ui.TryEnqueue(() =>
            {
                if (_disposed || ActiveAmbientId != soundId) return;
                AmbientLoading = false;
                IsAmbientPlaying = false;
                ActiveAmbientId = null;
                AmbientError = Loc.Current["win_ambient_failed"];
                Changed?.Invoke();
            });
        }
    }

    public void SetAmbientVolume(double volume)
    {
        AmbientVolume = Math.Clamp(volume, 0.05, 1.0);
        _ambientPlayer.Volume = AppPaths.Muted ? 0 : AmbientVolume;
        App.Settings.Update(s => s with { AmbientVolume = AmbientVolume });
    }

    private static string SafeDirName(string id)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = id.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static string ReciterDir(string reciterId) =>
        Path.Combine(AppPaths.Data, "listen", SafeDirName(reciterId));

    private static string SurahFilePath(string reciterId, int surah) =>
        Path.Combine(ReciterDir(reciterId), $"{surah:000}.mp3");

    private static string RareDir(string collectionId) =>
        Path.Combine(AppPaths.Data, "listen", "rare", SafeDirName(collectionId));

    private static string RareFilePath(string collectionId, int trackIndex) =>
        Path.Combine(RareDir(collectionId), $"{trackIndex:000}.mp3");

    public static string SurahDownloadKey(string reciterId, int surah) => $"{reciterId}:{surah}";
    public static string RareDownloadKey(string collectionId, int trackIndex) => $"rare:{collectionId}:{trackIndex}";

    private HashSet<int> EnsureSurahIndexLocked(string reciterId)
    {
        if (_downloadedSurahs.TryGetValue(reciterId, out var set)) return set;
        set = [];
        var dir = ReciterDir(reciterId);
        if (Directory.Exists(dir))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.mp3"))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                if (int.TryParse(stem, out int num) && num is >= 1 and <= 114)
                    set.Add(num);
            }
        }
        _downloadedSurahs[reciterId] = set;
        return set;
    }

    private HashSet<int> EnsureRareIndexLocked(string collectionId)
    {
        if (_downloadedRare.TryGetValue(collectionId, out var set)) return set;
        set = [];
        var dir = RareDir(collectionId);
        if (Directory.Exists(dir))
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.mp3"))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                if (int.TryParse(stem, out int idx) && idx >= 0)
                    set.Add(idx);
            }
        }
        _downloadedRare[collectionId] = set;
        return set;
    }

    private string? ResolveLocalTrackPath(ListenTrack track)
    {
        if (track.ReciterId != null && track.SurahNumber is { } s)
        {
            var path = SurahFilePath(track.ReciterId, s);
            return File.Exists(path) ? path : null;
        }
        int colon = track.Id.IndexOf(':');
        if (colon > 0 && int.TryParse(track.Id[(colon + 1)..], out int idx))
        {
            var colId = track.Id[..colon];
            var path = RareFilePath(colId, idx);
            return File.Exists(path) ? path : null;
        }
        return null;
    }

    public bool IsSurahDownloaded(string reciterId, int surah)
    {
        lock (_dlGate) return EnsureSurahIndexLocked(reciterId).Contains(surah);
    }

    public int DownloadedSurahCount(string reciterId)
    {
        lock (_dlGate) return EnsureSurahIndexLocked(reciterId).Count;
    }

    public bool IsRareDownloaded(string collectionId, int trackIndex)
    {
        lock (_dlGate) return EnsureRareIndexLocked(collectionId).Contains(trackIndex);
    }

    public bool IsDownloading(string key)
    {
        lock (_dlGate) return _activeDownloads.ContainsKey(key);
    }

    public double DownloadProgressOf(string key)
    {
        lock (_dlGate) return _activeDownloads.TryGetValue(key, out var item) ? item.Progress : -1;
    }

    public bool IsBatchDownloading(string reciterId)
    {
        lock (_dlGate) return _batchDownloads.ContainsKey(reciterId);
    }

    public (int Done, int Total)? BatchProgressOf(string reciterId)
    {
        lock (_dlGate) return _batchDownloads.TryGetValue(reciterId, out var b) ? (b.Done, b.Total) : null;
    }

    private void NotifyDownloadsChanged()
    {
        if (_disposed) return;
        _ui.TryEnqueue(() =>
        {
            if (!_disposed) DownloadsChanged?.Invoke();
        });
    }

    public Task<bool> DownloadSurahAsync(Reciter reciter, int surah)
    {
        var key = SurahDownloadKey(reciter.Id, surah);
        return DownloadFileAsync(key, Reciters.SurahUrl(reciter, surah), SurahFilePath(reciter.Id, surah), () =>
        {
            lock (_dlGate) EnsureSurahIndexLocked(reciter.Id).Add(surah);
        });
    }

    public Task<bool> DownloadRareTrackAsync(RareCollection collection, int trackIndex)
    {
        if (trackIndex < 0 || trackIndex >= collection.Tracks.Count) return Task.FromResult(false);
        var key = RareDownloadKey(collection.Id, trackIndex);
        return DownloadFileAsync(key, collection.Tracks[trackIndex].Url, RareFilePath(collection.Id, trackIndex), () =>
        {
            lock (_dlGate) EnsureRareIndexLocked(collection.Id).Add(trackIndex);
        });
    }

    private async Task<bool> DownloadFileAsync(string key, Uri url, string destination, Action onComplete, CancellationToken externalCt = default)
    {
        if (_disposed) return false;
        if (File.Exists(destination))
        {
            onComplete();
            NotifyDownloadsChanged();
            return true;
        }
        CancellationTokenSource cts;
        lock (_dlGate)
        {
            if (_activeDownloads.ContainsKey(key)) return false;
            cts = externalCt.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(externalCt) : new CancellationTokenSource();
            _activeDownloads[key] = (cts, 0);
        }
        NotifyDownloadsChanged();

        string? tmp = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            tmp = destination + ".tmp";
            using var resp = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? -1;
            long received = 0;
            long lastNotify = Environment.TickCount64;

            await using (var src = await resp.Content.ReadAsStreamAsync(cts.Token))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 32768, useAsync: true))
            {
                var buffer = new byte[32768];
                int read;
                while ((read = await src.ReadAsync(buffer, cts.Token)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), cts.Token);
                    received += read;
                    if (total > 0)
                    {
                        long now = Environment.TickCount64;
                        if (now - lastNotify >= 120)
                        {
                            lastNotify = now;
                            double frac = Math.Clamp((double)received / total, 0, 1);
                            lock (_dlGate)
                            {
                                if (_activeDownloads.TryGetValue(key, out var cur))
                                    _activeDownloads[key] = (cur.Cts, frac);
                            }
                            NotifyDownloadsChanged();
                        }
                    }
                }
            }
            File.Move(tmp, destination, overwrite: true);
            tmp = null;
            onComplete();
            return true;
        }
        catch (OperationCanceledException)
        {
            if (tmp != null) try { File.Delete(tmp); } catch { }
            return false;
        }
        catch (Exception e)
        {
            if (tmp != null) try { File.Delete(tmp); } catch { }
            Log.Error($"listen download {key}", e);
            return false;
        }
        finally
        {
            lock (_dlGate)
            {
                if (_activeDownloads.Remove(key, out var removed))
                    removed.Cts.Dispose();
            }
            NotifyDownloadsChanged();
        }
    }

    public async void DownloadAllSurahs(Reciter reciter)
    {
        if (_disposed) return;
        CancellationTokenSource batchCts;
        List<int> pending;
        lock (_dlGate)
        {
            if (_batchDownloads.ContainsKey(reciter.Id)) return;
            var have = EnsureSurahIndexLocked(reciter.Id);
            pending = Enumerable.Range(1, 114).Where(n => !have.Contains(n)).ToList();
            if (pending.Count == 0) return;
            batchCts = new CancellationTokenSource();
            _batchDownloads[reciter.Id] = (batchCts, 114 - pending.Count, 114);
        }
        NotifyDownloadsChanged();

        try
        {
            foreach (int surah in pending)
            {
                if (_disposed || batchCts.IsCancellationRequested) break;
                var key = SurahDownloadKey(reciter.Id, surah);
                await DownloadFileAsync(key, Reciters.SurahUrl(reciter, surah), SurahFilePath(reciter.Id, surah), () =>
                {
                    lock (_dlGate) EnsureSurahIndexLocked(reciter.Id).Add(surah);
                }, batchCts.Token);

                lock (_dlGate)
                {
                    if (_batchDownloads.TryGetValue(reciter.Id, out var cur))
                        _batchDownloads[reciter.Id] = (cur.Cts, EnsureSurahIndexLocked(reciter.Id).Count, 114);
                }
                NotifyDownloadsChanged();
            }
        }
        finally
        {
            lock (_dlGate)
            {
                if (_batchDownloads.Remove(reciter.Id, out var removed))
                    removed.Cts.Dispose();
            }
            NotifyDownloadsChanged();
        }
    }

    public void CancelDownload(string key)
    {
        lock (_dlGate)
        {
            if (_activeDownloads.TryGetValue(key, out var item))
                try { item.Cts.Cancel(); } catch { }
        }
    }

    public void CancelBatchDownload(string reciterId)
    {
        lock (_dlGate)
        {
            if (_batchDownloads.TryGetValue(reciterId, out var item))
                try { item.Cts.Cancel(); } catch { }
        }
    }

    public void DeleteSurahDownload(string reciterId, int surah)
    {
        CancelDownload(SurahDownloadKey(reciterId, surah));
        var path = SurahFilePath(reciterId, surah);
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        lock (_dlGate) EnsureSurahIndexLocked(reciterId).Remove(surah);
        NotifyDownloadsChanged();
    }

    public void DeleteReciterDownloads(string reciterId)
    {
        CancelBatchDownload(reciterId);
        lock (_dlGate)
        {
            foreach (var (k, v) in _activeDownloads)
            {
                if (k.StartsWith(reciterId + ":", StringComparison.Ordinal))
                    try { v.Cts.Cancel(); } catch { }
            }
        }
        var dir = ReciterDir(reciterId);
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
        lock (_dlGate) _downloadedSurahs[reciterId] = [];
        NotifyDownloadsChanged();
    }

    public void DeleteRareDownload(string collectionId, int trackIndex)
    {
        CancelDownload(RareDownloadKey(collectionId, trackIndex));
        var path = RareFilePath(collectionId, trackIndex);
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        lock (_dlGate) EnsureRareIndexLocked(collectionId).Remove(trackIndex);
        NotifyDownloadsChanged();
    }

    public static string SurahTitle(int number, string language)
    {
        if (App.Quran.LoadedDatabase is { } db)
        {
            var s = db.Surah(number);
            return language is "ar" or "ur" ? s.Name : s.EnglishName;
        }
        return Loc.Current.Format("dashboard_surah_fallback", Loc.Current.Number(number));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelRadioPending();
        CancelAmbientPending();
        lock (_dlGate)
        {
            foreach (var item in _batchDownloads.Values) try { item.Cts.Cancel(); item.Cts.Dispose(); } catch { }
            foreach (var item in _activeDownloads.Values) try { item.Cts.Cancel(); item.Cts.Dispose(); } catch { }
            _batchDownloads.Clear();
            _activeDownloads.Clear();
        }
        _tick.Stop();
        _player.Dispose();
        _ambientPlayer.Dispose();
    }
}
