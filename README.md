# Avaya Translator

English | [简体中文](README.zh-CN.md)

**Avaya Translator** is a lightweight, native Windows desktop application built with **WPF + .NET 10** for **multilingual translation, writing polish, summarization, and any custom prompt-driven AI text processing** across all languages supported by your LLM.

Unlike Electron or WebView2-based tools, Avaya Translator runs as a single native Windows process with **zero browser/WebView2 child processes**, minimal idle CPU usage (0%), and automatic memory compaction when minimized to the system tray (~7 MB working set while parked in the tray).

---

## Features

- **Any Language, Prompt-Driven Workflow**: Not limited to English or Chinese—translate between any languages (Japanese, German, French, Spanish, Korean, etc.), polish writing, rewrite tone, or extract action items simply by defining your own prompts. Ships with three ready-to-use defaults (**Polish English**, **Translate to Chinese**, and **Summarize**).
- **Customizable Actions & Prompts**: Add, edit, reorder, enable/disable, or reset text actions in Settings. Prompts default to System Prompt mode and also support an optional `{{text}}` placeholder for custom templates, plus one-click copy and "Use as Input" chaining.
- **Image Text Recognition (Vision OCR)**: Upload local images (`PNG / JPG / WebP / BMP / GIF`), drag & drop, or paste screenshots directly from the clipboard (**Paste Image** or `Ctrl+V`). Extract verbatim text with one click (**Extract Text**) or run any translation/summarization action directly on an image via OpenAI-compatible vision models—with clear inline guidance and one-click model switching if the current model does not support vision. Images are processed safely on a background thread with resolution guards and are never written to history files.
- **Ultra-Low Resource Footprint**: Pure native WPF (software-rendered to avoid loading heavy Direct3D GPU driver stacks) with zero third-party NuGet dependencies and zero WebView2 processes. Hiding to the system tray compacts the managed heap and trims the OS working set.
- **Avaya WebAI & Any OpenAI-Compatible API**:
  - Defaults to Avaya's internal gateway (`https://gateway.webai.avaya.com/v1`) with a guided first-run API Key setup linking directly to `https://webai.avaya.com/settings/developer`.
  - Easily switch to any third-party OpenAI-compatible provider (OpenAI, DeepSeek, Ollama, LM Studio, or corporate gateways), with automatic `/models` discovery and reasoning-model support (`reasoning_content` / `<think>` blocks stay collapsed and are excluded when copying).
- **Independent App-Scoped Proxy**: Supports **Direct** (ignores Windows system proxy), **System Proxy**, or **Custom Proxy** (`HTTP`, `HTTPS`, `SOCKS5` with optional authentication and local address bypass). Never modifies Windows system proxy settings.
- **System Tray / Taskbar Residency & Global Hotkey**:
  - Hide to system tray or stay on taskbar (configurable).
  - Global hotkey activation (`Ctrl+Alt+T` by default, customizable via key recorder) with optional auto-fill from clipboard.
  - Always-on-top pin toggle, single-instance guard, and optional per-user Windows auto-start (no admin rights required).
- **Modern Windows 11 Fluent UI, Themes & Font Presets**: Native Fluent styling with Light / Dark / Follow Windows System theme (synchronized with the native DWM title bar), plus four instant font size presets (**Small / Normal / Large / XL**) for comfortable reading.
- **Recent Operation History (`Ctrl+H`)**: Collapsible right-side history drawer with real-time search, one-click restore, and quick copy/delete. Keeps up to `N` recent operations (configurable `0–20`, `0` disables history) with choice of **DPAPI-encrypted local persistence** or **session-only memory**.
- **One-Click In-Place Update & Restart**: Optional silent daily update check plus manual check from Settings or the tray menu. **Update & Restart** downloads the package through your app proxy, verifies it against `SHA256SUMS.txt`, replaces the running program in place and restarts it automatically — no manual copy from the Downloads folder. Settings, history, shortcuts and auto-start entries are preserved because the program path never changes. Works for both the Lite EXE and the Standalone ZIP; if anything fails (write-protected folder, launch blocked), the previous version is restored. **Save Only** is still available for offline storage.
- **Bilingual UI**: Switch between **English** and **简体中文** live from the top bar or Settings without restarting.
- **Built-In Update Checker**: Optional silent daily update check plus manual check from Settings or the tray menu, with proxy-aware download and automatic `SHA256SUMS.txt` verification.
- **Local-First Privacy**: API keys, proxy passwords, and optional recent history (`history.dat`) are encrypted locally using Windows DPAPI (`CurrentUser`) under `%LOCALAPPDATA%\AvayaTranslator\`, with zero plaintext history on disk and one-click clear or session-only mode.

---

## Download & Quick Start

Download the latest release from [GitHub Releases](https://github.com/avaya-zhang1/AvayaTranslator/releases):

| Package | Size | Who Should Use It |
|---|---:|---|
| `AvayaTranslator-v*-win-x64-lite.exe` | ~360 KB | Recommended if [.NET 10 Windows Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) is already installed |
| `AvayaTranslator-v*-win-x64-standalone.zip` | ~68 MB | Standalone package — extract and run on any Windows 10/11 x64 PC without installing .NET |

### First-Time Setup

1. Launch `AvayaTranslator.exe`.
2. In the setup dialog:
   - **Avaya WebAI (Default)**: Click the developer settings link (`https://webai.avaya.com/settings/developer`), copy your API Key, paste it into the dialog, and click **Test & Fetch Models**.
   - **Third-Party Provider**: Select **Third-Party OpenAI-Compatible Provider**, enter your Base URL (e.g. `https://api.openai.com/v1` or `http://127.0.0.1:11434/v1`), API Key (optional for local models), and model name.
3. Click **Save & Start**. Press `Ctrl+Enter` to run the default action or `Ctrl+Alt+T` anytime to summon the window from the tray.

---

## Build & Test from Source

Requirements: Windows 10/11 x64 and [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
# Build all projects
dotnet build AvayaTranslator.sln -c Release

# Run automated unit & integration tests
dotnet run --project tests/AvayaTranslator.Tests/AvayaTranslator.Tests.csproj -c Release --no-build
```

Publish binaries locally:

```powershell
# Lite single-file EXE (requires .NET 10 Desktop Runtime)
dotnet publish src/AvayaTranslator/AvayaTranslator.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish/win-x64

# Standalone single-file EXE (self-contained, no runtime needed)
dotnet publish src/AvayaTranslator/AvayaTranslator.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish/win-x64-standalone
```

---

## License

This project is licensed under the [MIT License](LICENSE).
