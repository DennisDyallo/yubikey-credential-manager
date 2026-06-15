using System.Text;
using Spectre.Console;

namespace YubiKeyCredentialManager;

internal sealed partial class DashboardApp
{
    private readonly YubiKeyInventory _inventory = new();
    private readonly CredentialCatalog _catalog = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly PtyShell _shell = new();
    private readonly TimeSpan _refreshInterval = TimeSpan.FromSeconds(2);
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;
    private int _selectedDevice;
    private int _selectedCredential;
    private string _status = "Starting";
    private bool _commandMode;
    private readonly StringBuilder _commandBuffer = new();
    private FocusPane _focus = FocusPane.Shell;
    private readonly bool _renderOnce;
    private readonly string? _startupCommand;

    public DashboardApp(bool renderOnce, string? startupCommand)
    {
        _renderOnce = renderOnce;
        _startupCommand = startupCommand;
    }

    public async Task RunAsync()
    {
        try
        {
            AnsiConsole.Clear();
            AnsiConsole.MarkupLine("[bold teal]YubiKey Universal Credential Manager[/]");
            _shell.Start();

            await RefreshAsync(forceHardwareRead: true);
            if (!string.IsNullOrWhiteSpace(_startupCommand))
            {
                await ExecuteCommandAsync(_startupCommand);
            }

            var layout = CreateLayout();
            Render(layout);

            if (_renderOnce)
            {
                AnsiConsole.Write(layout);
                return;
            }

            await AnsiConsole.Live(layout)
                .AutoClear(false)
                .Overflow(VerticalOverflow.Ellipsis)
                .StartAsync(async context =>
                {
                    while (!_shutdown.IsCancellationRequested)
                    {
                        await HandleInputAsync();

                        if (_inventory.NeedsRefresh || DateTimeOffset.UtcNow - _lastRefresh >= _refreshInterval)
                        {
                            await RefreshAsync(forceHardwareRead: false);
                        }

                        Render(layout);
                        context.Refresh();
                        await Task.Delay(120, _shutdown.Token).ContinueWith(_ => { });
                    }
                });
        }
        finally
        {
            _shell.Dispose();
            _inventory.Dispose();
        }

        AnsiConsole.MarkupLine("[grey]Exited.[/]");
    }

    public async Task<int> RunShellSmokeAsync(string command, string? expected, TimeSpan timeout)
    {
        try
        {
            const string sentinel = "__CODEX_SHELL_SMOKE_DONE__";
            _shell.Start();
            _shell.SendText(command);
            _shell.SendText($"printf '\n{sentinel}\n'");

            var completed = await _shell.WaitForTextOccurrencesAsync(sentinel, minimumOccurrences: 2, timeout);
            await Task.Delay(TimeSpan.FromMilliseconds(150));

            var snapshot = BuildShellPaneSnapshot(visibleRows: 20);
            var assertionLines = snapshot.Where(line => !IsSmokeInputLine(line, command, sentinel));
            var matched = completed && (string.IsNullOrEmpty(expected) || assertionLines.Any(line => line.Contains(expected, StringComparison.Ordinal)));

            Console.WriteLine("Shell smoke diagnostic");
            Console.WriteLine($"Command: {command}");
            Console.WriteLine($"Expected: {expected ?? "(none)"}");
            Console.WriteLine($"Result: {(matched ? "PASS" : "FAIL")}");
            Console.WriteLine($"Completed: {completed}");
            Console.WriteLine($"Shell running: {_shell.IsRunning}");
            if (!string.IsNullOrWhiteSpace(_shell.StartupError))
            {
                Console.WriteLine($"Shell error: {_shell.StartupError}");
            }

            Console.WriteLine("Shell pane snapshot:");
            foreach (var line in snapshot)
            {
                Console.WriteLine(line);
            }

            return matched ? 0 : 1;
        }
        finally
        {
            _shell.Dispose();
            _inventory.Dispose();
        }
    }

    private static bool IsSmokeInputLine(string line, string command, string sentinel)
    {
        var trimmed = line.TrimEnd();
        return trimmed.Contains(sentinel, StringComparison.Ordinal)
            || trimmed.Equals(command, StringComparison.Ordinal)
            || trimmed.EndsWith($" {command}", StringComparison.Ordinal);
    }

    private async Task RefreshAsync(bool forceHardwareRead)
    {
        try
        {
            var previousDeviceId = CurrentDevice()?.Id;
            var devices = await _inventory.RefreshAsync(forceHardwareRead, _shutdown.Token);
            _selectedDevice = KeepSelection(devices, previousDeviceId, _selectedDevice);

            if (forceHardwareRead || devices.Count > 0)
            {
                await _catalog.RefreshHardwareCredentialsAsync(CurrentDevice(), _shutdown.Token);
            }

            _selectedCredential = Math.Clamp(_selectedCredential, 0, Math.Max(0, _catalog.Credentials.Count - 1));
            _lastRefresh = DateTimeOffset.UtcNow;
            _status = $"Last refresh {DateTimeOffset.Now:T}";
        }
        catch (OperationCanceledException)
        {
            _status = "Stopping";
        }
        catch (Exception ex)
        {
            _status = $"Refresh failed: {ex.GetType().Name}: {ex.Message}";
            _lastRefresh = DateTimeOffset.UtcNow;
        }
    }

    private DeviceSnapshot? CurrentDevice() =>
        _inventory.Devices.Count == 0 ? null : _inventory.Devices[Math.Clamp(_selectedDevice, 0, _inventory.Devices.Count - 1)];

    private static int KeepSelection(IReadOnlyList<DeviceSnapshot> devices, string? previousDeviceId, int fallback)
    {
        if (devices.Count == 0)
        {
            return 0;
        }

        if (!string.IsNullOrWhiteSpace(previousDeviceId))
        {
            var index = devices.ToList().FindIndex(d => d.Id == previousDeviceId);
            if (index >= 0)
            {
                return index;
            }
        }

        return Math.Clamp(fallback, 0, devices.Count - 1);
    }
}
