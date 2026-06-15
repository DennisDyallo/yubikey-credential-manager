# DEMO PROJECT - NOT YUBICO SOFTWARE

> [!WARNING]
> This is a **DEMO project** created by an enthusiast.
>
> It is not endorsed by, affiliated with, sponsored by, or supported by Yubico in any way.
>
> Do not treat this repository as production security software.

# YubiKey Credential Manager

YubiKey Credential Manager is a Spectre.Console terminal UI for exploring YubiKey device discovery and credential workflows with the YubiKit 2.0 preview packages.

The app presents a unified dashboard for:

- discovering attached YubiKey devices
- viewing normalized device and credential information
- creating OATH credentials
- generating PIV keys
- creating FIDO/WebAuthn resident credentials
- exercising an embedded Unix shell pane for command-mode and PTY behavior

## Requirements

- .NET 10 SDK
- Unix-like shell environment for embedded PTY mode
- YubiKey hardware
- YubiKit 2.0 preview packages

Hardware behavior depends on the specific YubiKey model, firmware, enabled applications, transport, PIN state, management key state, and applet configuration.

## Quick Start

Run the TUI:

```sh
dotnet run
```

Render once and exit:

```sh
dotnet run -- --once
```

Run a command after startup:

```sh
dotnet run -- --cmd "refresh"
```

Run shell smoke diagnostics:

```sh
dotnet run -- --smoke-shell "echo codex-ok" --expect codex-ok
dotnet run -- --smoke-shell "pwd" --expect "$(basename "$PWD")"
```

## Command Mode

Press `:` in the TUI to enter command mode. Common commands include:

```text
refresh
help
oath create <issuer> <name> <base32secret>
piv generate <9a|9c|9d|9e>
fido create <rp-id> <user> <pin>
```

See [COMMANDS.md](COMMANDS.md) for the full key and command reference.

## Tests

Run the dependency-free regression suite:

```sh
dotnet run --project Tests/YubiKeyCredentialManager.Tests.csproj
```

The suite includes unit checks for command-line parsing and Base32 decoding plus integration smoke checks for the embedded shell.

## SDK Notes

This project intentionally targets YubiKit 2.0 preview packages. Preview APIs can change before a stable release, including names, signatures, namespaces, object shapes, and behavior.

See [YUBIKIT_SDK_UX.md](YUBIKIT_SDK_UX.md) for notes from building this demo against the preview SDK.
