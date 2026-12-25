# Avaya Translator

[English](README.md) | 简体中文

**Avaya Translator** 是一款轻量级 Windows 原生桌面文本处理工具（基于 **WPF + .NET 10**），专注于高效完成**英文润色、中译/英译中、内容总结以及自定义 AI 文本操作**。

与 Electron 或 WebView2 类应用不同，Avaya Translator 为纯原生单进程应用，**无任何 WebView2 / Chromium 子进程**、空闲 CPU 占用为 0%，隐藏到系统托盘后会自动压缩内存并将工作集降至约 **7 MB**。

---

## 核心功能

- **专注高效的文本处理**：内置「英文润色」「翻译成中文」「内容总结」三个常用操作，支持流式实时输出、随时停止、一键复制，以及「填入原文」连续处理（例如先润色再翻译）。
- **自定义文本操作与提示词**：可在设置中自由新增、编辑、排序、启用/禁用或恢复默认操作；提示词默认作为 System Prompt 发送，也支持使用 `{{text}}` 占位符精确控制原文插入位置。
- **极低系统资源占用**：纯原生 WPF（关闭非必要的 Direct3D GPU 驱动加载），零第三方 NuGet 依赖，无 WebView2 子进程；最小化/关闭隐藏至托盘时自动触发托管堆压缩与工作集裁剪。
- **默认 Avaya WebAI + 第三方 OpenAI 兼容服务**：
  - 默认配置 Avaya 内部网关（`https://gateway.webai.avaya.com/v1`），首次未配置时自动弹出引导窗口并提供 `https://webai.avaya.com/settings/developer` 获取 API Key 的快捷入口。
  - 支持一键切换任意第三方 OpenAI Compatible 服务（OpenAI、DeepSeek、Ollama、LM Studio 或企业网关），支持自动拉取 `/models` 模型列表；自动分离思考模型（`reasoning_content` / `<think>`）的推理过程，复制结果时不会混入思考内容。
- **独立代理配置**：支持**直连（忽略系统代理）**、**跟随系统代理**或**自定义独立代理**（`HTTP` / `HTTPS` / `SOCKS5`，支持认证及本地地址绕过），**仅对本应用生效，不修改 Windows 系统代理**。
- **托盘 / 任务栏常驻与全局快捷键**：
  - 支持隐藏到系统托盘或常驻任务栏自由切换。
  - 支持全局热键呼出（默认 `Ctrl+Alt+T`，可在设置中按键录制）及呼出时自动读取剪贴板。
  - 支持窗口置顶、单实例防多开、当前用户开机自启（无需管理员权限）。
- **中 / 英双语界面**：主窗口右上角或设置页均可实时切换 **简体中文 / English**，无需重启。
- **隐私安全**：API Key 与代理密码使用 Windows DPAPI（CurrentUser）加密保存在 `%LOCALAPPDATA%\AvayaTranslator\settings.json`，自定义操作保存在 `actions.json`，**所有输入与翻译记录均不落盘**。

---

## 下载与快速上手

前往 [GitHub Releases](https://github.com/avaya-zhang1/AvayaTranslator/releases) 下载：

| 安装包 | 体积 | 适用场景 |
|---|---:|---|
| `AvayaTranslator-v*-win-x64-lite.exe` | ~360 KB | 本机已安装 [.NET 10 Windows Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) 时推荐 |
| `AvayaTranslator-v*-win-x64-standalone.zip` | ~68 MB | **独立免环境版**，解压即用，无需安装 .NET 运行时 |

---

## 本地构建与测试

环境要求：Windows 10/11 x64 与 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。

```powershell
# 编译解决方案
dotnet build AvayaTranslator.sln -c Release

# 运行自动化单元测试与集成测试
dotnet run --project tests/AvayaTranslator.Tests/AvayaTranslator.Tests.csproj -c Release --no-build
```

本地打包发布：

```powershell
# 轻量单文件 EXE（需 .NET 10 Desktop Runtime）
dotnet publish src/AvayaTranslator/AvayaTranslator.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish/win-x64

# 独立免环境单文件 EXE（自带运行时）
dotnet publish src/AvayaTranslator/AvayaTranslator.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish/win-x64-standalone
```

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
