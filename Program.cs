using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;
using Yubico.YubiKit.Core;
using Yubico.YubiKit.Core.Interfaces;
using Yubico.YubiKit.Core.YubiKey;
using Yubico.YubiKit.Fido2;
using Yubico.YubiKit.Fido2.Cose;
using Yubico.YubiKit.Fido2.Credentials;
using Yubico.YubiKit.Oath;
using Yubico.YubiKit.Piv;
using Yubico.YubiKit.WebAuthn;
using Yubico.YubiKit.WebAuthn.Client;
using Yubico.YubiKit.WebAuthn.Client.Registration;
using Yubico.YubiKit.WebAuthn.Preferences;

Console.Title = "YubiKey Universal Credential Manager";
var options = CliOptions.Parse(args);
if (options.SmokeShellCommand is not null)
{
    return await new DashboardApp(renderOnce: false, startupCommand: null)
        .RunShellSmokeAsync(options.SmokeShellCommand, options.ExpectText, options.Timeout);
}

await new DashboardApp(options.RenderOnce, options.StartupCommand).RunAsync();
return 0;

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

internal sealed class DashboardApp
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

                        if (DateTimeOffset.UtcNow - _lastRefresh >= _refreshInterval)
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
            _shell.SendText($"printf '\\n{sentinel}\\n'");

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

    private async Task HandleInputAsync()
    {
        if (Console.IsInputRedirected || !Environment.UserInteractive)
        {
            return;
        }

        while (TryKeyAvailable())
        {
            var keyInfo = Console.ReadKey(intercept: true);
            if (IsFocusKey(keyInfo))
            {
                CycleFocus();
                continue;
            }

            if (_commandMode)
            {
                switch (keyInfo.Key)
                {
                    case ConsoleKey.Enter:
                        await ExecuteCommandAsync(_commandBuffer.ToString());
                        _commandBuffer.Clear();
                        _commandMode = false;
                        break;
                    case ConsoleKey.Escape:
                        _commandMode = false;
                        _commandBuffer.Clear();
                        _status = "Command cancelled";
                        break;
                    case ConsoleKey.Backspace:
                        if (_commandBuffer.Length > 0)
                        {
                            _commandBuffer.Length--;
                        }
                        break;
                    default:
                        if (!char.IsControl(keyInfo.KeyChar))
                        {
                            _commandBuffer.Append(keyInfo.KeyChar);
                        }
                        break;
                }

                continue;
            }

            if (_focus == FocusPane.Shell)
            {
                _shell.Send(keyInfo);
                continue;
            }

            switch (keyInfo.Key)
            {
                case ConsoleKey.Q:
                case ConsoleKey.Escape:
                    _shutdown.Cancel();
                    break;
                case ConsoleKey.R:
                    _status = "Refreshing";
                    await RefreshAsync(forceHardwareRead: true);
                    break;
                case ConsoleKey.RightArrow:
                    if (_focus != FocusPane.YubiKeys)
                    {
                        break;
                    }

                    _selectedDevice = Math.Min(_selectedDevice + 1, Math.Max(0, _inventory.Devices.Count - 1));
                    await _catalog.RefreshHardwareCredentialsAsync(CurrentDevice(), _shutdown.Token);
                    _selectedCredential = 0;
                    break;
                case ConsoleKey.LeftArrow:
                    if (_focus != FocusPane.YubiKeys)
                    {
                        break;
                    }

                    _selectedDevice = Math.Max(0, _selectedDevice - 1);
                    await _catalog.RefreshHardwareCredentialsAsync(CurrentDevice(), _shutdown.Token);
                    _selectedCredential = 0;
                    break;
                case ConsoleKey.DownArrow:
                    if (_focus == FocusPane.YubiKeys)
                    {
                        _selectedDevice = Math.Min(_selectedDevice + 1, Math.Max(0, _inventory.Devices.Count - 1));
                        await _catalog.RefreshHardwareCredentialsAsync(CurrentDevice(), _shutdown.Token);
                        _selectedCredential = 0;
                    }
                    else
                    {
                        _selectedCredential = Math.Min(_selectedCredential + 1, Math.Max(0, _catalog.Credentials.Count - 1));
                    }

                    break;
                case ConsoleKey.UpArrow:
                    if (_focus == FocusPane.YubiKeys)
                    {
                        _selectedDevice = Math.Max(0, _selectedDevice - 1);
                        await _catalog.RefreshHardwareCredentialsAsync(CurrentDevice(), _shutdown.Token);
                        _selectedCredential = 0;
                    }
                    else
                    {
                        _selectedCredential = Math.Max(0, _selectedCredential - 1);
                    }

                    break;
                case ConsoleKey.C:
                    CreateLocalWrapper();
                    break;
                case ConsoleKey.Oem1:
                    _commandMode = true;
                    _commandBuffer.Clear();
                    _status = "Command mode";
                    break;
                default:
                    if (keyInfo.KeyChar == ':')
                    {
                        _commandMode = true;
                        _commandBuffer.Clear();
                        _status = "Command mode";
                    }

                    break;
            }
        }
    }

    private static bool IsFocusKey(ConsoleKeyInfo keyInfo) =>
        keyInfo.Key == ConsoleKey.Tab && keyInfo.Modifiers.HasFlag(ConsoleModifiers.Shift);

    private void CycleFocus()
    {
        _focus = _focus switch
        {
            FocusPane.Shell => FocusPane.YubiKeys,
            FocusPane.YubiKeys => FocusPane.Credentials,
            _ => FocusPane.Shell
        };
        _status = $"Focus: {_focus}";
    }

    private static bool TryKeyAvailable()
    {
        try
        {
            return Console.KeyAvailable;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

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

    private static Layout CreateLayout() =>
        new Layout("Root")
            .SplitRows(
                new Layout("Body")
                    .SplitColumns(
                        new Layout("Shell").Ratio(38),
                        new Layout("Devices").Ratio(24),
                        new Layout("Credentials").Ratio(38)),
                new Layout("Footer").Size(1));

    private void Render(Layout layout)
    {
        layout["Shell"].Update(BuildShellPanel());
        layout["Devices"].Update(BuildDevicePanel());
        layout["Credentials"].Update(BuildCredentialPanel());
        layout["Footer"].Update(BuildFooter());
    }

    private IRenderable BuildFooter()
    {
        if (_commandMode)
        {
            return new Markup($"[bold yellow]:[/] {Markup.Escape(_commandBuffer.ToString())}");
        }

        var content = new Markup(
            $"[grey]Status:[/] {Markup.Escape(_status)}   " +
            "[grey]Keys:[/] [yellow]Shift+Tab[/] focus [yellow]:[/] cmd [yellow]U/D[/] nav [yellow]R[/] ref [yellow]Q[/] quit");

        return content;
    }

    private IRenderable BuildShellPanel()
    {
        var visibleRows = Math.Max(1, Console.WindowHeight - 4);
        var lines = BuildShellPaneSnapshot(visibleRows);
        var content = new StringBuilder();

        if (lines.Count == 0)
        {
            content.Append("[grey]Starting shell...[/]");
        }
        else
        {
            for (var i = 0; i < lines.Count; i++)
            {
                var line = Markup.Escape(lines[i]);
                if (i == lines.Count - 1 && _focus == FocusPane.Shell)
                {
                    line += "[black on aqua] [/]";
                }

                content.Append(line);
                if (i < lines.Count - 1)
                {
                    content.AppendLine();
                }
            }
        }

        return new Panel(new Markup(content.ToString()))
            .Header(FocusedHeader("Shell", FocusPane.Shell))
            .Border(BoxBorder.Square)
            .Padding(0, 0)
            .BorderColor(BorderColor(FocusPane.Shell))
            .Expand();
    }

    private IReadOnlyList<string> BuildShellPaneSnapshot(int visibleRows)
    {
        var lines = _shell.Snapshot(visibleRows);
        if (lines.Count == 0)
        {
            return lines;
        }

        var emptyRows = Math.Max(0, visibleRows - lines.Count);
        if (emptyRows == 0)
        {
            return lines;
        }

        return Enumerable.Repeat(string.Empty, emptyRows).Concat(lines).ToList();
    }

    private IRenderable BuildDevicePanel()
    {
        var table = new Table().NoBorder().Expand();
        table.AddColumn(new TableColumn("[bold]YubiKeys[/]"));

        if (_inventory.Devices.Count == 0)
        {
            table.AddRow(new Markup("[grey]No YubiKeys detected[/]\n[dim]Insert a key to populate this column.[/]"));
        }
        else
        {
            for (var i = 0; i < _inventory.Devices.Count; i++)
            {
                var device = _inventory.Devices[i];
                var selected = i == _selectedDevice;
                var marker = selected ? "[bold aqua]>[/] " : "  ";
                var title = selected ? $"[bold aqua]{Markup.Escape(device.Name)}[/]" : Markup.Escape(device.Name);
                table.AddRow(new Markup($"{marker}{title}\n[grey]{Markup.Escape(CompactDeviceLine(device))}[/]"));
            }
        }

        return new Panel(table)
            .Header(FocusedHeader("YubiKeys", FocusPane.YubiKeys))
            .Border(BoxBorder.Square)
            .Padding(0, 0)
            .BorderColor(BorderColor(FocusPane.YubiKeys))
            .Expand();
    }

    private IRenderable BuildCredentialPanel()
    {
        var grid = new Grid().Expand();
        grid.AddColumn(new GridColumn().NoWrap());
        grid.AddRow(BuildDeviceSummary());
        grid.AddRow(BuildCredentialTable());
        grid.AddRow(BuildCredentialDetails());

        return new Panel(grid)
            .Header(FocusedHeader("Credentials", FocusPane.Credentials))
            .Border(BoxBorder.Square)
            .Padding(0, 0)
            .BorderColor(BorderColor(FocusPane.Credentials))
            .Expand();
    }

    private IRenderable BuildDeviceSummary()
    {
        var device = CurrentDevice();
        if (device is null)
        {
            return new Markup("[grey]Selected:[/] None   [grey]Mode:[/] Hardware credentials only");
        }

        var serial = device.DetailLines.FirstOrDefault(line => line.Label == "Serial")?.Value;
        var firmware = device.DetailLines.FirstOrDefault(line => line.Label == "Firmware")?.Value;
        var formFactor = device.DetailLines.FirstOrDefault(line => line.Label == "Form factor")?.Value;
        return new Markup(
            $"[grey]Key:[/] {Markup.Escape(Shorten(device.Name, 18))}   " +
            $"[grey]S/N:[/] {Markup.Escape(serial ?? "n/a")}   " +
            $"[grey]FW:[/] {Markup.Escape(firmware ?? "n/a")}   " +
            $"{Markup.Escape(Shorten(formFactor ?? "n/a", 18))}   " +
            $"[grey]Conn:[/] {Markup.Escape(CompactConnections(device.ConnectionSummary))}");
    }

    private IRenderable BuildCredentialTable()
    {
        var table = new Table().NoBorder().Expand();
        table.AddColumn("");
        table.AddColumn("Credential");

        for (var i = 0; i < _catalog.Credentials.Count; i++)
        {
            var credential = _catalog.Credentials[i];
            var selected = i == _selectedCredential;
            var name = selected
                ? $"[bold aqua]{Markup.Escape(Shorten(credential.DisplayName, 26))}[/]"
                : Markup.Escape(Shorten(credential.DisplayName, 26));
            var detail = $"[grey]{Markup.Escape(CompactKind(credential.Kind))} | {Markup.Escape(CompactSource(credential.Source))} | {Markup.Escape(Shorten(CompactStatus(credential.Status), 20))}[/]";

            table.AddRow(
                new Markup(selected ? "[bold aqua]>[/]" : " "),
                new Markup($"{name}\n{detail}"));
        }

        return table;
    }

    private IRenderable BuildCredentialDetails()
    {
        if (_catalog.Credentials.Count == 0)
        {
            return new Panel("[grey]No credentials loaded.[/]").Header("Details");
        }

        var credential = _catalog.Credentials[Math.Clamp(_selectedCredential, 0, _catalog.Credentials.Count - 1)];
        var rows = new Rows(
            new Markup($"[bold]{Markup.Escape(credential.DisplayName)}[/]  [grey]{Markup.Escape(credential.Id)}[/]"),
            new Markup($"[grey]Kind:[/] {Markup.Escape(credential.Kind)}   [grey]Source:[/] {Markup.Escape(credential.Source.ToString())}   [grey]Status:[/] {Markup.Escape(credential.Status)}"),
            BuildFacetTable(credential));

        return new Panel(rows).Header("Selected Credential").Border(BoxBorder.Square).Padding(0, 0);
    }

    private static Table BuildFacetTable(UniversalCredential credential)
    {
        var table = new Table().NoBorder().Expand();
        table.AddColumn("Facet");
        table.AddColumn("Name");
        table.AddColumn("Detail");

        foreach (var facet in credential.Facets)
        {
            table.AddRow(
                Markup.Escape(CompactKind(facet.Kind)),
                Markup.Escape(Shorten(facet.Name, 20)),
                Markup.Escape(Shorten(facet.Detail, 52)));
        }

        return table;
    }

    private static string CompactDeviceLine(DeviceSnapshot device)
    {
        var parts = new[] { device.Subtitle, device.ConnectionSummary }
            .Where(part => !string.IsNullOrWhiteSpace(part));
        return Shorten(string.Join(" | ", parts.Select(CompactConnections)), 34);
    }

    private static string Shorten(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        return value[..Math.Max(0, maxLength - 1)] + "…";
    }

    private static string CompactKind(string value) =>
        value switch
        {
            "FIDO/WebAuthn" => "FIDO",
            "Universal" => "Univ",
            _ => value
        };

    private static string CompactSource(CredentialSource source) =>
        source switch
        {
            CredentialSource.YubiKey => "Key",
            CredentialSource.Local => "Local",
            _ => "Demo"
        };

    private static string CompactConnections(string value) =>
        value
            .Replace("HidFido", "FIDO", StringComparison.Ordinal)
            .Replace("HidOtp", "OTP", StringComparison.Ordinal)
            .Replace("SmartCard", "Card", StringComparison.Ordinal)
            .Replace(", ", ",", StringComparison.Ordinal);

    private static string CompactStatus(string value)
    {
        if (value.Contains("Demo", StringComparison.OrdinalIgnoreCase))
        {
            return "Demo";
        }

        if (value.Contains("Unavailable", StringComparison.OrdinalIgnoreCase))
        {
            return "Unavailable";
        }

        if (value.Contains("Authenticator", StringComparison.OrdinalIgnoreCase))
        {
            return "Info";
        }

        return Shorten(value, 18);
    }

    private string FocusedHeader(string title, FocusPane pane) =>
        _focus == pane ? $"[bold aqua]* {title}[/]" : title;

    private Color BorderColor(FocusPane pane) =>
        _focus == pane ? Color.Aqua : pane switch
        {
            FocusPane.Shell => Color.Grey,
            FocusPane.YubiKeys => Color.Teal,
            _ => Color.SteelBlue
        };
}

internal enum FocusPane
{
    Shell,
    YubiKeys,
    Credentials
}

internal sealed class PtyShell : IDisposable
{
    private const int MaxScrollback = 1000;
    private readonly object _gate = new();
    private readonly List<string> _lines = [];
    private readonly StringBuilder _currentLine = new();
    private int _escapeState;
    private bool _lastWasCarriageReturn;
    private Process? _process;
    private StreamWriter? _input;
    private CancellationTokenSource? _readerShutdown;

    public bool IsRunning => _process is { HasExited: false };

    public string? StartupError { get; private set; }

    public void Start()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            StartupError = "PTY shell is only enabled on Unix-like systems.";
            AppendLine(StartupError);
            return;
        }

        var shell = Environment.GetEnvironmentVariable("SHELL");
        if (string.IsNullOrWhiteSpace(shell))
        {
            shell = "/bin/sh";
        }

        var scriptPath = File.Exists("/usr/bin/script") ? "/usr/bin/script" : "script";
        var startInfo = new ProcessStartInfo
        {
            FileName = scriptPath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory
        };

        startInfo.Environment["TERM"] = "xterm-256color";
        startInfo.ArgumentList.Add("-qfec");
        startInfo.ArgumentList.Add(shell);
        startInfo.ArgumentList.Add("/dev/null");

        try
        {
            _process = Process.Start(startInfo);
            if (_process is null)
            {
                StartupError = "Could not start shell PTY.";
                AppendLine(StartupError);
                return;
            }

            _input = _process.StandardInput;
            _input.AutoFlush = true;
            _readerShutdown = new CancellationTokenSource();
            _ = Task.Run(() => ReadLoopAsync(_process.StandardOutput, _readerShutdown.Token));
            _ = Task.Run(() => ReadLoopAsync(_process.StandardError, _readerShutdown.Token));
        }
        catch (Exception ex)
        {
            StartupError = $"Shell failed to start: {ex.GetType().Name}: {ex.Message}";
            AppendLine(StartupError);
        }
    }

    public void Send(ConsoleKeyInfo keyInfo)
    {
        if (_process is null || _process.HasExited || _input is null)
        {
            return;
        }

        var sequence = KeySequence(keyInfo);
        if (sequence.Length == 0)
        {
            return;
        }

        try
        {
            _input.Write(sequence);
        }
        catch (IOException)
        {
            AppendLine("Shell input stream closed.");
        }
    }

    public void SendText(string text)
    {
        if (_process is null || _process.HasExited || _input is null)
        {
            return;
        }

        try
        {
            _input.Write(text);
            if (!text.EndsWith('\r') && !text.EndsWith('\n'))
            {
                _input.Write('\r');
            }
        }
        catch (IOException)
        {
            AppendLine("Shell input stream closed.");
        }
    }

    public async Task<bool> WaitForTextAsync(string expected, TimeSpan timeout)
    {
        return await WaitForTextOccurrencesAsync(expected, minimumOccurrences: 1, timeout);
    }

    public async Task<bool> WaitForTextOccurrencesAsync(string expected, int minimumOccurrences, TimeSpan timeout)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        while (!timeoutCts.IsCancellationRequested)
        {
            if (CountSnapshotLinesContaining(expected) >= minimumOccurrences)
            {
                return true;
            }

            try
            {
                await Task.Delay(50, timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return CountSnapshotLinesContaining(expected) >= minimumOccurrences;
    }

    private int CountSnapshotLinesContaining(string expected)
    {
        return Snapshot(MaxScrollback).Count(line => line.Contains(expected, StringComparison.Ordinal));
    }

    public IReadOnlyList<string> Snapshot(int maxLines)
    {
        lock (_gate)
        {
            var allLines = _lines.ToList();
            allLines.Add(_currentLine.ToString());

            return allLines.TakeLast(Math.Max(1, maxLines)).ToList();
        }
    }

    public void Dispose()
    {
        _readerShutdown?.Cancel();
        try
        {
            _input?.WriteLine("exit");
        }
        catch
        {
            // Best-effort shell shutdown.
        }

        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Process may have exited between checks.
        }

        _process?.Dispose();
        _readerShutdown?.Dispose();
    }

    private async Task ReadLoopAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var buffer = new char[512];
        while (!cancellationToken.IsCancellationRequested)
        {
            int count;
            try
            {
                count = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (count == 0)
            {
                return;
            }

            Append(buffer.AsSpan(0, count));
        }
    }

    private void Append(ReadOnlySpan<char> text)
    {
        lock (_gate)
        {
            foreach (var ch in text)
            {
                if (_lastWasCarriageReturn && ch != '\n')
                {
                    _lastWasCarriageReturn = false;
                }

                if (_escapeState == 1)
                {
                    _escapeState = ch switch
                    {
                        '[' => 2,
                        ']' => 3,
                        _ => 0
                    };
                    continue;
                }

                if (_escapeState == 2)
                {
                    if (ch is >= '@' and <= '~')
                    {
                        _escapeState = 0;
                    }

                    continue;
                }

                if (_escapeState == 3)
                {
                    _escapeState = ch switch
                    {
                        '\u0007' => 0,
                        '\u001b' => 4,
                        _ => 3
                    };
                    continue;
                }

                if (_escapeState == 4)
                {
                    _escapeState = ch == '\\' ? 0 : 3;
                    continue;
                }

                switch (ch)
                {
                    case '\u001b':
                        _escapeState = 1;
                        break;
                    case '\u009b':
                        _escapeState = 2;
                        break;
                    case '\r':
                        CommitCurrentLine();
                        _lastWasCarriageReturn = true;
                        break;
                    case '\n':
                        if (_lastWasCarriageReturn)
                        {
                            _lastWasCarriageReturn = false;
                        }
                        else
                        {
                            CommitCurrentLine();
                        }

                        break;
                    case '\b':
                    case '\u007f':
                        if (_currentLine.Length > 0)
                        {
                            _currentLine.Length--;
                        }

                        break;
                    default:
                        if (!char.IsControl(ch) || ch == '\t')
                        {
                            _currentLine.Append(ch);
                        }

                        break;
                }
            }
        }
    }

    private void AppendLine(string line)
    {
        lock (_gate)
        {
            _currentLine.Clear();
            _lines.Add(line);
            TrimScrollback();
        }
    }

    private void CommitCurrentLine()
    {
        _lines.Add(_currentLine.ToString());
        _currentLine.Clear();
        TrimScrollback();
    }

    private void TrimScrollback()
    {
        if (_lines.Count > MaxScrollback)
        {
            _lines.RemoveRange(0, _lines.Count - MaxScrollback);
        }
    }

    private static string KeySequence(ConsoleKeyInfo keyInfo)
    {
        if (keyInfo.KeyChar is '\r' or '\n')
        {
            return "\r";
        }

        if (keyInfo.Modifiers.HasFlag(ConsoleModifiers.Control))
        {
            if (keyInfo.Key is >= ConsoleKey.A and <= ConsoleKey.Z)
            {
                return ((char)(keyInfo.Key - ConsoleKey.A + 1)).ToString();
            }

            return keyInfo.Key switch
            {
                ConsoleKey.Spacebar => "\0",
                ConsoleKey.Oem4 => "\u001b",
                ConsoleKey.Oem5 => "\u001c",
                ConsoleKey.Oem6 => "\u001d",
                ConsoleKey.Oem7 => "\u001f",
                _ => ""
            };
        }

        return keyInfo.Key switch
        {
            ConsoleKey.Enter => "\r",
            ConsoleKey.Backspace => "\u007f",
            ConsoleKey.Delete => "\u001b[3~",
            ConsoleKey.Tab => "\t",
            ConsoleKey.UpArrow => "\u001b[A",
            ConsoleKey.DownArrow => "\u001b[B",
            ConsoleKey.RightArrow => "\u001b[C",
            ConsoleKey.LeftArrow => "\u001b[D",
            ConsoleKey.Home => "\u001b[H",
            ConsoleKey.End => "\u001b[F",
            _ when !char.IsControl(keyInfo.KeyChar) => keyInfo.KeyChar.ToString(),
            _ => ""
        };
    }
}

