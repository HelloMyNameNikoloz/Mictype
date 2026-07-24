# MicType

Local, private dictation for Windows. Press **Win + H**, speak, done.

Everything runs on your machine — Whisper for speech recognition, optionally a local
Ollama model for cleanup. Nothing ever leaves your PC.

Spoken language is detected automatically for each dictation; German, English,
and other Whisper-supported languages are transcribed in the language spoken.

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

The complete live transcript wraps below the pill header and grows upward while
you speak. At finish, text is inserted into the currently focused field. If no
editable field is detected, the result is placed in the clipboard and kept in
**History** (tray icon → Open MicType).

## Notes

- The first run downloads a Whisper model; the size depends on the
  *Recognition accuracy* setting in the dashboard.
- All settings (accuracy, writing style, microphone, auto-finish) save automatically.
- MicType runs unelevated, so Windows blocks it from typing into admin windows.

Run from source: `dotnet run --project MicType.csproj` · Internals: [DEV.md](DEV.md)
