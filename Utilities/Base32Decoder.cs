namespace YubiKeyCredentialManager;

internal static class Base32Decoder
{
    public static byte[] Decode(string value)
    {
        var normalized = value
            .Trim()
            .TrimEnd('=')
            .Replace(" ", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .ToUpperInvariant();

        var output = new List<byte>();
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var ch in normalized)
        {
            var index = ch switch
            {
                >= 'A' and <= 'Z' => ch - 'A',
                >= '2' and <= '7' => ch - '2' + 26,
                _ => throw new FormatException($"Invalid Base32 character '{ch}'")
            };

            buffer = (buffer << 5) | index;
            bitsLeft += 5;

            if (bitsLeft >= 8)
            {
                output.Add((byte)((buffer >> (bitsLeft - 8)) & 0xff));
                bitsLeft -= 8;
            }
        }

        if (output.Count == 0)
        {
            throw new FormatException("Base32 secret decoded to zero bytes.");
        }

        return output.ToArray();
    }
}