internal sealed class YubiKeyInventory
{
    private readonly IFindYubiKeys _finder = FindYubiKeys.Create();
    private readonly Dictionary<string, DeviceSnapshot> _cache = new(StringComparer.Ordinal);

    public IReadOnlyList<DeviceSnapshot> Devices { get; private set; } = [];

    public async Task<IReadOnlyList<DeviceSnapshot>> RefreshAsync(bool forceHardwareRead, CancellationToken cancellationToken)
    {
        var keys = await _finder.FindAllAsync(ConnectionType.All, cancellationToken);
        var devices = new List<DeviceSnapshot>();

        foreach (var key in keys.OrderBy(k => k.DeviceId, StringComparer.Ordinal))
        {
            if (!forceHardwareRead && _cache.TryGetValue(key.DeviceId, out var cached))
            {
                devices.Add(cached with { Key = key });
                continue;
            }

            var snapshot = await DeviceSnapshotReader.ReadAsync(key, cancellationToken);
            devices.Add(snapshot);
            _cache[key.DeviceId] = snapshot;
        }

        Devices = devices;
        return Devices;
    }
}

internal static class DeviceSnapshotReader
{
    public static async Task<DeviceSnapshot> ReadAsync(IYubiKey key, CancellationToken cancellationToken)
    {
        var details = new List<LabeledValue>
        {
            new("Available", key.AvailableConnections.ToString())
        };

        var name = "YubiKey";
        var subtitle = key.DeviceId;

        try
        {
            var info = await YubiKitReflection.InvokeExtensionAsync(
                "Yubico.YubiKit.Management",
                "Yubico.YubiKit.Management.IYubiKeyExtensions",
                "GetDeviceInfoAsync",
                key,
                cancellationToken);

            if (info is not null)
            {
                var serial = YubiKitReflection.Property(info, "SerialNumber");
                var firmware = YubiKitReflection.Property(info, "FirmwareVersion");
                var formFactor = YubiKitReflection.Property(info, "FormFactor");
                var version = firmware?.ToString();

                name = serial is null ? "YubiKey" : $"YubiKey {serial}";
                subtitle = string.Join("  ", new[] { version, formFactor?.ToString() }.Where(v => !string.IsNullOrWhiteSpace(v)));
                details.Add(new("Serial", serial?.ToString() ?? "Unavailable"));
                details.Add(new("Firmware", version ?? "Unavailable"));
                details.Add(new("Form factor", formFactor?.ToString() ?? "Unavailable"));
                AddIfPresent(details, info, "IsFipsSeries", "FIPS");
                AddIfPresent(details, info, "IsSkySeries", "Security Key series");
            }
        }
        catch (Exception ex)
        {
            details.Add(new("Device info", $"{ex.GetType().Name}: {ex.Message}"));
        }

        return new DeviceSnapshot(
            Id: key.DeviceId,
            Name: name,
            Subtitle: string.IsNullOrWhiteSpace(subtitle) ? key.DeviceId : subtitle,
            ConnectionSummary: key.AvailableConnections.ToString(),
            DetailLines: details,
            Key: key);
    }

