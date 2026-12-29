using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pimmer.Core.Storage;

/// <summary>JSON-file backed local storage. Holds metadata only, never tokens.</summary>
public sealed class LocalStore
{
    public const int MaxHistory = 300;
    /// <summary>The most messages remembered per PIM object and per group.</summary>
    public const int MaxJustifications = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Lock _lock = new();
    private readonly string _dataPath;
    private readonly string _cachePath;

    /// <param name="defaultSettingsPath">
    /// Optional <see cref="PimmerSettings"/> JSON (written by the installer) used to seed settings
    /// when no data file exists yet. Existing user data is never overwritten.
    /// </param>
    public LocalStore(string dataDirectory, string? defaultSettingsPath = null)
    {
        DataDirectory = dataDirectory;
        Directory.CreateDirectory(dataDirectory);
        _dataPath = Path.Combine(dataDirectory, "pimmer.json");
        _cachePath = Path.Combine(dataDirectory, "cache.json");
        var existing = Load<StoreData>(_dataPath);
        Data = existing ?? new StoreData();
        if (existing is null && defaultSettingsPath is not null)
            Data.Settings = Load<PimmerSettings>(defaultSettingsPath) ?? Data.Settings;
        Upgrade(Data);
        Cache = Load<CacheData>(_cachePath) ?? new CacheData();
    }

    public string DataDirectory { get; }
    public StoreData Data { get; }
    public CacheData Cache { get; }

    public event Action? Changed;

    public void Update(Action<StoreData> change)
    {
        lock (_lock)
        {
            change(Data);
            Save(_dataPath, Data);
        }
        Changed?.Invoke();
    }

    public void UpdateCache(Action<CacheData> change)
    {
        lock (_lock)
        {
            change(Cache);
            Save(_cachePath, Cache);
        }
    }

    public T Read<T>(Func<StoreData, T> read)
    {
        lock (_lock) return read(Data);
    }

    public bool IsFavorite(string key) => Read(d => d.Favorites.Contains(key));

    public void ToggleFavorite(string key) => Update(d =>
    {
        if (!d.Favorites.Remove(key)) d.Favorites.Add(key);
    });

    public PimGroup AddGroup(string name)
    {
        var g = new PimGroup { Name = name.Trim() };
        Update(d => d.Groups.Add(g));
        return g;
    }

    public void AddToGroup(string groupId, IEnumerable<string> keys) => Update(d =>
    {
        var g = d.Groups.FirstOrDefault(x => x.Id == groupId);
        if (g is null) return;
        foreach (var k in keys)
            if (!g.ItemKeys.Contains(k)) g.ItemKeys.Add(k);
    });

    public void RemoveFromGroup(string groupId, IEnumerable<string> keys) => Update(d =>
    {
        var set = keys.ToHashSet();
        d.Groups.FirstOrDefault(x => x.Id == groupId)?.ItemKeys.RemoveAll(set.Contains);
    });

