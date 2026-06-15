using YubiKeyCredentialManager;

Console.Title = "YubiKey Universal Credential Manager";
var options = CliOptions.Parse(args);
if (options.SmokeShellCommand is not null)
{
    return await new DashboardApp(renderOnce: false, startupCommand: null)
        .RunShellSmokeAsync(options.SmokeShellCommand, options.ExpectText, options.Timeout);
}

await new DashboardApp(options.RenderOnce, options.StartupCommand).RunAsync();
return 0;