    private static void AddIfPresent(List<LabeledValue> details, object source, string propertyName, string label)
    {
        var value = YubiKitReflection.Property(source, propertyName);
        if (value is not null)
        {
            details.Add(new(label, value.ToString() ?? "Unavailable"));
        }
    }
}

internal sealed class CredentialCatalog
{
    private readonly List<UniversalCredential> _hardwareCredentials = [];
    private readonly List<UniversalCredential> _localWrappers = [];

    public List<UniversalCredential> Credentials =>
        _localWrappers.Concat(_hardwareCredentials).ToList();

    public void AddLocalWrapper(UniversalCredential credential) => _localWrappers.Insert(0, credential);

    public async Task RefreshHardwareCredentialsAsync(DeviceSnapshot? device, CancellationToken cancellationToken)
    {
        _hardwareCredentials.Clear();

        if (device is null)
        {
            return;
        }

        await AddOathCredentialsAsync(device, cancellationToken);
        await AddPivCredentialsAsync(device, cancellationToken);
        await AddFidoSummaryAsync(device, cancellationToken);
    }

    private async Task AddOathCredentialsAsync(DeviceSnapshot device, CancellationToken cancellationToken)
    {
        try
        {
            var credentials = await YubiKitReflection.InvokeExtensionAsync(
                "Yubico.YubiKit.Oath",
                "Yubico.YubiKit.Oath.IYubiKeyExtensions",
                "ListOathCredentialsAsync",
                device.Key,
                cancellationToken);

            foreach (var item in AsEnumerable(credentials))
            {
                var issuer = YubiKitReflection.Property(item, "Issuer")?.ToString();
                var name = YubiKitReflection.Property(item, "Name")?.ToString() ?? item.ToString() ?? "OATH credential";
                var period = YubiKitReflection.Property(item, "Period")?.ToString();
                var oathType = YubiKitReflection.Property(item, "OathType")?.ToString();
                var touch = YubiKitReflection.Property(item, "TouchRequired")?.ToString();
                var display = string.IsNullOrWhiteSpace(issuer) ? name : $"{issuer}:{name}";

                _hardwareCredentials.Add(new UniversalCredential(
                    Id: $"oath-{device.Id}-{display}".ToStableId(),
                    DisplayName: display,
                    Kind: "OATH",
                    Source: CredentialSource.YubiKey,
                    Status: "Discovered",
                    Created: DateTimeOffset.Now,
                    LastSeen: DateTimeOffset.Now,
                    Facets:
                    [
                        new("OATH", display, $"Type {oathType ?? "unknown"}, period {period ?? "unknown"}, touch {touch ?? "unknown"}"),
                        new("Device", device.Name, device.ConnectionSummary)
                    ]));
            }
        }
        catch (Exception ex)
        {
            _hardwareCredentials.Add(HardwareStatus(device, "OATH", $"Unavailable: {ex.GetType().Name}: {ex.Message}"));
        }
    }

