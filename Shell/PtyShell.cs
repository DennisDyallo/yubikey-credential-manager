using System.Diagnostics;
using System.Text;

namespace YubiKeyCredentialManager;

internal sealed class PtyShell : IDisposable
{
    private const int MaxScrollback = 1000;
    private readonly object _gate = new();
    private readonly List<string> _lines = [];
    private readonly StringBuilder _currentLine = new();
    private readonly StringBuilder _escapeBuffer = new();
    private int _escapeState;
    private int _cursorColumn;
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
            allLines.Add(VisibleLine(_currentLine));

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
                        '[' => StartCsiEscape(),
                        ']' => 3,
                        _ => 0
                    };
                    continue;
                }

                if (_escapeState == 2)
                {
                    if (ch is >= '@' and <= '~')
                    {
                        HandleCsiEscape(ch, _escapeBuffer.ToString());
                        _escapeState = 0;
                        _escapeBuffer.Clear();
                    }
                    else
                    {
                        _escapeBuffer.Append(ch);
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
                        _escapeState = StartCsiEscape();
                        break;
                    case '\r':
                        _cursorColumn = 0;
                        _lastWasCarriageReturn = true;
                        break;
                    case '\n':
                        CommitCurrentLine();
                        _lastWasCarriageReturn = false;
                        break;
                    case '\b':
                    case '\u007f':
                        if (_cursorColumn > 0)
                        {
                            _cursorColumn--;
                        }

                        break;
                    default:
                        if (!char.IsControl(ch) || ch == '\t')
                        {
                            WriteAtCursor(ch);
                        }

                        break;
                }
            }
        }
    }

    private int StartCsiEscape()
    {
        _escapeBuffer.Clear();
        return 2;
    }

    private void HandleCsiEscape(char finalChar, string parameters)
    {
        switch (finalChar)
        {
            case 'K':
                ClearLine(ParseFirstParameter(parameters, defaultValue: 0));
                break;
            case 'G':
                _cursorColumn = Math.Max(0, ParseFirstParameter(parameters, defaultValue: 1) - 1);
                break;
            case 'C':
                _cursorColumn += Math.Max(1, ParseFirstParameter(parameters, defaultValue: 1));
                break;
            case 'D':
                _cursorColumn = Math.Max(0, _cursorColumn - Math.Max(1, ParseFirstParameter(parameters, defaultValue: 1)));
                break;
        }
    }

    private static int ParseFirstParameter(string parameters, int defaultValue)
    {
        if (string.IsNullOrWhiteSpace(parameters))
        {
            return defaultValue;
        }

        var first = parameters.Split(';', 2)[0].TrimStart('?');
        return int.TryParse(first, out var value) ? value : defaultValue;
    }

    private void ClearLine(int mode)
    {
        switch (mode)
        {
            case 1:
                if (_cursorColumn > 0)
                {
                    var count = Math.Min(_cursorColumn, _currentLine.Length);
                    _currentLine.Remove(0, count);
                    _cursorColumn = 0;
                }

                break;
            case 2:
                _currentLine.Clear();
                _cursorColumn = 0;
                break;
            default:
                if (_cursorColumn < _currentLine.Length)
                {
                    _currentLine.Length = _cursorColumn;
                }

                break;
        }
    }

    private void WriteAtCursor(char ch)
    {
        if (ch == '\t')
        {
            var spaces = 4 - (_cursorColumn % 4);
            for (var i = 0; i < spaces; i++)
            {
                WriteAtCursor(' ');
            }

            return;
        }

        while (_currentLine.Length < _cursorColumn)
        {
            _currentLine.Append(' ');
        }

        if (_cursorColumn == _currentLine.Length)
        {
            _currentLine.Append(ch);
        }
        else
        {
            _currentLine[_cursorColumn] = ch;
        }

        _cursorColumn++;
    }

    private void AppendLine(string line)
    {
        lock (_gate)
        {
            _currentLine.Clear();
            _cursorColumn = 0;
            _lines.Add(line);
            TrimScrollback();
        }
    }

    private void CommitCurrentLine()
    {
        _lines.Add(VisibleLine(_currentLine));
        _currentLine.Clear();
        _cursorColumn = 0;
        TrimScrollback();
    }

    private static string VisibleLine(StringBuilder line) =>
        line.ToString().TrimEnd();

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

