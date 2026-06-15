using Yubico.YubiKit.Core;
using Yubico.YubiKit.Core.YubiKey;

namespace YubiKeyCredentialManager;

internal sealed class YubiKeyInventory : IDisposable
{
    private readonly Dictionary<string, DeviceSnapshot> _cache = new(StringComparer.Ordinal);
    private readonly IDisposable _deviceChanges;
    private int _needsRefresh = 1;
    private bool _disposed;

    public IReadOnlyList<DeviceSnapshot> Devices { get; private set; } = [];

    public bool NeedsRefresh => Volatile.Read(ref _needsRefresh) == 1;

    public YubiKeyInventory()
    {
        _deviceChanges = YubiKeyManager.DeviceChanges.Subscribe(new ActionObserver<DeviceEvent>(_ => MarkNeedsRefresh()));
        YubiKeyManager.StartMonitoring();
    }

    public async Task<IReadOnlyList<DeviceSnapshot>> RefreshAsync(bool forceHardwareRead, CancellationToken cancellationToken)
    {
        Volatile.Write(ref _needsRefresh, 0);
        var keys = await YubiKeyManager.FindAllAsync(ConnectionType.All, forceHardwareRead, cancellationToken);
        var devices = new List<DeviceSnapshot>();
        var currentDeviceIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var key in keys.OrderBy(k => k.DeviceId, StringComparer.Ordinal))
        {
            currentDeviceIds.Add(key.DeviceId);
            if (!forceHardwareRead && _cache.TryGetValue(key.DeviceId, out var cached))
            {
                devices.Add(cached with { Key = key });
                continue;
            }

            var snapshot = await DeviceSnapshotReader.ReadAsync(key, cancellationToken);
            devices.Add(snapshot);
            _cache[key.DeviceId] = snapshot;
        }

        foreach (var removedDeviceId in _cache.Keys.Except(currentDeviceIds).ToList())
        {
            _cache.Remove(removedDeviceId);
        }

        Devices = devices;
        return Devices;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _deviceChanges.Dispose();
        YubiKeyManager.Shutdown();
    }

    private void MarkNeedsRefresh()
    {
        Volatile.Write(ref _needsRefresh, 1);
    }
}

