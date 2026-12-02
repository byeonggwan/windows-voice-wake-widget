# Windows Voice Wake Widget

A lightweight, rounded desktop widget for Windows (built on [BWUI](https://github.com/byeonggwan/bwui)) that starts **Google Antigravity Voice Mode** by clicking a button or saying an offline wake word (**"Hey Jarvis"**, **"Jarvis"**, **"Antigravity"**, **"Hey Google"**).

| Light | Dark |
|---|---|
| ![Light theme](docs/preview-light.png) | ![Dark theme](docs/preview-dark.png) |

## Features

- **Button + offline wake word:** Click **음성 모드 시작** to launch Antigravity Voice Mode immediately, or leave local keyword spotting running in the background.
- **Ultra-lightweight local KWS:** Powered by [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (`kws-zipformer-gigaspeech-3.3M` int8, ~6 MB model, single-threaded CPU). No cloud STT, no API keys, no Python required.
- **Automatic call / voice-chat pause:** Monitors Windows Core Audio (`IAudioSessionManager2`) capture sessions and automatically pauses mic capture (0% CPU) while **Discord, Antigravity, Teams, Zoom, KakaoTalk**, etc. are using the microphone, then resumes automatically when the call ends.
- **Two launch targets (right-click menu):**
  - **Antigravity App:** Activates the Antigravity desktop app and invokes **Start Voice mode** via Windows UI Automation.
  - **Antigravity CLI (background-friendly for gaming):** Starts `agy -c -i "/voice live"` in a minimized terminal without stealing game focus.
- **BWUI desktop integration:** Sits on the desktop layer behind your windows, supports Light / Dark / High Contrast themes, remembers position, and responds to `BWHub` (`Ctrl+Alt+W`).
- **No personal credentials stored:** Contains zero account data or tokens; everything runs locally on your machine.

## Requirements

- Windows 10 or 11 (x64) with .NET Framework 4.8 (preinstalled on Windows)
- [Google Antigravity](https://antigravity.google) desktop app and/or Antigravity CLI (`agy`) installed and signed in

## Build & Install

```powershell
git clone https://github.com/byeonggwan/windows-voice-wake-widget.git
cd windows-voice-wake-widget
powershell -ExecutionPolicy Bypass -File .\build.ps1
Start-Process "$env:LOCALAPPDATA\VoiceWakeWidget\VoiceWakeWidget.exe"
```

`build.ps1` automatically downloads the `sherpa-onnx` v2.0.3 Windows x64 runtime DLLs and the 3.3M KWS model into `deps/`, compiles `VoiceWakeWidget.exe` using Windows' built-in C# compiler (`csc.exe`), and installs it to `%LOCALAPPDATA%\VoiceWakeWidget`.

## Customizing Wake Words

Right-click the widget → **호출어 파일 열기 (`keywords.txt`)** to edit `%LOCALAPPDATA%\VoiceWakeWidget\keywords.txt`, then restart the widget.

## License

[MIT](LICENSE)