    public void MoveGroup(string groupId, int delta) => Update(d =>
    {
        var i = d.Groups.FindIndex(x => x.Id == groupId);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= d.Groups.Count) return;
        (d.Groups[i], d.Groups[j]) = (d.Groups[j], d.Groups[i]);
    });

    public void RecordActivation(IEnumerable<HistoryEntry> entries, int durationMinutes) => Update(d =>
    {
        d.History.InsertRange(0, entries);
        foreach (var e in entries.Where(e => e.Action == "Activate" && e.Result != "Failed" && e.DurationMinutes > 0))
        {
            if (!d.ItemMessages.TryGetValue(e.ItemKey, out var m)) d.ItemMessages[e.ItemKey] = m = new ItemMessages();
            m.LastDurationMinutes = e.DurationMinutes;
        }
        if (d.History.Count > MaxHistory) d.History.RemoveRange(MaxHistory, d.History.Count - MaxHistory);
        d.LastDurationMinutes = durationMinutes;
    });

    /// <summary>
    /// Remembers a used message. A group activation stores it on the group only; a single-item
    /// activation stores it on that item only (and optionally as its default). Without either,
    /// as for an ad-hoc multi-select, it is not remembered.
    /// </summary>
    public void RememberMessage(string? message, string? itemKey, string? groupId, bool setAsDefault) => Update(d =>
    {
        message = message?.Trim();
        if (string.IsNullOrEmpty(message)) return;
        if (groupId is not null)
        {
            var g = d.Groups.FirstOrDefault(x => x.Id == groupId);
            if (g is null) return;
            g.LastJustification = message;
            AddFirst(g.Messages, message, g.DefaultJustification);
        }
        else if (itemKey is not null)
        {
            if (!d.ItemMessages.TryGetValue(itemKey, out var m)) d.ItemMessages[itemKey] = m = new ItemMessages();
            m.Last = message;
            if (setAsDefault) m.Default = message;
            AddFirst(m.Messages, message, m.Default);
        }
    });

    /// <summary>Sets what a group activation starts with. A default message is also offered in the group's list.</summary>
    public void SetGroupDefaults(string groupId, string? justification, int? durationMinutes) => Update(d =>
    {
        var g = d.Groups.FirstOrDefault(x => x.Id == groupId);
        if (g is null) return;
        g.DefaultJustification = string.IsNullOrWhiteSpace(justification) ? null : justification.Trim();
        g.DefaultDurationMinutes = durationMinutes;
        AddLast(g.Messages, g.DefaultJustification);
        Trim(g.Messages, g.DefaultJustification);
    });

    public void ClearItemDefault(string itemKey) => Update(d =>
    {
        if (!d.ItemMessages.TryGetValue(itemKey, out var m)) return;
        m.Default = null;
        if (m.Last is null && m.Messages.Count == 0 && m.LastDurationMinutes is null) d.ItemMessages.Remove(itemKey);
    });

    /// <summary>
    /// Forgets a message of one group, or else of one item, also as its default. When it was the last
    /// message, the next most recent one takes its place.
    /// </summary>
    public void RemoveSavedMessage(string message, string? itemKey, string? groupId) => Update(d =>
    {
        if (groupId is not null)
        {
            var g = d.Groups.FirstOrDefault(x => x.Id == groupId);
            if (g is null) return;
            g.Messages.Remove(message);
            if (g.DefaultJustification == message) g.DefaultJustification = null;
            if (g.LastJustification == message) g.LastJustification = g.Messages.FirstOrDefault();
        }
        else if (itemKey is not null && d.ItemMessages.TryGetValue(itemKey, out var m))
        {
            m.Messages.Remove(message);
            if (m.Default == message) m.Default = null;
            if (m.Last == message) m.Last = m.Messages.FirstOrDefault();
        }
    });

    /// <summary>
    /// Fills the lists per item and per group once, from what an earlier version stored. The result is saved with
    /// the first change, not here, so that a disk that can't be written to does not keep Pimmer from starting.
    /// </summary>
    private static void Upgrade(StoreData d)
    {
        if (d.Version >= StoreData.CurrentVersion) return;

        // History has the newest entry first.
        var used = d.History.Where(h => !string.IsNullOrWhiteSpace(h.Justification)).ToLookup(h => h.ItemKey, h => h.Justification);
        foreach (var key in used.Select(x => x.Key))
            d.ItemMessages.TryAdd(key, new ItemMessages());
        foreach (var (key, m) in d.ItemMessages)
        {
            m.Messages = Merge([m.Last, .. used[key], m.Default], m.Default);
            m.Last ??= used[key].FirstOrDefault()?.Trim();
        }
        foreach (var g in d.Groups)
            g.Messages = Merge([g.LastJustification, g.DefaultJustification], g.DefaultJustification);
        d.Version = StoreData.CurrentVersion;
    }

    private static List<string> Merge(IEnumerable<string?> messages, string? defaultMessage)
    {
        var list = new List<string>();
        foreach (var message in messages) AddLast(list, message);
        Trim(list, defaultMessage);
        return list;
    }

    private static void AddFirst(List<string> list, string message, string? defaultMessage)
    {
        list.Remove(message);
        list.Insert(0, message);
        Trim(list, defaultMessage);
    }

    private static void AddLast(List<string> list, string? message)
    {
        message = message?.Trim();
        if (!string.IsNullOrEmpty(message) && !list.Contains(message)) list.Add(message);
    }

    /// <summary>Drops the oldest messages above the limit, but never the default.</summary>
    private static void Trim(List<string> list, string? defaultMessage)
    {
        while (list.Count > MaxJustifications)
            list.RemoveAt(list.FindLastIndex(m => m != defaultMessage));
    }

    private static T? Load<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions) : null;
        }
        catch (JsonException)
        {
            File.Copy(path, path + ".corrupt", overwrite: true);
            return null;
        }
    }

    private static void Save<T>(string path, T value)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }
}
