namespace YubiKeyCredentialManager;

internal sealed class CredentialCatalog
{
    private readonly List<UniversalCredential> _hardwareCredentials = [];
    private readonly List<UniversalCredential> _localWrappers = [];

    public List<UniversalCredential> Credentials =>
        _localWrappers.Concat(_hardwareCredentials).ToList();

    public void AddLocalWrapper(UniversalCredential credential) => _localWrappers.Insert(0, credential);

    public async Task RefreshHardwareCredentialsAsync(DeviceSnapshot? device, CancellationToken cancellationToken)
    {
        _hardwareCredentials.Clear();

        if (device is null)
        {
            return;
        }

        _hardwareCredentials.AddRange(await OathCredentialReader.ReadAsync(device, cancellationToken));
        _hardwareCredentials.AddRange(await PivCredentialReader.ReadAsync(device, cancellationToken));
        _hardwareCredentials.AddRange(await FidoCredentialReader.ReadAsync(device, cancellationToken));
    }

    internal static UniversalCredential HardwareStatus(DeviceSnapshot device, string kind, string status) =>
        new(
            Id: $"status-{kind}-{device.Id}".ToStableId(),
            DisplayName: $"{kind} status",
            Kind: kind,
            Source: CredentialSource.YubiKey,
            Status: status,
            Created: DateTimeOffset.Now,
            LastSeen: DateTimeOffset.Now,
            Facets: [new(kind, "Read-only probe", status), new("Device", device.Name, device.ConnectionSummary)]);
}
