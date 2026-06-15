namespace YubiKeyCredentialManager;

internal static class DemoCredentials
{
    public static List<UniversalCredential> Create()
    {
        var now = DateTimeOffset.Now.AddDays(-14);
        return
        [
            new(
                Id: "demo-universal-admin",
                DisplayName: "Acme Admin Universal",
                Kind: "Universal",
                Source: CredentialSource.Demo,
                Status: "Demo metadata",
                Created: now,
                LastSeen: DateTimeOffset.Now,
                Facets:
                [
                    new("PIV", "Authentication slot", "Subject CN=Acme Admin, algorithm ECC P-256"),
                    new("FIDO/WebAuthn", "admin.acme.test", "Resident credential for Admin Console"),
                    new("OATH", "Acme:admin", "TOTP, 30 second period, touch optional")
                ]),
            new(
                Id: "demo-oath-github",
                DisplayName: "GitHub Engineering",
                Kind: "OATH",
                Source: CredentialSource.Demo,
                Status: "Demo metadata",
                Created: now.AddDays(3),
                LastSeen: DateTimeOffset.Now,
                Facets: [new("OATH", "GitHub:eng@example.test", "TOTP, SHA-1, 30 second period")]),
            new(
                Id: "demo-piv-vpn",
                DisplayName: "Corporate VPN Certificate",
                Kind: "PIV",
                Source: CredentialSource.Demo,
                Status: "Demo metadata",
                Created: now.AddDays(5),
                LastSeen: DateTimeOffset.Now,
                Facets: [new("PIV", "Key Management slot", "RSA 2048 certificate for VPN client authentication")]),
            new(
                Id: "demo-fido-passkey",
                DisplayName: "Passkey for Example Bank",
                Kind: "FIDO/WebAuthn",
                Source: CredentialSource.Demo,
                Status: "Demo metadata",
                Created: now.AddDays(8),
                LastSeen: DateTimeOffset.Now,
                Facets: [new("FIDO/WebAuthn", "bank.example.test", "Discoverable credential, user verified")])
        ];
    }
}