    private async Task AddPivCredentialsAsync(DeviceSnapshot device, CancellationToken cancellationToken)
    {
        object? session = null;
        try
        {
            session = await YubiKitReflection.InvokeExtensionAsync(
                "Yubico.YubiKit.Piv",
                "Yubico.YubiKit.Piv.IYubiKeyExtensions",
                "CreatePivSessionAsync",
                device.Key,
                cancellationToken,
                null,
                null);

            var slotType = Type.GetType("Yubico.YubiKit.Piv.PivSlot, Yubico.YubiKit.Piv", throwOnError: true)!;
            foreach (var slot in Enum.GetValues(slotType).Cast<object>().Where(IsInterestingPivSlot))
            {
                var slotName = slot.ToString() ?? "PIV slot";
                object? certificate = null;
                object? metadata = null;

                try
                {
                    certificate = await YubiKitReflection.InvokeInstanceAsync(session!, "GetCertificateAsync", cancellationToken, slot);
                }
                catch
                {
                    // Empty slots and access restrictions are expected in a dashboard view.
                }

                try
                {
                    metadata = await YubiKitReflection.InvokeInstanceAsync(session!, "GetSlotMetadataAsync", cancellationToken, slot);
                }
                catch
                {
                    // Older firmware or empty slots may not return metadata.
                }

                if (certificate is null && metadata is null)
                {
                    continue;
                }

                var subject = YubiKitReflection.Property(certificate, "Subject")?.ToString();
                var thumbprint = YubiKitReflection.Property(certificate, "Thumbprint")?.ToString();
                var algorithm = YubiKitReflection.Property(metadata, "Algorithm")?.ToString();
                var pinPolicy = YubiKitReflection.Property(metadata, "PinPolicy")?.ToString();
                var touchPolicy = YubiKitReflection.Property(metadata, "TouchPolicy")?.ToString();
                var title = string.IsNullOrWhiteSpace(subject) ? $"PIV {slotName}" : subject;

                _hardwareCredentials.Add(new UniversalCredential(
                    Id: $"piv-{device.Id}-{slotName}".ToStableId(),
                    DisplayName: title,
                    Kind: "PIV",
                    Source: CredentialSource.YubiKey,
                    Status: certificate is null ? "Key metadata" : "Certificate present",
                    Created: DateTimeOffset.Now,
                    LastSeen: DateTimeOffset.Now,
                    Facets:
                    [
                        new("PIV", slotName, $"Algorithm {algorithm ?? "unknown"}, PIN {pinPolicy ?? "unknown"}, touch {touchPolicy ?? "unknown"}"),
                        new("Certificate", subject ?? "No readable certificate subject", thumbprint ?? "No thumbprint"),
                        new("Device", device.Name, device.ConnectionSummary)
                    ]));
            }
        }
        catch (Exception ex)
        {
            _hardwareCredentials.Add(HardwareStatus(device, "PIV", $"Unavailable: {ex.GetType().Name}: {ex.Message}"));
        }
        finally
        {
            await YubiKitReflection.DisposeIfNeededAsync(session);
        }
    }

