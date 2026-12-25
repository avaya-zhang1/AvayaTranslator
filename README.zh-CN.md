# Avaya Translator

[English](README.md) | 简体中文

**Avaya Translator** 是一款轻量级 Windows 原生桌面 AI 文本处理工具（基于 **WPF + .NET 10**），支持**任意语种之间的翻译、润色改写、内容总结以及各类自定义提示词操作**（具体能力完全由提示词与所选大模型决定）。

与 Electron 或 WebView2 类应用不同，Avaya Translator 为纯原生单进程应用，**无任何 WebView2 / Chromium 子进程**、空闲 CPU 占用为 0%，隐藏到系统托盘后会自动压缩内存并将工作集降至约 **7 MB**。

---

## 核心功能

- **不限语种，提示词驱动**：不局限于中英文——只要大模型支持，通过自定义提示词即可完成日、德、法、西、韩等任意语种互译，以及润色、改写语气、提炼待办等文本任务；默认内置「英文润色」「翻译成中文」「内容总结」三个开箱即用的示例操作。
- **自定义文本操作与提示词**：可在设置中自由新增、编辑、排序、启用/禁用或恢复默认操作；提示词默认作为 System Prompt 发送，也支持使用 `{{text}}` 占位符精确控制原文插入位置；支持流式输出、随时停止、一键复制与「填入原文」连续处理。
- **图片上传、截图粘贴与大模型文字识别（Vision OCR）**：支持点击 **「上传图片」**、拖拽本地图片（`PNG / JPG / WebP / BMP / GIF`）或通过 **「粘贴图片」** / `Ctrl+V` 直接添加剪贴板截图；支持一键 **「识别文字」** 或直接使用「翻译成中文」「内容总结」等任意操作处理图片；若当前模型不支持视觉输入，自动弹出明确提示与 **「切换模型...」** 快捷入口。图片缩放压缩在后台线程完成并具备超大分辨率安全拦截，且图片原始数据不写入历史文件。
- **极低系统资源占用**：纯原生 WPF（关闭非必要的 Direct3D GPU 驱动加载），零第三方 NuGet 依赖，无 WebView2 子进程；最小化/关闭隐藏至托盘时自动触发托管堆压缩与工作集裁剪。
- **默认 Avaya WebAI + 第三方 OpenAI 兼容服务**：
  - 默认配置 Avaya 内部网关（`https://gateway.webai.avaya.com/v1`），首次未配置时自动弹出引导窗口并提供 `https://webai.avaya.com/settings/developer` 获取 API Key 的快捷入口。
  - 支持一键切换任意第三方 OpenAI Compatible 服务（OpenAI、DeepSeek、Ollama、LM Studio 或企业网关），支持自动拉取 `/models` 模型列表；自动分离思考模型（`reasoning_content` / `<think>`）的推理过程，复制结果时不会混入思考内容。
- **独立代理配置**：支持**直连（忽略系统代理）**、**跟随系统代理**或**自定义独立代理**（`HTTP` / `HTTPS` / `SOCKS5`，支持认证及本地地址绕过），**仅对本应用生效，不修改 Windows 系统代理**。
- **托盘 / 任务栏常驻与全局快捷键**：
  - 支持隐藏到系统托盘或常驻任务栏自由切换。
  - 支持全局热键呼出（默认 `Ctrl+Alt+T`，可在设置中按键录制）及呼出时自动读取剪贴板。
  - 支持窗口置顶、单实例防多开、当前用户开机自启（无需管理员权限）。
- **Windows 11 Fluent 现代界面、深浅主题与字体档位**：原生 Fluent 圆角卡片、胶囊操作条与左侧导航设置页，支持 **浅色 / 深色 / 跟随 Windows 系统** 动态主题（自动同步原生标题栏配色），并提供 **小 / 正常 / 大 / 特大** 四档字号实时缩放。
- **最近操作历史抽屉（`Ctrl+H`）**：右侧可折叠历史面板，支持按原文/译文/操作名实时搜索、单击回填与快捷复制删除；保留条数 `N` 可自由配置（`0–20`，设为 `0` 即关闭），支持 **DPAPI 本地加密跨重启保留** 或 **仅本次会话内存留存**。
- **中 / 英双语界面**：主窗口右上角或设置页均可实时切换 **简体中文 / English**，无需重启。
- **自动与手动检查更新**：支持每 24 小时启动静默检查及设置页/托盘菜单手动检查，复用独立代理下载安装包并自动核对 `SHA256SUMS.txt` 校验值。
- **一键原地升级并重启**：点击 **「一键升级并重启」** 即可自动下载、校验、原地替换当前程序并重启，无需再去「下载」文件夹手动拷贝覆盖；程序路径保持不变，因此设置、历史记录、快捷方式与开机自启均自动保留。轻量版 EXE 与独立版 ZIP 均支持；若升级失败（如目录受写保护、新版被拦截启动），会自动恢复到升级前的版本。同时保留 **「仅下载」** 供离线保存安装包。
- **隐私安全**：API Key、代理密码及可选的最近操作历史（`history.dat`）均采用 Windows DPAPI（CurrentUser）加密保存在 `%LOCALAPPDATA%\AvayaTranslator\`，不以明文落盘，支持随时一键清空或切换仅内存模式。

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
