namespace YubiKeyCredentialManager;

internal static class IdExtensions
{
    public static string ToStableId(this string value)
    {
        var chars = value
            .Select(ch => char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-')
            .ToArray();

        return new string(chars).Trim('-');
    }
}

