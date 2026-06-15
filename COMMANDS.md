# TUI Keys And Commands

This document lists the available shorthand keys, command-mode commands, and useful examples for the YubiKey Universal Credential Manager TUI.

## Startup Flags

Run the app normally:

```sh
dotnet run
```

Render once and exit:

```sh
dotnet run -- --once
```

Run one TUI command after startup:

```sh
dotnet run -- --cmd "refresh"
```

Run hidden shell smoke diagnostics:

```sh
dotnet run -- --smoke-shell "echo codex-ok" --expect codex-ok
dotnet run -- --smoke-shell "pwd" --expect "$(basename "$PWD")" --timeout-ms 5000
```

## Global Keys

| Key | Action |
| --- | --- |
| `Shift+Tab` | Cycle focus: Shell -> YubiKeys -> Credentials -> Shell |
| `:` | Enter command mode |
| `Q` | Quit when focus is not on the shell |
| `Esc` | Quit when focus is not on the shell |
| `R` | Refresh hardware and credential data when focus is not on the shell |

When the shell pane has focus, most keys are sent directly to the embedded Unix shell. This includes normal text input, `Enter`, `Backspace`, `Delete`, arrow keys, `Home`, `End`, `Tab`, and common `Ctrl+<key>` combinations.

## Navigation Keys

| Focus | Key | Action |
| --- | --- | --- |
| YubiKeys | `Up` / `Down` | Select previous or next YubiKey |
| YubiKeys | `Left` / `Right` | Select previous or next YubiKey |
| Credentials | `Up` / `Down` | Select previous or next credential |

## Action Keys

| Key | Action |
| --- | --- |
| `C` | Create an in-memory local wrapper for the selected credential |

`C` only works when focus is not on the shell. If the shell has focus, `C` is typed into the shell.

## Command Mode

Press `:` to enter command mode. The footer changes to a command prompt.

| Key | Action |
| --- | --- |
| `Enter` | Run the command |
| `Esc` | Cancel command mode |
| `Backspace` | Delete one typed command character |

## Command Mode Commands

Refresh hardware and credential data:

```text
refresh
r
```

Show the built-in command summary in the status footer:

```text
help
```

Create an OATH credential:

```text
oath create <issuer> <name> <base32secret>
```

Example:

```text
oath create GitHub alice JBSWY3DPEHPK3PXP
```

Generate a PIV key:

```text
piv generate <9a|9c|9d|9e>
```

Examples:

```text
piv generate 9a
piv generate auth
piv generate signature
```

Create a FIDO/WebAuthn resident credential:

```text
fido create <rp-id> <user> <pin>
```

Example:

```text
fido create example.com alice 123456
```

## Shell Pane Examples

With the shell pane focused, commands go to the embedded Unix shell:

```sh
pwd
ls
echo hello
```

Shell editing should behave like normal line editing for typical commands:

```text
Type: hellX
Press: Backspace
Type: o
Result: hello
```
