using System.Security.Cryptography;
using System.Text;
using Yubico.YubiKit.Fido2.Cose;
using Yubico.YubiKit.Fido2.Credentials;
using Yubico.YubiKit.Oath;
using Yubico.YubiKit.Piv;
using Yubico.YubiKit.WebAuthn;
using Yubico.YubiKit.WebAuthn.Client;
using Yubico.YubiKit.WebAuthn.Client.Registration;
using Yubico.YubiKit.WebAuthn.Preferences;

namespace YubiKeyCredentialManager;

internal sealed partial class DashboardApp
{
    private async Task ExecuteCommandAsync(string commandLine)
    {
        var args = SplitCommand(commandLine);
        if (args.Count == 0)
        {
            _status = "Empty command";
            return;
        }

        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "help":
                    _status = "Commands: oath create <issuer> <name> <base32secret>; piv generate <9a|9c|9d|9e>; fido create <rp-id> <user> <pin>; refresh";
                    break;
                case "refresh":
                case "r":
                    await RefreshAsync(forceHardwareRead: true);
                    break;
                case "oath" when args.Count >= 5 && args[1].Equals("create", StringComparison.OrdinalIgnoreCase):
                    await CreateOathCredentialAsync(args[2], args[3], args[4]);
                    break;
                case "piv" when args.Count >= 3 && args[1].Equals("generate", StringComparison.OrdinalIgnoreCase):
                    await GeneratePivCredentialAsync(args[2]);
                    break;
                case "fido" when args.Count >= 5 && args[1].Equals("create", StringComparison.OrdinalIgnoreCase):
                    await CreateFidoCredentialAsync(args[2], args[3], args[4]);
                    break;
                default:
                    _status = $"Unknown command: {commandLine}. Type :help";
                    break;
            }
        }
        catch (Exception ex)
        {
            _status = $"Command failed: {ex.GetType().Name}: {ex.Message}";
        }
    }

    private async Task CreateOathCredentialAsync(string issuer, string name, string base32Secret)
    {
        var device = RequireDevice();
        await using var session = await device.Key.CreateOathSessionAsync(null, null, _shutdown.Token);
        using var credential = new CredentialData
        {
            Issuer = issuer,
            Name = name,
            Secret = Base32Decoder.Decode(base32Secret),
            OathType = OathType.Totp,
            HashAlgorithm = OathHashAlgorithm.Sha1,
            Digits = 6,
            Period = 30
        };

        await session.PutCredentialAsync(credential, requireTouch: false, _shutdown.Token);
        _status = $"Created OATH credential {issuer}:{name}";
        await RefreshAsync(forceHardwareRead: true);
    }

    private async Task GeneratePivCredentialAsync(string slotName)
    {
        var device = RequireDevice();
        await using var session = await device.Key.CreatePivSessionAsync(null, null, _shutdown.Token);
        await session.AuthenticateAsync(PivSession.DefaultManagementKey.ToArray(), _shutdown.Token);
        var slot = ParsePivSlot(slotName);
        await session.GenerateKeyAsync(slot, PivAlgorithm.EccP256, PivPinPolicy.Once, PivTouchPolicy.Cached, _shutdown.Token);
        _status = $"Generated PIV key in {slot}";
        await RefreshAsync(forceHardwareRead: true);
    }

    private async Task CreateFidoCredentialAsync(string rpId, string userName, string pin)
    {
        var device = RequireDevice();
        if (!WebAuthnOrigin.TryParse($"https://{rpId}", out var origin))
        {
            throw new ArgumentException($"Invalid RP ID: {rpId}");
        }

        await using var client = await device.Key.CreateWebAuthnClientAsync(
            origin,
            static _ => false,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            null,
            null,
            _shutdown.Token);

        var challenge = RandomNumberGenerator.GetBytes(32);
        var userId = SHA256.HashData(Encoding.UTF8.GetBytes($"{rpId}:{userName}"))[..16];
        var options = new RegistrationOptions
        {
            Challenge = challenge,
            Rp = new PublicKeyCredentialRpEntity(rpId, rpId),
            User = new PublicKeyCredentialUserEntity(userId, userName, userName),
            PubKeyCredParams = [new CoseAlgorithm(-7), new CoseAlgorithm(-257)],
            ResidentKey = ResidentKeyPreference.Required,
            UserVerification = UserVerificationPreference.Required,
            Attestation = AttestationPreference.None
        };

        var response = await client.MakeCredentialAsync(options, pin, useUv: false, _shutdown.Token);
        _status = $"Created FIDO credential {rpId}/{userName} ({response.CredentialId.Length} bytes)";
        await RefreshAsync(forceHardwareRead: true);
    }

    private DeviceSnapshot RequireDevice() =>
        CurrentDevice() ?? throw new InvalidOperationException("Select a connected YubiKey first.");

    private static PivSlot ParsePivSlot(string value) =>
        value.ToLowerInvariant() switch
        {
            "9a" or "auth" or "authentication" => PivSlot.Authentication,
            "9c" or "sig" or "signature" => PivSlot.Signature,
            "9d" or "key" or "keymanagement" => PivSlot.KeyManagement,
            "9e" or "card" or "cardauthentication" => PivSlot.CardAuthentication,
            _ => Enum.TryParse<PivSlot>(value, ignoreCase: true, out var slot)
                ? slot
                : throw new ArgumentException($"Unknown PIV slot '{value}'")
        };

    private static IReadOnlyList<string> SplitCommand(string commandLine)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        foreach (var ch in commandLine)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            args.Add(current.ToString());
        }

        return args;
    }

    private void CreateLocalWrapper()
    {
        if (_catalog.Credentials.Count == 0)
        {
            _status = "No credential selected";
            return;
        }

        var selected = _catalog.Credentials[_selectedCredential];
        var wrapper = selected with
        {
            Id = $"local-{Guid.NewGuid():N}"[..18],
            Source = CredentialSource.Local,
            Status = "Local wrapper",
            LastSeen = DateTimeOffset.Now,
            Facets = selected.Facets.Prepend(new CredentialFacet("Universal", "Local metadata wrapper", "In memory for this run")).ToArray()
        };

        _catalog.AddLocalWrapper(wrapper);
        _selectedCredential = _catalog.Credentials.FindIndex(c => c.Id == wrapper.Id);
        _status = $"Created local wrapper for {selected.DisplayName}";
    }
}
