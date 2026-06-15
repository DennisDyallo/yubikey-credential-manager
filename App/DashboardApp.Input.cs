namespace YubiKeyCredentialManager;

internal sealed partial class DashboardApp
{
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
}
