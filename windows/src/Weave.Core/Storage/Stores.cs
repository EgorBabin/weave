namespace Weave.Core.Storage;

public sealed record HostSettings
{
    public string DeviceId { get; init; } = Guid.NewGuid().ToString();
    public string Name { get; init; } = Environment.MachineName;
    public int Port { get; init; } = 47800;
}

public sealed record PairedDevice(
    string DeviceId,
    string Name,
    string? Model,
    string Platform,
    string Fingerprint,
    DateTimeOffset PairedAt,
    DateTimeOffset? LastSeen = null);

/// <summary>Thread-safe list of paired client devices, persisted as JSON.</summary>
public sealed class PairedDeviceStore
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private List<PairedDevice> _devices;

    public PairedDeviceStore(string path)
    {
        _path = path;
        _devices = JsonFile.Read<List<PairedDevice>>(path) ?? [];
    }

    public event Action? Changed;

    public IReadOnlyList<PairedDevice> All
    {
        get { lock (_lock) return [.. _devices]; }
    }

    public PairedDevice? FindByFingerprint(string fp)
    {
        lock (_lock) return _devices.FirstOrDefault(d => d.Fingerprint == fp);
    }

    /// <summary>Adds or replaces a device (matched by id or fingerprint).</summary>
    public void Upsert(PairedDevice device)
    {
        lock (_lock)
        {
            _devices.RemoveAll(d => d.DeviceId == device.DeviceId || d.Fingerprint == device.Fingerprint);
            _devices.Add(device);
            Save();
        }
        Changed?.Invoke();
    }

    public void Touch(string deviceId, DateTimeOffset when)
    {
        lock (_lock)
        {
            var i = _devices.FindIndex(d => d.DeviceId == deviceId);
            if (i < 0) return;
            _devices[i] = _devices[i] with { LastSeen = when };
            Save();
        }
    }

    public bool Remove(string deviceId)
    {
        bool removed;
        lock (_lock)
        {
            removed = _devices.RemoveAll(d => d.DeviceId == deviceId) > 0;
            if (removed) Save();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    private void Save() => JsonFile.Write(_path, _devices);
}
