using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace YubiKeyCredentialManager;

internal sealed partial class DashboardApp
{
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
