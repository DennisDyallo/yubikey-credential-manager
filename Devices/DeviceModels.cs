using Yubico.YubiKit.Core.Interfaces;

namespace YubiKeyCredentialManager;

internal sealed record DeviceSnapshot(
    string Id,
    string Name,
    string Subtitle,
    string ConnectionSummary,
    IReadOnlyList<LabeledValue> DetailLines,
    IYubiKey Key);

internal sealed record LabeledValue(string Label, string Value);

