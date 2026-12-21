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

## Privacy

Visible window only. No stealth, no hidden mode, and it sends no data
anywhere. Everything stays on the PC.

## Build

GitHub Actions compiles `Program.cs` with the Windows C# compiler and
publishes `RezaPcBridge.exe` as an artifact and, on a version tag, as a
Release asset.
