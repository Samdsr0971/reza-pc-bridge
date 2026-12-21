# Reza PC Bridge

A small local Windows app by Samdsr0971 for checking his own PC.
One EXE, double-click, nothing else to install (uses the .NET Framework
that already ships with Windows 11).

## What it shows

- CPU model, usage and temperature when the PC reports it
- RAM used / total
- GPU name, disk free space, local network IP
- Top processes by memory
- Screenshot button (saves a PNG on the Desktop)
- File / folder info picker
- Run a command you type yourself and see the output
- Export Report (plain text file)
- Optional "Start with Windows" toggle, off by default
- Log panel + `Reza-PC-Bridge.log` on Desktop: connect/disconnect, requests, commands, errors with timestamps; Open Log File button
- Connect button (v1.1.1): listener binds all interfaces (http://+:8765/), shows the Tailscale IP (100.x) when present else LAN IP:8765 and a one-time code; local HTTP only while connected, token required for /status, /report, /screenshot; /command only if "Allow Commands" is checked (off by default). Disconnect stops it and invalidates the code.

## Privacy

Visible window only. No stealth, no hidden mode. Nothing listens until
Reza presses Connect; then only requests with the shown code are answered
on the local network. Disconnect stops the listener.

## Build

GitHub Actions compiles `Program.cs` with the Windows C# compiler and
publishes `RezaPcBridge.exe` as an artifact and, on a version tag, as a
Release asset.
