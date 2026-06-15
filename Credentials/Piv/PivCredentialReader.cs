namespace YubiKeyCredentialManager;

internal static class PivCredentialReader
{
    public static async Task<IReadOnlyList<UniversalCredential>> ReadAsync(DeviceSnapshot device, CancellationToken cancellationToken)
    {
        var hardwareCredentials = new List<UniversalCredential>();
        object? session = null;
        try
        {
            session = await YubiKitReflection.InvokeExtensionAsync(
                "Yubico.YubiKit.Piv",
                "Yubico.YubiKit.Piv.IYubiKeyExtensions",
                "CreatePivSessionAsync",
                device.Key,
                cancellationToken,
                null,
                null);

            var slotType = Type.GetType("Yubico.YubiKit.Piv.PivSlot, Yubico.YubiKit.Piv", throwOnError: true)!;
            foreach (var slot in Enum.GetValues(slotType).Cast<object>().Where(IsInterestingPivSlot))
            {
                var slotName = slot.ToString() ?? "PIV slot";
                object? certificate = null;
                object? metadata = null;

                try
                {
                    certificate = await YubiKitReflection.InvokeInstanceAsync(session!, "GetCertificateAsync", cancellationToken, slot);
                }
                catch
                {
                    // Empty slots and access restrictions are expected in a dashboard view.
                }

                try
                {
                    metadata = await YubiKitReflection.InvokeInstanceAsync(session!, "GetSlotMetadataAsync", cancellationToken, slot);
                }
                catch
                {
                    // Older firmware or empty slots may not return metadata.
                }

                if (certificate is null && metadata is null)
                {
                    continue;
                }

                var subject = YubiKitReflection.Property(certificate, "Subject")?.ToString();
                var thumbprint = YubiKitReflection.Property(certificate, "Thumbprint")?.ToString();
                var algorithm = YubiKitReflection.Property(metadata, "Algorithm")?.ToString();
                var pinPolicy = YubiKitReflection.Property(metadata, "PinPolicy")?.ToString();
                var touchPolicy = YubiKitReflection.Property(metadata, "TouchPolicy")?.ToString();
                var title = string.IsNullOrWhiteSpace(subject) ? $"PIV {slotName}" : subject;

                hardwareCredentials.Add(new UniversalCredential(
                    Id: $"piv-{device.Id}-{slotName}".ToStableId(),
                    DisplayName: title,
                    Kind: "PIV",
                    Source: CredentialSource.YubiKey,
                    Status: certificate is null ? "Key metadata" : "Certificate present",
                    Created: DateTimeOffset.Now,
                    LastSeen: DateTimeOffset.Now,
                    Facets:
                    [
                        new("PIV", slotName, $"Algorithm {algorithm ?? "unknown"}, PIN {pinPolicy ?? "unknown"}, touch {touchPolicy ?? "unknown"}"),
                        new("Certificate", subject ?? "No readable certificate subject", thumbprint ?? "No thumbprint"),
                        new("Device", device.Name, device.ConnectionSummary)
                    ]));
            }
        }
        catch (Exception ex)
        {
            hardwareCredentials.Add(CredentialCatalog.HardwareStatus(device, "PIV", $"Unavailable: {ex.GetType().Name}: {ex.Message}"));
        }
        finally
        {
            await YubiKitReflection.DisposeIfNeededAsync(session);
        }

        return hardwareCredentials;
    }

    private static bool IsInterestingPivSlot(object value)
    {
        var name = value.ToString() ?? "";
        return name.Contains("Authentication", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Signature", StringComparison.OrdinalIgnoreCase)
            || name.Contains("KeyManagement", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Card", StringComparison.OrdinalIgnoreCase)
            || name is "Authentication" or "Signature" or "KeyManagement" or "CardAuthentication"
            || name is "Slot9A" or "Slot9C" or "Slot9D" or "Slot9E";
    }
}
