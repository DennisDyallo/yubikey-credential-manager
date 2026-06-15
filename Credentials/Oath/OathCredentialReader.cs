using System.Collections;

namespace YubiKeyCredentialManager;

internal static class OathCredentialReader
{
    public static async Task<IReadOnlyList<UniversalCredential>> ReadAsync(DeviceSnapshot device, CancellationToken cancellationToken)
    {
        var hardwareCredentials = new List<UniversalCredential>();
        try
        {
            var credentials = await YubiKitReflection.InvokeExtensionAsync(
                "Yubico.YubiKit.Oath",
                "Yubico.YubiKit.Oath.IYubiKeyExtensions",
                "ListOathCredentialsAsync",
                device.Key,
                cancellationToken);

            foreach (var item in AsEnumerable(credentials))
            {
                var issuer = YubiKitReflection.Property(item, "Issuer")?.ToString();
                var name = YubiKitReflection.Property(item, "Name")?.ToString() ?? item.ToString() ?? "OATH credential";
                var period = YubiKitReflection.Property(item, "Period")?.ToString();
                var oathType = YubiKitReflection.Property(item, "OathType")?.ToString();
                var touch = YubiKitReflection.Property(item, "TouchRequired")?.ToString();
                var display = string.IsNullOrWhiteSpace(issuer) ? name : $"{issuer}:{name}";

                hardwareCredentials.Add(new UniversalCredential(
                    Id: $"oath-{device.Id}-{display}".ToStableId(),
                    DisplayName: display,
                    Kind: "OATH",
                    Source: CredentialSource.YubiKey,
                    Status: "Discovered",
                    Created: DateTimeOffset.Now,
                    LastSeen: DateTimeOffset.Now,
                    Facets:
                    [
                        new("OATH", display, $"Type {oathType ?? "unknown"}, period {period ?? "unknown"}, touch {touch ?? "unknown"}"),
                        new("Device", device.Name, device.ConnectionSummary)
                    ]));
            }
        }
        catch (Exception ex)
        {
            hardwareCredentials.Add(CredentialCatalog.HardwareStatus(device, "OATH", $"Unavailable: {ex.GetType().Name}: {ex.Message}"));
        }

        return hardwareCredentials;
    }

    private static IEnumerable<object> AsEnumerable(object? value)
    {
        if (value is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                if (item is not null)
                {
                    yield return item;
                }
            }
        }
    }
}
