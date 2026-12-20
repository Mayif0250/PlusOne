# PlusOne

## The problem we're solving:

Imagine two friends watching a horror movie late at night on the same laptop or phone. They each have their own earphones, but the device can output audio to only one selected audio device at a time.

If they connect one pair of earphones, only one person can listen privately. If they use a single pair between them, they miss the comfort and immersive experience of using their own earphones. Connecting multiple Bluetooth devices or combining wired and wireless earphones is not consistently supported across devices and operating systems.

PlusOne aims to solve this by allowing multiple people to listen to the same media through their own audio devices, simultaneously and in sync, using one source device.

---

## Features (v1.0.1 Portable)

- **Built-in PlusOne Cinema Player (`LibVLCSharp` Direct PCM)** — Watch local `.mp4`, `.mkv`, `.avi`, `.mov`, `.webm`, `.wmv`, `.m4v`, and `.flv` videos directly inside PlusOne while routing synced audio straight to every connected headset or speaker.
- **Per-Device Sync & Volume Calibration** — Independently tune volume, smart mute, and millisecond delay offsets (`-500 ms` to `+500 ms` in `10 ms` steps) per device to compensate for Bluetooth latency alongside wired earphones.
- **VLC-Twin Transport Controls & Cinema Fullscreen** — Play/Pause, Previous/Next video, circular `10s` Rewind/Forward, Stop, Loop, Audio/Subtitle track pickers, clickable total/remaining time, wedge master volume, and an unobtrusive fullscreen HUD that stays hidden until mouse movement.
- **System Loopback Mode & Quick Player Switcher** — Switch between the built-in player and your external OS media player, drag & drop folders or single files directly onto Home, and filter videos live.
- **Live Audio & Sync Drawer + Sync Calibration Pulse** — Adjust device volumes and latency mid-movie without leaving playback, or calibrate by ear in **Settings & Calibration**.

## Keyboard Shortcuts (Player)

| Key | Action |
| --- | --- |
| `Space` | Play / Pause |
| `Left` / `Right` | Rewind / Forward 10 seconds |
| `F` | Toggle Fullscreen |
| `Esc` | Exit Fullscreen |

## Quick Start (Portable ZIP Release)

1. Download and extract `PlusOne-v1.0.1-win-x64.zip` anywhere on Windows (x64). No `.NET` runtime installation is required.
2. Pair/connect your Bluetooth or wired earphones/speakers in Windows and assign them to slots on **Home** or manage them in **Device Manager**.
3. Drop a video file or folder onto **Home** (or use **Open File** / **Browse Folder**) and click any video to start watching together in sync.

## Building from Source

- **Requirements**: Windows 10/11 (x64) and `.NET 10 SDK`
- Run `dotnet build PlusOne` or publish self-contained:
  `dotnet publish PlusOne\PlusOne.csproj -c Release -r win-x64 --self-contained true -o Releases\PlusOne-v1.0.1-win-x64`
