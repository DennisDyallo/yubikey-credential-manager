using System.Text;
using YubiKeyCredentialManager;

var tests = new (string Name, Func<Task> Run)[]
{
    ("CliOptions parses render, command, smoke, expect, and timeout", TestCliOptionsParse),
    ("CliOptions clamps timeout to at least one millisecond", TestCliOptionsTimeoutClamp),
    ("Base32Decoder decodes normalized RFC sample", TestBase32DecoderDecodesNormalizedSecret),
    ("Base32Decoder rejects invalid characters", TestBase32DecoderRejectsInvalidCharacters),
    ("Base32Decoder rejects empty secrets", TestBase32DecoderRejectsEmptySecrets),
    ("Shell smoke detects command output", () => TestShellSmokeAsync("echo codex-ok", "codex-ok")),
    ("Shell smoke exposes current working directory", () => TestShellSmokeAsync("pwd", Path.GetFileName(Environment.CurrentDirectory))),
    ("Shell smoke handles DEL line editing", () => TestShellSmokeAsync("echo hellX\u007fo", "hello")),
    ("Shell smoke handles BS line editing", () => TestShellSmokeAsync("echo hellX\bo", "hello")),
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL {name}");
        Console.WriteLine($"     {ex.GetType().Name}: {ex.Message}");
    }
}

return failures == 0 ? 0 : 1;

static Task TestCliOptionsParse()
{
    var options = CliOptions.Parse(
    [
        "--once",
        "--cmd",
        "refresh",
        "--smoke-shell",
        "echo codex-ok",
        "--expect",
        "codex-ok",
        "--timeout-ms",
        "1234"
    ]);

    Assert.True(options.RenderOnce, "RenderOnce should be true.");
    Assert.Equal("refresh", options.StartupCommand, "StartupCommand");
    Assert.Equal("echo codex-ok", options.SmokeShellCommand, "SmokeShellCommand");
    Assert.Equal("codex-ok", options.ExpectText, "ExpectText");
    Assert.Equal(TimeSpan.FromMilliseconds(1234), options.Timeout, "Timeout");
    return Task.CompletedTask;
}

static Task TestCliOptionsTimeoutClamp()
{
    var options = CliOptions.Parse(["--timeout-ms", "0"]);
    Assert.Equal(TimeSpan.FromMilliseconds(1), options.Timeout, "Timeout");
    return Task.CompletedTask;
}

static Task TestBase32DecoderDecodesNormalizedSecret()
{
    var decoded = Base32Decoder.Decode(" mz-xw 6===");
    Assert.Equal("foo", Encoding.ASCII.GetString(decoded), "decoded text");
    return Task.CompletedTask;
}

static Task TestBase32DecoderRejectsInvalidCharacters()
{
    Assert.Throws<FormatException>(() => Base32Decoder.Decode("MZXW6!"));
    return Task.CompletedTask;
}

static Task TestBase32DecoderRejectsEmptySecrets()
{
    Assert.Throws<FormatException>(() => Base32Decoder.Decode("  ===  "));
    return Task.CompletedTask;
}

static async Task TestShellSmokeAsync(string command, string expected)
{
    if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
    {
        Console.WriteLine("SKIP shell smoke requires a Unix-like shell.");
        return;
    }

    var app = new DashboardApp(renderOnce: false, startupCommand: null);
    var exitCode = await app.RunShellSmokeAsync(command, expected, TimeSpan.FromMilliseconds(5000));
    Assert.Equal(0, exitCode, "shell smoke exit code");
}

static class Assert
{
    public static void True(bool actual, string message)
    {
        if (!actual)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string name)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{name}: expected '{expected}', got '{actual}'.");
        }
    }

    public static void Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Expected {typeof(TException).Name}, got {ex.GetType().Name}.", ex);
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
