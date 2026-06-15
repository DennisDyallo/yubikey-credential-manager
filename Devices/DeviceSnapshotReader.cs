using Yubico.YubiKit.Core.Interfaces;

namespace YubiKeyCredentialManager;

internal static class DeviceSnapshotReader
{
    public static async Task<DeviceSnapshot> ReadAsync(IYubiKey key, CancellationToken cancellationToken)
    {
        var details = new List<LabeledValue>
        {
            new("Available", key.AvailableConnections.ToString())
        };

        var name = "YubiKey";
        var subtitle = key.DeviceId;

        try
        {
            var info = await YubiKitReflection.InvokeExtensionAsync(
                "Yubico.YubiKit.Management",
                "Yubico.YubiKit.Management.IYubiKeyExtensions",
                "GetDeviceInfoAsync",
                key,
                cancellationToken);

            if (info is not null)
            {
                var serial = YubiKitReflection.Property(info, "SerialNumber");
                var firmware = YubiKitReflection.Property(info, "FirmwareVersion");
                var formFactor = YubiKitReflection.Property(info, "FormFactor");
                var version = firmware?.ToString();

                name = serial is null ? "YubiKey" : $"YubiKey {serial}";
                subtitle = string.Join("  ", new[] { version, formFactor?.ToString() }.Where(v => !string.IsNullOrWhiteSpace(v)));
                details.Add(new("Serial", serial?.ToString() ?? "Unavailable"));
                details.Add(new("Firmware", version ?? "Unavailable"));
                details.Add(new("Form factor", formFactor?.ToString() ?? "Unavailable"));
                AddIfPresent(details, info, "IsFipsSeries", "FIPS");
                AddIfPresent(details, info, "IsSkySeries", "Security Key series");
            }
        }
        catch (Exception ex)
        {
            details.Add(new("Device info", $"{ex.GetType().Name}: {ex.Message}"));
        }

        return new DeviceSnapshot(
            Id: key.DeviceId,
            Name: name,
            Subtitle: string.IsNullOrWhiteSpace(subtitle) ? key.DeviceId : subtitle,
            ConnectionSummary: key.AvailableConnections.ToString(),
            DetailLines: details,
            Key: key);
    }

    private static void AddIfPresent(List<LabeledValue> details, object source, string propertyName, string label)
    {
        var value = YubiKitReflection.Property(source, propertyName);
        if (value is not null)
        {
            details.Add(new(label, value.ToString() ?? "Unavailable"));
        }
    }
}

