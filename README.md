# MicType

Local Windows smart dictation that replaces `Win+H` while enabled.

## What it does

- Lives in the Windows notification area and starts at sign-in.
- Press `Win+H` to begin and `Escape` to finish.
- Shows live Whisper text in a floating pill.
- Can optionally use local `gpt-oss:20b` through Ollama for cleanup; it is disabled by default.
- Pastes into the text field that was focused when dictation began.
- Keeps persistent history when no field was selected or insertion fails.
- Provides **Literal** (default), Clean, Polish, and Smart rewrite modes.

## Run from source

```powershell
dotnet run --project MicType.csproj
```

The first launch downloads the free `small.en` Whisper model to `%LOCALAPPDATA%\MicType\models`.

## Install for this user

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

This publishes a self-contained build into `%LOCALAPPDATA%\MicType\app`, launches it, and lets MicType register itself under the current user's Windows startup key.

It also creates a Start-menu entry and registers MicType under Windows **Installed apps** with an uninstaller. Launching MicType from Start opens the dashboard even when the tray process is already running.

The dashboard uses pane-based navigation and grouped, automatically saved settings. There is no separate Apply step: toggles, writing mode, microphone, and silence timing persist shortly after they change.

## Controls

- `Win+H`: start dictation
- `Escape`: finish and insert the current dictation
- Tray icon double-click or **Open MicType**: open the dashboard
- Tray menu: enable/disable, independently toggle Ollama, select rewrite mode, startup, exit
- `Keep Ollama warm`: faster Polish/Smart responses; turn it off to release the large model after each use

Literal mode or disabling `Use Ollama refinement` bypasses the language model completely. The Whisper transcript is inserted as soon as transcription finishes.

Silence-based automatic finishing is optional and disabled by default, so pauses for thinking do not interrupt a dictation.

To insert an older entry somewhere else, focus the destination field, press `Win+H`, and choose the entry from the pill's history dropdown. MicType cancels the new recording and inserts that saved entry.

MicType deliberately runs without administrator privileges. Windows prevents a normal process from pasting into an elevated application.