    private async Task AddFidoSummaryAsync(DeviceSnapshot device, CancellationToken cancellationToken)
    {
        try
        {
            var info = await YubiKitReflection.InvokeExtensionAsync(
                "Yubico.YubiKit.Fido2",
                "Yubico.YubiKit.Fido2.IYubiKeyExtensions",
                "GetFidoInfoAsync",
                device.Key,
                cancellationToken);

            var versions = YubiKitReflection.JoinEnumerable(YubiKitReflection.Property(info, "Versions"));
            var transports = YubiKitReflection.JoinEnumerable(YubiKitReflection.Property(info, "Transports"));
            var remaining = YubiKitReflection.Property(info, "RemainingDiscoverableCredentials")?.ToString();
            var maxList = YubiKitReflection.Property(info, "MaxCredentialCountInList")?.ToString();

            _hardwareCredentials.Add(new UniversalCredential(
                Id: $"fido-{device.Id}".ToStableId(),
                DisplayName: "FIDO/WebAuthn authenticator",
                Kind: "FIDO/WebAuthn",
                Source: CredentialSource.YubiKey,
                Status: "Authenticator info",
                Created: DateTimeOffset.Now,
                LastSeen: DateTimeOffset.Now,
                Facets:
                [
                    new("FIDO2", "Versions", versions),
                    new("WebAuthn", "Discoverable credential store", $"Remaining {remaining ?? "unknown"}, max list {maxList ?? "unknown"}"),
                    new("Transport", "Available", transports),
                    new("Device", device.Name, device.ConnectionSummary)
                ]));
        }
        catch (Exception ex)
        {
            _hardwareCredentials.Add(HardwareStatus(device, "FIDO/WebAuthn", $"Unavailable: {ex.GetType().Name}: {ex.Message}"));
        }
    }

