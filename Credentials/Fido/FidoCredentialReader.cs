namespace YubiKeyCredentialManager;

internal static class FidoCredentialReader
{
    public static async Task<IReadOnlyList<UniversalCredential>> ReadAsync(DeviceSnapshot device, CancellationToken cancellationToken)
    {
        var hardwareCredentials = new List<UniversalCredential>();
        try
        {
            var info = await YubiKitReflection.InvokeExtensionAsync(
                "Yubico.YubiKit.Fido2",
                "Yubico.YubiKit.Fido2.IYubiKeyExtensions",
                "GetFidoInfoAsync",
                device.Key,
                cancellationToken);

            var versions = YubiKitReflection.JoinEnumerable(YubiKitReflection.Property(info, "Versions"));
            var transports = YubiKitReflection.JoinEnumerable(YubiKitReflection.Property(info, "Transports"));
            var remaining = YubiKitReflection.Property(info, "RemainingDiscoverableCredentials")?.ToString();
            var maxList = YubiKitReflection.Property(info, "MaxCredentialCountInList")?.ToString();

            hardwareCredentials.Add(new UniversalCredential(
                Id: $"fido-{device.Id}".ToStableId(),
                DisplayName: "FIDO/WebAuthn authenticator",
                Kind: "FIDO/WebAuthn",
                Source: CredentialSource.YubiKey,
                Status: "Authenticator info",
                Created: DateTimeOffset.Now,
                LastSeen: DateTimeOffset.Now,
                Facets:
                [
                    new("FIDO2", "Versions", versions),
                    new("WebAuthn", "Discoverable credential store", $"Remaining {remaining ?? "unknown"}, max list {maxList ?? "unknown"}"),
                    new("Transport", "Available", transports),
                    new("Device", device.Name, device.ConnectionSummary)
                ]));
        }
        catch (Exception ex)
        {
            hardwareCredentials.Add(CredentialCatalog.HardwareStatus(device, "FIDO/WebAuthn", $"Unavailable: {ex.GetType().Name}: {ex.Message}"));
        }

        return hardwareCredentials;
    }
}
