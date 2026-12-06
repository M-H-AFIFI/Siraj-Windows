using System.Text.Json;
using System.Text.Json.Serialization;

namespace Siraj.Core.Devotions;

public sealed class Journal
{
    public Quran.KhatmaState? Khatma { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = false, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Journal))]
internal partial class JournalJson : JsonSerializerContext;

public sealed class JournalStore : IDisposable
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly Timer _timer;
    private bool _dirty;
    private bool _disposed;

    public Journal Current { get; }

    public event Action? Changed;

    public JournalStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "journal.json");
        Current = Load();
        _timer = new Timer(_ => Flush());
    }

    private Journal Load()
    {
        try
        {
            if (!File.Exists(_path)) return new Journal();
            return JsonSerializer.Deserialize(File.ReadAllText(_path), JournalJson.Default.Journal) ?? new Journal();
        }
        catch (Exception)
        {
            try
            {
                File.Copy(_path, Path.ChangeExtension(_path, ".bad.json"), overwrite: true);
            }
            catch
            {
            }
            return new Journal();
        }
    }

    public void Update(Action<Journal> change)
    {
        lock (_lock)
        {
            change(Current);
            _dirty = true;
            if (!_disposed) _timer.Change(800, Timeout.Infinite);
        }
        Changed?.Invoke();
    }

    public void Flush()
    {
        string json;
        lock (_lock)
        {
            if (!_dirty) return;
            json = JsonSerializer.Serialize(Current, JournalJson.Default.Journal);
            _dirty = false;
        }
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var temp = _path + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, _path, overwrite: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 0) Thread.Sleep(25);
            }
        }
        lock (_lock) _dirty = true;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _timer.Dispose();
        Flush();
    }
}