    private static UniversalCredential HardwareStatus(DeviceSnapshot device, string kind, string status) =>
        new(
            Id: $"status-{kind}-{device.Id}".ToStableId(),
            DisplayName: $"{kind} status",
            Kind: kind,
            Source: CredentialSource.YubiKey,
            Status: status,
            Created: DateTimeOffset.Now,
            LastSeen: DateTimeOffset.Now,
            Facets: [new(kind, "Read-only probe", status), new("Device", device.Name, device.ConnectionSummary)]);

    private static IEnumerable<object> AsEnumerable(object? value)
    {
        if (value is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                if (item is not null)
                {
                    yield return item;
                }
            }
        }
    }

    private static bool IsInterestingPivSlot(object value)
    {
        var name = value.ToString() ?? "";
        return name.Contains("Authentication", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Signature", StringComparison.OrdinalIgnoreCase)
            || name.Contains("KeyManagement", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Card", StringComparison.OrdinalIgnoreCase)
            || name is "Authentication" or "Signature" or "KeyManagement" or "CardAuthentication"
            || name is "Slot9A" or "Slot9C" or "Slot9D" or "Slot9E";
    }
}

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

internal static class YubiKitReflection
{
    public static async Task<object?> InvokeExtensionAsync(
        string assemblyName,
        string typeName,
        string methodName,
        IYubiKey key,
        CancellationToken cancellationToken,
        params object?[] leadingArguments)
    {
        var type = Assembly.Load(assemblyName).GetType(typeName, throwOnError: true)!;
        var arguments = new object?[1 + leadingArguments.Length + 1];
        arguments[0] = key;
        Array.Copy(leadingArguments, 0, arguments, 1, leadingArguments.Length);
        arguments[^1] = cancellationToken;

        var method = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == methodName)
            .First(m => ParametersFit(m.GetParameters(), arguments));

        return await AwaitResultAsync(method.Invoke(null, arguments));
    }

    public static async Task<object?> InvokeInstanceAsync(object instance, string methodName, CancellationToken cancellationToken, params object?[] leadingArguments)
    {
        var arguments = new object?[leadingArguments.Length + 1];
        Array.Copy(leadingArguments, 0, arguments, 0, leadingArguments.Length);
        arguments[^1] = cancellationToken;

        var method = instance.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == methodName)
            .First(m => ParametersFit(m.GetParameters(), arguments));

        return await AwaitResultAsync(method.Invoke(instance, arguments));
    }

    public static object? Property(object? source, string propertyName) =>
        source?.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance)?.GetValue(source);

    public static string JoinEnumerable(object? source)
    {
        if (source is null)
        {
            return "Unavailable";
        }

        if (source is string text)
        {
            return text;
        }

        if (source is IEnumerable enumerable)
        {
            return string.Join(", ", enumerable.Cast<object>().Select(v => v.ToString()).Where(v => !string.IsNullOrWhiteSpace(v)));
        }

        return source.ToString() ?? "Unavailable";
    }

    public static async Task DisposeIfNeededAsync(object? instance)
    {
        switch (instance)
        {
            case null:
                return;
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync();
                return;
            case IDisposable disposable:
                disposable.Dispose();
                return;
        }
    }

    private static bool ParametersFit(ParameterInfo[] parameters, object?[] arguments)
    {
        if (parameters.Length != arguments.Length)
        {
            return false;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            if (arguments[i] is null)
            {
                continue;
            }

            if (!parameters[i].ParameterType.IsInstanceOfType(arguments[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<object?> AwaitResultAsync(object? value)
    {
        if (value is not Task task)
        {
            return value;
        }

        await task.ConfigureAwait(false);
        var resultProperty = task.GetType().GetProperty("Result", BindingFlags.Public | BindingFlags.Instance);
        return resultProperty?.GetValue(task);
    }
}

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

internal sealed record DeviceSnapshot(
    string Id,
    string Name,
    string Subtitle,
    string ConnectionSummary,
    IReadOnlyList<LabeledValue> DetailLines,
    IYubiKey Key);

internal sealed record LabeledValue(string Label, string Value);

internal sealed record UniversalCredential(
    string Id,
    string DisplayName,
    string Kind,
    CredentialSource Source,
    string Status,
    DateTimeOffset Created,
    DateTimeOffset LastSeen,
    IReadOnlyList<CredentialFacet> Facets);

internal sealed record CredentialFacet(string Kind, string Name, string Detail);

internal enum CredentialSource
{
    Demo,
    YubiKey,
    Local
}
