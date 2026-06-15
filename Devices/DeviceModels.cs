using Yubico.YubiKit.Core.Interfaces;

namespace V2SdkTest;

internal sealed record DeviceSnapshot(
    string Id,
    string Name,
    string Subtitle,
    string ConnectionSummary,
    IReadOnlyList<LabeledValue> DetailLines,
    IYubiKey Key);

internal sealed record LabeledValue(string Label, string Value);

