# MicType

Local, private dictation for Windows. Press **Win + H**, speak, done.

Everything runs on your machine — Whisper for speech recognition, optionally a local
Ollama model for cleanup. Nothing ever leaves your PC.

## Install

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

Installs to `%LOCALAPPDATA%\MicType`, adds a Start-menu entry and an uninstaller,
and starts with Windows.

## Use

| Key | Action |
| --- | --- |
| <kbd>Win</kbd> + <kbd>H</kbd> | start dictation · press again to finish |
| <kbd>Esc</kbd> | finish |
| × on the pill | cancel and discard |

The text is inserted into the field you had focused. If nothing editable was
focused, it is kept in **History** (tray icon → Open MicType).

## Notes

- The first run downloads a Whisper model; the size depends on the
  *Recognition accuracy* setting in the dashboard.
- All settings (accuracy, writing style, microphone, auto-finish) save automatically.
- MicType runs unelevated, so Windows blocks it from typing into admin windows.

Run from source: `dotnet run --project MicType.csproj` · Internals: [DEV.md](DEV.md)
