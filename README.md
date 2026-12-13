# Lumen

A private, local image chat for Windows. Describe a picture or drop in a photo and say what to change; Lumen draws or edits it on your own GPU through ComfyUI. Nothing leaves the computer.

## Features

- Chat-style drawing and follow-ups ("make it night") that edit the previous picture instead of starting over
- Photo editing that keeps people, faces and the scene intact; paint a region to change only that area; add reference photos
- Quick actions: 2× upscale, restore, fix lighting, plain or blurred background
- A self-check: a local vision model compares each result with the request and redraws once if something is missing
- Live preview with time left, before/after view, sessions and a temporary chat that is never saved

## Requirements

- Windows 10/11, an NVIDIA GPU with 16 GB VRAM recommended
- [ComfyUI Desktop](https://www.comfy.org/download) installed once
- Models (Z-Image Turbo for drawing, Qwen-Image 2.1 for editing): Lumen checks for them and offers to download

## Install

Run `Lumen-Setup-<version>.exe`. It installs for the current user only (no admin rights). The installer is not code-signed yet, so Windows SmartScreen may say "Windows protected your PC": choose **More info → Run anyway**. Uninstalling asks whether to keep or delete your chats.

## Build

```
dotnet test
powershell -File tools/build-setup.ps1   # needs Inno Setup 6; writes artifacts/Lumen-Setup-<version>.exe
```

## Privacy

Chats and pictures live only under `%LOCALAPPDATA%\Lumen`. Deleting a chat deletes its pictures. Temporary chats are never written to disk, and ComfyUI's own history and temp files are cleared after every job.

## License

MIT
