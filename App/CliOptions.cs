namespace YubiKeyCredentialManager;

internal sealed record CliOptions(bool RenderOnce, string? StartupCommand, string? SmokeShellCommand, string? ExpectText, TimeSpan Timeout)
{
    public static CliOptions Parse(string[] args)
    {
        var renderOnce = false;
        string? startupCommand = null;
        string? smokeShellCommand = null;
        string? expectText = null;
        var timeout = TimeSpan.FromMilliseconds(5000);

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--once":
                    renderOnce = true;
                    break;
                case "--cmd" when i + 1 < args.Length:
                    startupCommand = args[++i];
                    break;
                case "--smoke-shell" when i + 1 < args.Length:
                    smokeShellCommand = args[++i];
                    break;
                case "--expect" when i + 1 < args.Length:
                    expectText = args[++i];
                    break;
                case "--timeout-ms" when i + 1 < args.Length && int.TryParse(args[i + 1], out var timeoutMs):
                    i++;
                    timeout = TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs));
                    break;
            }
        }

        return new CliOptions(renderOnce, startupCommand, smokeShellCommand, expectText, timeout);
    }
}
