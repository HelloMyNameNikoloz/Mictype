# MicType — Developer Internals

![.NET](https://img.shields.io/badge/.NET-10.0--windows-512BD4?logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/UI-WPF%20%2B%20WinForms%20tray-0078D4)
![Whisper.net](https://img.shields.io/badge/ASR-Whisper.net%201.9.1%20(CUDA%2012)-FF6F00)
![NAudio](https://img.shields.io/badge/Audio-NAudio%202.3-6DB33F)
![Ollama](https://img.shields.io/badge/Rewrite-Ollama%20(optional)-000000)

> Everything below describes the code as it is, file by file. If a section
> contradicts the source, the source wins — then fix the section.

## Table of contents

- [Architecture](#architecture)
- [The dictation lifecycle](#the-dictation-lifecycle)
- [Keyboard hook](#keyboard-hook)
- [Audio pipeline](#audio-pipeline)
- [Incremental chunked transcription](#incremental-chunked-transcription)
- [Whisper backend](#whisper-backend)
- [Ollama refinement](#ollama-refinement)
- [Text insertion](#text-insertion)
- [Pill window](#pill-window)
- [Threading model](#threading-model)
- [Persistence](#persistence)
- [Single instance & IPC](#single-instance--ipc)
- [Install / uninstall](#install--uninstall)
- [Invariants](#invariants)

---

## Architecture

```mermaid
graph LR
    subgraph Input
        KH[KeyboardHook<br/><i>own thread, WH_KEYBOARD_LL</i>]
        AR[AudioRecorder<br/><i>NAudio WaveInEvent</i>]
    end
    subgraph Core
        AC[AppController<br/><i>state machine, UI thread</i>]
        WS[WhisperService<br/><i>ggml model, GPU</i>]
        OS[OllamaService<br/><i>HTTP 127.0.0.1:11434</i>]
        TI[TextInsertionService<br/><i>UIA + clipboard + SendInput</i>]
    end
    subgraph UI
        PW[PillWindow<br/><i>floating capsule</i>]
        DW[DashboardWindow]
        TRAY[NotifyIcon tray]
    end
    ST[(AppStorage<br/>%LOCALAPPDATA%\MicType)]

    KH -- "WinHPressed / EscapePressed" --> AC
    AR -- "PCM + RMS levels" --> AC
    AC --> WS
    AC --> OS
    AC --> TI
    AC --> PW
    AC --> DW
    AC --> TRAY
    AC <--> ST
    WS <--> ST
```

| File | Role |
| --- | --- |
| [App.xaml.cs](App.xaml.cs) | Startup, single-instance gate, global exception guards |
| [AppController.cs](AppController.cs) | Owns every service; the only place with state transitions |
| [Models.cs](Models.cs) | `AppSettings`, `HistoryEntry`, `RewriteMode`, `WhisperModel`, `TargetContext` |
| [Services/KeyboardHook.cs](Services/KeyboardHook.cs) | Global `WH_KEYBOARD_LL` hook on a dedicated thread |
| [Services/AudioRecorder.cs](Services/AudioRecorder.cs) | 16 kHz mono capture, RMS metering, chunk cutting |
| [Services/WhisperService.cs](Services/WhisperService.cs) | Model download/load/hot-swap, transcription |
| [Services/OllamaService.cs](Services/OllamaService.cs) | Optional rewrite through a local LLM |
| [Services/TextInsertionService.cs](Services/TextInsertionService.cs) | Focus capture, editability probe, paste |
| [Services/AppStorage.cs](Services/AppStorage.cs) | JSON settings/history, log file |
| [Services/StartupService.cs](Services/StartupService.cs) | `HKCU\...\Run` registration |
| [Services/NativeMethods.cs](Services/NativeMethods.cs) | All P/Invoke surface |
| [UI/PillWindow.xaml](UI/PillWindow.xaml) | The floating capsule |
| [UI/DashboardWindow.xaml](UI/DashboardWindow.xaml) | Settings + history UI |

## The dictation lifecycle

Hotkey semantics: **Win+H starts · Win+H or Esc finishes · × cancels.**

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Recording : Win+H
    Recording --> Recording : partial tick (1.4 s)
    Recording --> Processing : Win+H / Esc / silence
    Recording --> Idle : × (cancel, discard audio)
    Processing --> Idle : inserted / saved / error
    note right of Processing
        Win+H here re-shows the pill
        instead of being swallowed
    end note
```

```mermaid
sequenceDiagram
    participant U as User
    participant KH as KeyboardHook (hook thread)
    participant AC as AppController (UI thread)
    participant AR as AudioRecorder
    participant WS as WhisperService
    participant TI as TextInsertion

    U->>KH: Win+H down
    KH->>KH: swallow H, inject mask key (0xFF ↓↑)
    KH-->>AC: WinHPressed (BeginInvoke)
    AC->>TI: CaptureTarget() — hwnd + UIA editability
    AC->>AR: Start()
    loop every 1.4 s
        AC->>AR: TryTakeChunkWav(20 s, 45 s)
        AC->>WS: chunk → beam search, appended to committed text
        AC->>WS: tail → greedy (skipIfBusy) for live preview
    end
    U->>KH: Win+H or Esc
    KH-->>AC: StopDictationAsync
    AC->>AR: Stop() → remaining tail
    AC->>TI: Capture currently focused field
    AC->>WS: await chunk chain, transcribe tail (beam)
    AC->>TI: DeliverAsync(committed + tail)
    TI-->>U: Ctrl+V into the finish-time field, or clipboard fallback
```

## Keyboard hook

`WH_KEYBOARD_LL` installed via `SetWindowsHookEx`. Three hard-won details:

1. **Dedicated thread.** The hook lives on its own STA thread running
   `Dispatcher.Run()` ([KeyboardHook.cs](Services/KeyboardHook.cs)). LL hook
   callbacks are delivered to the *installing* thread's message loop; on the UI
   thread, any WPF stall would delay every keystroke system-wide until Windows
   silently unhooks us after repeated timeouts[^timeout]. Symptom before the
   fix: "Win+H randomly stops working until restart."

2. **Start-menu masking.** Swallowing the `H` means the shell sees
   Win↓ … Win↑ with nothing in between → opens Start. The fix injects a
   **down+up pair of VK `0xFF`** (an unassigned VK) while Win is still held.
   A lone key-*up* is not enough — the shell's check is "was any key *pressed*
   during the Win hold".

3. **`INPUT` must be 40 bytes.** The original struct declared only the
   keyboard member of the union, marshaling to 32 bytes. `SendInput` validates
   `cbSize` exactly and rejects the whole call with `ERROR_INVALID_PARAMETER`
   **without throwing** — the mask key *and* the Ctrl+V paste were silently
   no-ops. The union now includes the (larger) `MOUSEINPUT` member
   ([NativeMethods.cs](Services/NativeMethods.cs)).

Key handling matrix:

| Event | Condition | Action |
| --- | --- | --- |
| `H` ↓ | Win held, enabled, first press | swallow, mask, raise `WinHPressed` |
| `H` ↓ | Win held, repeat (autorepeat) | swallow only |
| `H` ↓ | no Win | clear stale swallow flag, pass through |
| `H` ↑ | swallow pending | swallow once, clear flag |
| `Esc` ↓ | `CaptureEscape` (recording) | swallow, raise `EscapePressed` |
| `Win` ↓/↑ | always | tracked, passed through |

> [!NOTE]
> LL hooks in an unelevated process are not called while an elevated window has
> focus (UIPI). Win+H over an admin window falls through to Windows voice
> typing — by design; MicType intentionally runs `asInvoker`.

## Audio pipeline

`WaveInEvent` — 16 kHz · 16-bit · mono (Whisper's native format), 80 ms buffers × 3.

The persisted WaveIn index is never trusted on its own: explicit choices are
resolved again by product name before every recording, and `-1` uses Windows'
current default-input mapper. If opening the preferred input fails, recording
falls back to the Windows default and then another available input. This keeps
USB/Bluetooth reconnects, docking changes, and reordered device indices from
turning Win+H into `BadDeviceId`.

Per buffer ([AudioRecorder.cs](Services/AudioRecorder.cs)):

- Bytes appended to `_pcm` under a lock (`_pcm` holds only **un-chunked** audio).
- RMS over the int16 samples: $\text{rms} = \sqrt{\tfrac{1}{N}\sum_i (s_i/32768)^2}$
- `rms > 0.012` → counts as speech (feeds auto-finish); UI level = `clamp(rms × 9, 0, 1)`.
- `rms ≤ 0.012` → the current end of `_pcm` is remembered as `_quietBoundary`,
  a word-safe cut point for chunking.

Auto-finish (opt-in): a 100 ms timer fires `SilenceReached` once speech was heard
and the last speech is older than `SilenceMilliseconds` (500–3000, default 900).

At 32 000 bytes/s, even the 45 s chunk ceiling is ≈ 1.4 MB — nothing is ever
written to disk; WAV headers are synthesized in memory per snapshot.

## Incremental chunked transcription

The old behavior retranscribed the *entire* recording every 1.4 s — $O(n^2)$
work over a dictation; a 30-minute session was hopeless. Now
([AppController.cs](AppController.cs)):

```text
audio   ├── chunk 1 ──┤├── chunk 2 ──┤├─ growing tail… (≤45 s)
             │              │              │
             ▼ beam, once   ▼ beam, once   ▼ greedy, every 1.4 s (preview only)
committed = t(chunk1) ⧺ t(chunk2)     preview = committed ⧺ t(tail)
```

- Every partial tick first calls `TryTakeChunkWav(min: 20 s, max: 45 s)`:
  cut at `_quietBoundary` once ≥ 20 s accumulated, force-cut at 45 s. Taken
  bytes are **removed** from the buffer, so the retranscribed tail is bounded.
- Chunks are transcribed on a serialized continuation chain (`_chunkChain`),
  each with `prompt =` last 200 chars of committed text, so casing/terminology
  stays coherent across cuts.
- Live ticks never overlap and skip WAV allocation while inference is busy,
  preventing Large v3 preview work from delaying accuracy-critical chunks.
- Every recording has a generation ID. Cancelling invalidates it, so a chunk
  already running for an old session cannot append into the next dictation.
- Finish: stop mic → `await _chunkChain` → transcribe the remaining tail
  (skipped if < ⅓ s) → `committed ⧺ tail` is **one** transcript, one optional
  Ollama rewrite, one history entry. A 30-minute dictation is still exactly
  one dictation.

<details>
<summary>Why the live preview may briefly lag one chunk</summary>

Between `TryTakeChunkWav` handing out a chunk and its background transcription
committing, the preview shows `committed` (missing that chunk) plus the tail.
It self-corrects on the next tick; only the preview is affected, never the
final text.

</details>

## Whisper backend

[WhisperService.cs](Services/WhisperService.cs), Whisper.net + CUDA 12 runtime.

| `WhisperModel` | GGML file | Size | Notes |
| --- | --- | ---: | --- |
| `Small` | `ggml-small.bin` | ~490 MB | fastest, multilingual |
| `Medium` | `ggml-medium.bin` | ~1.5 GB | multilingual |
| `LargeTurbo` | `ggml-large-v3-turbo.bin` | ~1.6 GB | ≈ large accuracy, much faster |
| `Large` *(default)* | `ggml-large-v3.bin` | ~3 GB | maximum accuracy |

- Models auto-download to `%LOCALAPPDATA%\MicType\models` (temp file + atomic
  rename), progress surfaced through `StatusChanged`.
- **Hot swap:** `SetModel` only records the wish; `EnsureReadyAsync` rebuilds
  the factory under `_initialization`, and swaps it under `_inference` so an
  in-flight transcription finishes on the old model. No restart needed.
- **Two decoding tiers:** committed chunks and the final tail use
  `WithBeamSearchSamplingStrategy()` (accuracy); the live preview uses greedy
  with `skipIfBusy` (a zero-timeout semaphore try — a busy GPU just skips a tick).
- **Automatic language:** every processor uses Whisper language detection when
  `Language` is `"auto"` (the default). The former hidden `"en"` default is
  migrated automatically, and every selectable model is multilingual.
- Output scrubbing removes only known noise tokens (`[BLANK_AUDIO]`, `[MUSIC]`,
  …), then collapses whitespace. Legitimate literal content such as `[TODO]`
  is preserved. Silence yields `""`, which the controller reports as "couldn't
  hear enough speech".

## Ollama refinement

Optional, off by default, `Literal` mode bypasses it entirely.
POST `http://127.0.0.1:11434/api/generate`, 12 s timeout, **any failure returns
the raw transcript** — refinement can never lose a dictation.

| Mode | Contract |
| --- | --- |
| `Literal` | no LLM call |
| `Clean` | punctuation/caps/ASR-error fixes only, no paraphrase |
| `Polish` | natural written text, same tone/intent/order |
| `Smart` | may reorganize and paraphrase, never invent |

`num_predict = clamp(words × 3 + 280, 320, 768)` — GPT-OSS burns part of the
budget on its mandatory reasoning trace, so the formula leaves headroom.
`keep_alive: "2h"` (keep-warm) vs `0` (release VRAM immediately).

## Text insertion

[TextInsertionService.cs](Services/TextInsertionService.cs):

1. **Capture at finish:** the field focused when Win+H/Esc/silence finishes the
   recording is authoritative and its UI Automation element is retained while
   transcription runs. Detection covers writable `ValuePattern` and
   text-capable `Edit`/`Document`/`Custom` controls.
2. **Deliver:** save clipboard `IDataObject` → persist the finished text with
   retries → restore the captured field → synthesize <kbd>Ctrl</kbd>+<kbd>V</kbd>.
3. A verifiable successful paste restores the user's previous clipboard. For
   custom editors where insertion cannot be proven, the text remains in the
   clipboard as a safety copy. With no editable field, MicType skips key
   injection and reports **Copied — press Ctrl+V**.
4. Only if setting the clipboard itself fails does the pill offer **Copy**.
   Every result is still retained in history.

## Pill window

Borderless, transparent, topmost, `ShowActivated="False"` (never steals focus),
fixed at a readable 500-DIU width with `SizeToContent="Height"`. The state and
controls remain in a compact header while the complete live transcript wraps
below it and grows upward. It only becomes vertically scrollable when further
growth would leave the active monitor.

**Multi-monitor:** positioned on the monitor of the *target window*
(`Screen.FromHandle`), falling back to the cursor's monitor. WinForms returns
device pixels; WPF wants DIUs, so corners are mapped through
`PresentationSource.CompositionTarget.TransformFromDevice` before centering:

```csharp
Left = topLeft.X + (bottomRight.X - topLeft.X - ActualWidth) / 2;
Top  = bottomRight.Y - ActualHeight - 26;
```

## Threading model

| Thread | Owns | Talks to others via |
| --- | --- | --- |
| WPF UI dispatcher | AppController state, all windows, tray | — |
| `MicType.KeyboardHook` (STA + `Dispatcher.Run`) | LL hook callbacks | `Dispatcher.BeginInvoke` |
| NAudio callback | PCM append, RMS | events → `BeginInvoke` |
| `System.Timers.Timer` (100 ms) | silence detection | event → `BeginInvoke` |
| Thread pool | chunk chain, Whisper inference, Ollama HTTP | `await` back to UI ctx |

Guard rails: `_inference`/`_initialization` semaphores serialize all Whisper
work; `_partialUpdateRunning` prevents overlapping live passes; `_sync` protects
the PCM buffer; `_textSync` plus `_dictationGeneration` prevent cross-session
text contamination; atomic speech timestamps coordinate NAudio and the silence
timer. `DispatcherUnhandledException` + `UnobservedTaskException` log to
`MicType.log` instead of crashing (a crash would take the hook down with it).

## Persistence

```text
%LOCALAPPDATA%\MicType\
├── app\                  # installed self-contained build (+ uninstall.ps1)
├── models\               # ggml-*.bin
├── settings.json         # AppSettings, autosaved ~450 ms after any change
├── history.json          # last HistoryLimit (100) entries
└── MicType.log           # timestamped diagnostics
```

Settings and history are written to a sibling temporary file and atomically
replaced, so a process interruption cannot leave a half-written JSON document.
Loaded enum values, ranges, and nullable strings are normalized before use.

<details>
<summary><code>settings.json</code> schema (defaults)</summary>

| Key | Type | Default |
| --- | --- | --- |
| `Enabled` | bool | `true` |
| `StartWithWindows` | bool | `true` |
| `Mode` | `RewriteMode` (int) | `Literal` |
| `WhisperModel` | `WhisperModel` (int) | `Large` |
| `Language` | string | `"auto"` |
| `UseOllama` | bool | `false` |
| `OllamaModel` | string | `"gpt-oss:20b"` |
| `KeepOllamaWarm` | bool | `true` |
| `MicrophoneDeviceNumber` | int | `-1` (Windows default) |
| `MicrophoneDeviceName` | string | `""` |
| `AutoFinishEnabled` | bool | `false` |
| `SilenceMilliseconds` | int | `900` |
| `HistoryLimit` | int | `100` |

</details>

## Single instance & IPC

- Mutex `MicType.Local.SingleInstance` — second launch (no `--background`)
  sets the `MicType.Local.OpenDashboard` `EventWaitHandle` and exits; the
  running instance's watcher thread opens the dashboard. This is how the
  Start-menu shortcut focuses an already-running app.
- `--background` (used by the startup entry) suppresses the dashboard.

## Install / uninstall

`scripts/install.ps1`: `dotnet publish -c Release --self-contained` → staging in
`%TEMP%` → kill running instance → copy to `%LOCALAPPDATA%\MicType\app` → `Run`
key, Start-menu shortcuts, `Uninstall` registry entry (shows in *Installed
apps*), `App Paths` entry → relaunch.

> [!IMPORTANT]
> The tray app runs from the **installed copy**. `dotnet build` alone changes
> nothing you can feel — re-run `install.ps1` to deploy.

## Invariants

Checklist for touching the dictation flow — all of these must stay true:

- [x] Every path out of *Recording* releases: mic, `CaptureEscape`, partial timer.
- [x] × during recording **cancels** (never "hide but keep recording").
- [x] Win+H is never a silent no-op: it starts, finishes, or re-shows the pill.
- [x] One dictation → at most one history entry → at most one Ollama call.
- [x] A failed mic start leaves `IsRecording == false`.
- [x] Whisper/Ollama failures degrade (raw text / error pill), never crash.
- [x] The final inserted text is never produced by the greedy preview pass.

[^timeout]: `HKCU\Control Panel\Desktop\LowLevelHooksTimeout`. After a hook
    repeatedly exceeds it, Windows stops calling the hook without any
    notification to the process — the classic "global hotkey app died quietly".
