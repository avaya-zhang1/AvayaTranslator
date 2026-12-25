# Avaya Translator

轻量级 Windows 原生文本处理工具（WPF + .NET 10，不使用 WebView2 / Electron，无第三方 NuGet 依赖）。

## 主要特性

- **极简低资源**：纯原生 Windows WPF 界面（无 WebView2/Chromium 子进程），隐藏到系统托盘后自动压缩托管堆并裁剪工作集，后台常驻 Working Set 可降至 **~7 MB**。
- **开箱即用 + 自定义文本操作**：内置「英文润色」「翻译成中文」「内容总结」，可在设置中自由修改提示词、排序、启停或新增自定义操作（支持 `{{text}}` 占位符）。
- **默认 Avaya WebAI + 第三方 OpenAI Compatible**：默认指向 `https://gateway.webai.avaya.com/v1`，首次未配置时自动弹出引导窗口并提供 `https://webai.avaya.com/settings/developer` 快捷链接；同时支持一键切换任意第三方 OpenAI 兼容服务（OpenAI / DeepSeek / Ollama / 企业网关）。
- **中 / 英双语界面**：主窗口右上角与设置页均可实时切换 **简体中文 / English**，无需重启。
- **独立代理配置**：支持直连、跟随系统代理或自定义独立代理（`HTTP` / `HTTPS` / `SOCKS5` + 可选认证），**仅对本应用生效，不修改 Windows 系统代理**。
- **常驻与快捷操作**：支持最小化/关闭驻留系统托盘或常驻任务栏、全局呼出热键（默认 `Ctrl+Alt+T`）、热键呼出自动读取剪贴板、窗口置顶、开机自启（当前用户，无需管理员权限）。
- **隐私与安全**：API Key 与代理密码使用 Windows DPAPI（CurrentUser）加密保存在 `%LOCALAPPDATA%\AvayaTranslator\settings.json`，自定义操作保存在 `actions.json`，**对话与翻译内容不落盘**。

## 构建与运行

```powershell
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
& $dotnet build AvayaTranslator.sln -c Release
& $dotnet run --project tests\AvayaTranslator.Tests -c Release
```

发布轻量绿色版（复用本机已安装的 .NET 10 Windows Desktop Runtime，体积仅约 1–2 MB）：

```powershell
& $dotnet publish src\AvayaTranslator\AvayaTranslator.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o publish\win-x64
```
