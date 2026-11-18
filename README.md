<p align="center">
  <img src="DFHarmonica/Assets/AppIcon.png" width="96" alt="DFHarmonica icon">
</p>

<h1 align="center">DFHarmonica</h1>

<p align="center">A rhythm-game-style key guide for the harmonica in <i>Delta Force</i></p>

<p align="center"><a href="README.zh-TW.md">繁體中文</a> | <b>English</b></p>

DFHarmonica places a transparent overlay directly above the game's harmonica panel and shows falling key prompts from a MIDI song. You still play every note yourself.

> **This program never simulates keyboard or mouse input.** It does not read or modify game memory, and it has no telemetry, upload, or download features.

## Features

- **Falling key prompts**: eight columns line up with the `Z X C V B N M ,` keys on the game panel, and an icon on each block shows which mouse button to hold
- **MIDI import**: picks a melody voice, reduces chords to single notes, and transposes into the harmonica's range, with manual overrides
- **Backing music**: plays from the same MIDI file, with all voices, accompaniment only, melody only, or off, and follows speed, transposition, and pause
- **Key reading (optional, off by default)**: key feedback, hit judgment, follow mode (the song waits for the correct note), and hit sounds
- **Playback controls**: a seekable progress bar and 0.5×–1.5× speed
- **Song library**: imported MIDI files stay in the app, ready to load or delete
- **Appearance**: light and dark modes, four color themes, switchable custom backgrounds, and adjustable overlay and panel transparency
- **Languages**: English and Traditional Chinese, following the Windows display language by default
- **Global hotkeys**: customizable, and usable while the game is in the foreground

## Requirements

- Windows x64
- The game set to **borderless windowed** mode (exclusive fullscreen covers the overlay)
- Depending on the build:
  - `win-x64`: requires the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
  - `win-x64-standalone`: a single exe with nothing else to install

## Quick start

1. Download a zip from [Releases](https://github.com/yakura-OWO/Delta-Force_-harmonica_GUI/releases) and extract it. If no release is available yet, see [Building from source](#building-from-source).
2. Run `DFHarmonica.exe`.
3. Import a MIDI file on the **Library** page, or drag a `.mid` file into the window.
4. Equip the harmonica in the game. If the overlay is misaligned, click **Align to game panel**, then fine-tune it with **Adjust layout** (F7).
5. Press **F8** to start.

To use hit judgment, follow mode, or hit sounds, turn on **Enable key reading**. If keys are not detected while the game is in the foreground, click **Restart as administrator** and try again.

## Game controls

| Key | Z | X | C | V | B | N | M | , |
|---|---|---|---|---|---|---|---|---|
| Note | 1 | 2 | 3 | 4 | 5 | 6 | 7 | High 1 |

| Hold | Effect |
|---|---|
| Left mouse button | Down one octave |
| Right mouse button | Up one octave |
| Middle mouse button | Up one semitone |

When a note can be played more than one way, the prompt shows the option with the fewest mouse buttons. Judgment is based on pitch, so the other fingerings also count.

## Default hotkeys

You can change these on the **Settings** page.

| Action | Hotkey |
|---|---|
| Start / pause | F8 |
| Restart | F9 |
| Show / hide overlay | F10 |
| Adjust layout (drag and resize the overlay) | F7 |

## Privacy and security

- **Network**: the program has no telemetry, upload, or download features. From its settings file, recent songs and the background image are used only when their paths are inside the program's own library folders, and the last opened folder must be on a local drive. If you use files on a network share, a network drive, or a link that leads to one, Windows may connect to it.
- **Input**: it never presses keys for you.
- **Key reading**: off by default. When enabled, it uses `GetAsyncKeyState` only to check whether `Z X C V B N M ,` and the three mouse buttons are currently held. Key reading is global: it also applies while other programs are in the foreground, so turn it off when you are not playing. Keys are not read while this program's main window is in the foreground. Only the current key states and a press counter are kept in memory while the program runs. No key history is stored and nothing is written to disk. Global hotkeys are registered separately through `RegisterHotKey`.
- **Local data**: stored in the program folder. The program does not send it anywhere.
  - `settings.json`: language, interface, and hotkey settings, recent playback order, the current background path, and the last folder you opened
  - `Songs\`: copies of imported MIDI files
  - `Backgrounds\`: copies of imported background images
- If the program folder is not writable, `settings.json`, `Songs`, and `Backgrounds` move to `%LocalAppData%\DFHarmonica\`.
- Deleting a song or background in the app asks Windows to move the app's copy to the Recycle Bin. Your original file is not affected. On drives without a Recycle Bin, Windows may delete the copy permanently.
- **Removal**: delete the program folder, and also `%LocalAppData%\DFHarmonica\` if it exists. This is ordinary deletion, not secure erasure.

## Known limitations

- Windows display languages other than Chinese default to English. Every Chinese display language, including Simplified Chinese, defaults to Traditional Chinese.
- Automatic alignment is based on measurements from a 16:9 screen and targets the primary monitor. Other aspect ratios or in-game UI scaling may need manual adjustment.
- Key reading can be affected by game privileges or anti-cheat software, so it is not guaranteed to work in every environment.
- Backing music uses the MIDI synthesizer built into Windows, so its sound and latency depend on the system.
- MIDI format 2 files, files with SMPTE timing, and files larger than 16 MB are not supported.
- Only one copy of the program runs at a time. Starting it again shows a notice and exits.
- Chords keep only their highest note. If the melody is not in the voice with the most notes, switch voices manually.

## About AI assistance

This project was built with AI assistance. The author set the requirements, tested the program, and decided its direction, and AI wrote the code. If you find a problem, feel free to report it.

## Disclaimer

This is an unofficial, fan-made tool and is not affiliated with *Delta Force* or its developers or publishers. You are responsible for deciding whether using a third-party tool complies with the game's rules, and you accept any resulting risk. MIDI songs belong to their rights holders, so do not distribute files you do not have the right to share.

## Building from source

Requirements: Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
git clone https://github.com/yakura-OWO/Delta-Force_-harmonica_GUI.git
```

```bash
cd Delta-Force_-harmonica_GUI
```

```bash
dotnet run --project DFHarmonica
```

### Creating a shareable build

Small build (requires the .NET 10 Desktop Runtime on the target PC):

```bash
powershell -ExecutionPolicy Bypass -File publish.ps1
```

Single-exe build (includes the runtime, so the file is larger):

```bash
powershell -ExecutionPolicy Bypass -File publish.ps1 -SelfContained
```

The zip is written to `dist\`. The script rebuilds from source and keeps the previous `dist\DFHarmonica` as a `DFHarmonica.old-<time>` backup folder instead of deleting it. Before packaging, it checks that the output contains no settings file, song library, background images, or `.pdb` files, and no user-profile or project paths from the PC that built it. This is a targeted check, not a guarantee that the output holds no personal information. **Share the zip from `dist\`. Do not package `bin\` or `obj\` directly**, because those folders contain your own settings, library, and local paths.

## Project structure

| Path | Contents |
|---|---|
| `DFHarmonica/Core/` | MIDI parsing, key mapping, chord reduction and auto-transposition, playback and judgment, song library, settings |
| `DFHarmonica/Audio/` | Backing music and hit sounds |
| `DFHarmonica/Interop/` | Win32 calls, global hotkeys, read-only key polling |
| `DFHarmonica/Overlay/` | Transparent overlay, game panel alignment, waterfall rendering |
| `DFHarmonica/Theme/` | Light and dark modes, color themes, control styles |
| `samples/test_twinkle.mid` | Sample MIDI for testing |

## License

Released under the [MIT License](LICENSE). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
