namespace YubiKeyCredentialManager;

internal sealed record UniversalCredential(
    string Id,
    string DisplayName,
    string Kind,
    CredentialSource Source,
    string Status,
    DateTimeOffset Created,
    DateTimeOffset LastSeen,
    IReadOnlyList<CredentialFacet> Facets);

internal sealed record CredentialFacet(string Kind, string Name, string Detail);

internal enum CredentialSource
{
    Demo,
    YubiKey,
    Local
}
