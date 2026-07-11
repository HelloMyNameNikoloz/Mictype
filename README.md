# MicType

Local Windows smart dictation that replaces `Win+H` while enabled.

## What it does

- Lives in the Windows notification area and starts at sign-in.
- Press `Win+H` to begin; press it again or pause to finish.
- Shows live Whisper text in a floating pill.
- Uses local `gpt-oss:20b` through Ollama for optional cleanup.
- Pastes into the text field that was focused when dictation began.
- Keeps persistent history when no field was selected or insertion fails.
- Provides Literal, Clean, **Polish** (default), and Smart rewrite modes.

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

## Controls

- `Win+H`: start/finish dictation
- Tray icon double-click: show recent history
- Tray menu: enable/disable, select rewrite mode, startup, exit
- `Keep Ollama warm`: faster Polish/Smart responses; turn it off to release the large model after each use

To insert an older entry somewhere else, focus the destination field, press `Win+H`, and choose the entry from the pill's history dropdown. MicType cancels the new recording and inserts that saved entry.

MicType deliberately runs without administrator privileges. Windows prevents a normal process from pasting into an elevated application.
