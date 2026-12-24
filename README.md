# Xan Replay

A small Windows app that keeps the last moments of your screen in memory, so you can save a clip after something good happens.

## Download

Get `XanReplay.exe` from the **Releases** page. It is one file and needs no installation. It works on 64-bit Windows.

The app is not signed, so Windows may show "Windows protected your PC". Choose **More info**, then **Run anyway**.

## How to use

1. Pick a screen or a window.
2. Press **Start buffering**.
3. Press **Ctrl + Shift + F8** or the Save button to save the last moments.

Clips are saved in your Videos folder, under `Xan Replay`. Nothing is uploaded. Clips are video only, with no sound.

## Options

- Up to 1080p and 60 fps
- Clips of 15 seconds, 30 seconds, 60 seconds or 2 minutes
- The encoder is chosen automatically: NVIDIA, AMD, Intel, or CPU if there is no graphics card. If recording does not work, set Encoder to CPU.

## Build it yourself

You need the .NET 10 SDK or newer. Put `ffmpeg.exe` in a folder called `tools`, then run `dotnet build`.

## FFmpeg

The download includes [FFmpeg](https://ffmpeg.org) 9.1 (essentials build from [gyan.dev](https://www.gyan.dev/ffmpeg/builds/)), licensed under the GNU GPL version 3. See `FFmpeg-LICENSE.txt`. Its source code is at [ffmpeg.org/download.html](https://ffmpeg.org/download.html).