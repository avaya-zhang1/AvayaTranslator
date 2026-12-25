namespace AvayaTranslator.Services;

public static class L
{
    public const string ZhCn = "zh-CN";
    public const string EnUs = "en-US";

    private static string _currentLanguage = ZhCn;

    public static string CurrentLanguage => _currentLanguage;
    public static bool IsEnglish => string.Equals(_currentLanguage, EnUs, StringComparison.OrdinalIgnoreCase);

    public static event EventHandler? LanguageChanged;

    public static void SetLanguage(string? language)
    {
        var normalized = string.Equals(language, EnUs, StringComparison.OrdinalIgnoreCase) ? EnUs : ZhCn;
        if (string.Equals(_currentLanguage, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentLanguage = normalized;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key)
    {
        var table = IsEnglish ? En : Zh;
        if (table.TryGetValue(key, out var value))
        {
            return value;
        }

        return Zh.TryGetValue(key, out var fallback) ? fallback : key;
    }

    public static string Format(string key, params object[] args)
    {
        return string.Format(Get(key), args);
    }

    private static readonly Dictionary<string, string> Zh = new(StringComparer.Ordinal)
    {
        // MainWindow
        ["Main.UpdateBadge"] = "新版本 v{0} ↑",
        ["Main.UpdateBadgeTip"] = "点击查看 v{0} 更新说明并下载",
        ["Main.CheckingUpdates"] = "正在检查更新...",
        ["Main.Pin"] = "置顶",
        ["Main.PinTip"] = "保持窗口始终在最前",
        ["Main.Settings"] = "设置",
        ["Main.SettingsTip"] = "模型、代理、语言、快捷键与自定义操作设置",
        ["Main.BadgeTip"] = "点击打开连接与代理设置",
        ["Main.UnconfiguredModel"] = "未配置模型",
        ["Main.ProxyDirect"] = "直连",
        ["Main.ProxySystem"] = "系统代理",
        ["Main.ProxyCustom"] = "代理 {0}://{1}:{2}",
        ["Main.InputTitle"] = "原文",
        ["Main.CharCount"] = "{0} 字",
        ["Main.Paste"] = "粘贴",
        ["Main.Clear"] = "清空",
        ["Main.InputPlaceholder"] = "在此输入或粘贴任意语言文本，点击下方操作按钮或按 Ctrl+Enter 快速处理...",
        ["Main.Ready"] = "就绪",
        ["Main.Stop"] = "停止",
        ["Main.OutputTitle"] = "结果",
        ["Main.OutputTitleWithAction"] = "结果 · {0}",
        ["Main.MarkdownToggle"] = "排版",
        ["Main.MarkdownTip"] = "切换 Markdown 排版视图与纯文本视图",
        ["Main.UseAsInput"] = "填入原文",
        ["Main.UseAsInputTip"] = "将结果放到原文框，方便继续执行下一步操作",
        ["Main.CopyResult"] = "复制结果",
        ["Main.Copied"] = "已复制 ✓",
        ["Main.ReasoningHeader"] = "思考过程（复制结果时不包含）",
        ["Main.OutputPlaceholder"] = "处理结果将实时显示在这里。",
        ["Main.AddActionsHint"] = "+ 去设置添加文本操作",
        ["Main.DefaultActionTip"] = "当前默认操作（Ctrl+Enter 直接触发）",
        ["Main.RunActionTip"] = "执行「{0}」",
        ["Main.NeedInput"] = "请先输入或粘贴文本。",
        ["Main.NeedConfig"] = "请先配置 API Key 和模型。",
        ["Main.RunningAction"] = "正在执行「{0}」...",
        ["Main.DoneElapsed"] = "已完成 · {0:F1}s",
        ["Main.Stopped"] = "已停止生成",
        ["Main.Failed"] = "处理失败：{0}",
        ["Main.CopyFailed"] = "复制失败，剪贴板正被其他程序占用。",
        ["Main.SettingsSaved"] = "设置已保存并立即生效。",
        ["Main.TrayTipWithHotKey"] = "已最小化到右下角系统托盘并释放内存，按 {0} 可随时呼出。",
        ["Main.TrayTipNoHotKey"] = "已最小化到右下角系统托盘并释放内存，点击托盘图标可恢复窗口。",

        // Tray Menu
        ["Tray.ShowWindow"] = "显示主窗口",
        ["Tray.Settings"] = "设置...",
        ["Tray.CheckUpdates"] = "检查更新...",
        ["Tray.Exit"] = "退出 Avaya Translator",

        // SettingsWindow
        ["Settings.Title"] = "设置 - Avaya Translator",
        ["Settings.TabConnection"] = "连接与常规",
        ["Settings.TabActions"] = "文本操作与提示词",
        ["Settings.SectionAi"] = "AI 模型配置（默认 Avaya WebAI，也支持任意 OpenAI Compatible 服务）",
        ["Settings.BaseUrl"] = "API Base URL",
        ["Settings.UseAvayaDefault"] = "使用 Avaya 默认",
        ["Settings.GetAvayaKey"] = "获取 Avaya API Key ↗",
        ["Settings.ResolvedUrl"] = "实际请求地址：{0}",
        ["Settings.ApiKey"] = "API Key",
        ["Settings.Show"] = "显示",
        ["Settings.Hide"] = "隐藏",
        ["Settings.Model"] = "模型名称",
        ["Settings.TestAndFetch"] = "测试连接并拉取模型",
        ["Settings.Testing"] = "正在测试连接...",
        ["Settings.Timeout"] = "请求超时（秒）",
        ["Settings.ApiKeyHint"] = "本地模型或免鉴权网关可留空，本地使用 DPAPI 加密保存",
        ["Settings.SectionProxy"] = "独立代理配置（仅对 Avaya Translator 生效，不修改 Windows 系统代理）",
        ["Settings.ProxyDirect"] = "直连（忽略系统代理）",
        ["Settings.ProxySystem"] = "跟随系统代理",
        ["Settings.ProxyCustom"] = "使用独立代理",
        ["Settings.ProxyServer"] = "代理服务器",
        ["Settings.ProxyAuth"] = "代理认证（可选）",
        ["Settings.ProxyUserTip"] = "代理用户名（无认证可留空）",
        ["Settings.ProxyPassTip"] = "代理密码（无认证可留空）",
        ["Settings.BypassLocal"] = "本地及内网地址绕过代理（localhost / 127.0.0.1）",
        ["Settings.SectionGeneral"] = "界面语言、常驻方式与快捷键",
        ["Settings.Language"] = "界面语言",
        ["Settings.MinimizeToTray"] = "关闭或最小化时隐藏到右下角系统托盘并自动压缩内存（取消勾选则常驻任务栏）",
        ["Settings.EnableHotKey"] = "启用全局呼出热键：",
        ["Settings.HotKeyHint"] = "点击输入框后直接按组合键（如 Ctrl+Alt+T）",
        ["Settings.AutoClipboard"] = "通过全局热键呼出时自动读取剪贴板文本",
        ["Settings.AutoStart"] = "开机自动启动（当前用户，无需管理员权限）",
        ["Settings.AutoCheckUpdates"] = "启动时自动静默检查新版本（每 24 小时一次）",
        ["Settings.CurrentVersion"] = "当前版本：v{0}",
        ["Settings.CheckUpdatesNow"] = "立即检查更新",
        ["Settings.ViewUpdate"] = "查看并下载 v{0}",
        ["Settings.ActionsListTitle"] = "操作列表（按顺序显示在主界面）",
        ["Settings.Add"] = "+ 新增",
        ["Settings.Delete"] = "删除",
        ["Settings.MoveUp"] = "上移",
        ["Settings.MoveDown"] = "下移",
        ["Settings.ResetDefaults"] = "恢复默认操作",
        ["Settings.ActionName"] = "操作名称",
        ["Settings.ActionEnabled"] = "在主界面显示",
        ["Settings.ActionPrompt"] = "提示词（Prompt）",
        ["Settings.ActionHint"] = "说明：默认将上方提示词作为 System Prompt，主界面输入框内容作为用户原文发送。如果希望精确控制原文插入位置，可在提示词中使用 {{text}} 占位符。",
        ["Settings.FooterPrivacy"] = "配置仅保存在本机 %LOCALAPPDATA%\\AvayaTranslator，对话内容不落盘。",
        ["Settings.Cancel"] = "取消",
        ["Settings.Save"] = "保存并生效",
        ["Settings.NewActionName"] = "自定义操作",
        ["Settings.NewActionPrompt"] = "请根据用户提供的文本完成处理，只输出最终结果。",
        ["Settings.ResetConfirmTitle"] = "恢复默认操作",
        ["Settings.ResetConfirmBody"] = "确定要恢复为默认的 3 个内置操作吗？当前自定义操作将被替换。",
        ["Settings.ValidationTitle"] = "配置校验",
        ["Settings.ProxyValidationTitle"] = "代理配置校验",
        ["Settings.HotKeyValidationTitle"] = "热键校验",
        ["Settings.HotKeyInvalid"] = "全局热键格式无效，请重新录制（例如 Ctrl+Alt+T）或取消勾选。",
        ["Settings.ActionValidationTitle"] = "操作校验",
        ["Settings.ActionEmptyError"] = "请至少保留一个名称非空的文本操作。",

        // First-Run ApiSetupWindow
        ["Setup.Title"] = "欢迎使用 Avaya Translator - AI 配置引导",
        ["Setup.Heading"] = "配置 AI 模型服务",
        ["Setup.Subheading"] = "尚未检测到可用的 AI 模型配置。默认推荐使用 Avaya WebAI 内部网关，也可切换为其他 OpenAI 兼容服务。",
        ["Setup.ProviderAvaya"] = "Avaya WebAI（推荐，内部默认）",
        ["Setup.ProviderThirdParty"] = "第三方 OpenAI Compatible 服务（OpenAI / DeepSeek / Ollama 等）",
        ["Setup.AvayaGuideLabel"] = "还没有 API Key？点击下方链接打开 Avaya WebAI 开发者设置页面获取：",
        ["Setup.OpenKeyPage"] = "打开获取 API Key 页面 ↗",
        ["Setup.ThirdPartyGuide"] = "输入任意兼容 OpenAI Chat Completions 协议的 Base URL（例如 https://api.openai.com/v1 或 http://127.0.0.1:11434/v1）。",
        ["Setup.BaseUrl"] = "API Base URL",
        ["Setup.ApiKey"] = "API Key",
        ["Setup.ApiKeyPlaceholderAvaya"] = "粘贴从 webai.avaya.com 复制的 API Key",
        ["Setup.ApiKeyPlaceholderThirdParty"] = "输入 API Key（本地模型或免鉴权网关可留空）",
        ["Setup.Model"] = "模型名称",
        ["Setup.ModelHint"] = "点击右侧「测试并拉取模型」自动获取可选模型，或直接手动输入。",
        ["Setup.TestAndFetch"] = "测试并拉取模型",
        ["Setup.ProxyTip"] = "如需配置独立代理访问网络，可点击下方「代理设置」。",
        ["Setup.OpenProxySettings"] = "代理与高级设置...",
        ["Setup.Skip"] = "稍后配置",
        ["Setup.SaveAndStart"] = "保存并开始使用",
        ["Setup.NeedApiKeyAvaya"] = "请输入 Avaya WebAI 的 API Key，或切换到「第三方 OpenAI Compatible 服务」。",
        ["Setup.NeedModel"] = "请先点击「测试并拉取模型」选择一个模型，或手动填写模型名称。",
        ["Setup.AutoSelectingModel"] = "已自动选择模型：{0}",

        // UpdateWindow
        ["Update.Title"] = "软件更新 - Avaya Translator",
        ["Update.NewVersionHeading"] = "发现新版本 v{0}",
        ["Update.VersionCompare"] = "当前版本：v{0}  →  最新版本：v{1}",
        ["Update.PackageLabel"] = "下载安装包：",
        ["Update.NoReleaseNotes"] = "点击下方「打开 GitHub 发布页」查看完整更新说明，或直接下载最新版安装包。",
        ["Update.OpenReleasePage"] = "打开 GitHub 发布页 ↗",
        ["Update.Close"] = "关闭",
        ["Update.Download"] = "下载到「下载」目录",
        ["Update.CancelDownload"] = "取消下载",
        ["Update.OpenFolder"] = "在文件夹中显示",
        ["Update.Downloading"] = "正在下载安装包...",
        ["Update.DownloadingProgress"] = "正在下载... {0:F0}%",
        ["Update.ReplaceHint"] = "安全提示：请先从右下角托盘退出当前程序，再用下载的新文件替换原 EXE 即可完成升级。"
    };

    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        // MainWindow
        ["Main.UpdateBadge"] = "Update v{0} ↑",
        ["Main.UpdateBadgeTip"] = "Click to view v{0} release notes and download",
        ["Main.CheckingUpdates"] = "Checking for updates...",
        ["Main.Pin"] = "Pin",
        ["Main.PinTip"] = "Keep window always on top",
        ["Main.Settings"] = "Settings",
        ["Main.SettingsTip"] = "Model, proxy, language, hotkey & custom actions",
        ["Main.BadgeTip"] = "Click to open connection & proxy settings",
        ["Main.UnconfiguredModel"] = "Model not set",
        ["Main.ProxyDirect"] = "Direct",
        ["Main.ProxySystem"] = "System Proxy",
        ["Main.ProxyCustom"] = "Proxy {0}://{1}:{2}",
        ["Main.InputTitle"] = "Source Text",
        ["Main.CharCount"] = "{0} chars",
        ["Main.Paste"] = "Paste",
        ["Main.Clear"] = "Clear",
        ["Main.InputPlaceholder"] = "Enter or paste text here, then click an action below or press Ctrl+Enter...",
        ["Main.Ready"] = "Ready",
        ["Main.Stop"] = "Stop",
        ["Main.OutputTitle"] = "Result",
        ["Main.OutputTitleWithAction"] = "Result · {0}",
        ["Main.MarkdownToggle"] = "Format",
        ["Main.MarkdownTip"] = "Toggle formatted Markdown view and plain text view",
        ["Main.UseAsInput"] = "Use as Input",
        ["Main.UseAsInputTip"] = "Move result to source box for chaining another action",
        ["Main.CopyResult"] = "Copy Result",
        ["Main.Copied"] = "Copied ✓",
        ["Main.ReasoningHeader"] = "Reasoning (excluded when copying)",
        ["Main.OutputPlaceholder"] = "Output will stream here in real time.",
        ["Main.AddActionsHint"] = "+ Add Text Actions in Settings",
        ["Main.DefaultActionTip"] = "Default action (triggered by Ctrl+Enter)",
        ["Main.RunActionTip"] = "Run \"{0}\"",
        ["Main.NeedInput"] = "Please enter or paste text first.",
        ["Main.NeedConfig"] = "Please configure API Key and Model first.",
        ["Main.RunningAction"] = "Running \"{0}\"...",
        ["Main.DoneElapsed"] = "Done · {0:F1}s",
        ["Main.Stopped"] = "Stopped",
        ["Main.Failed"] = "Failed: {0}",
        ["Main.CopyFailed"] = "Copy failed. Clipboard is busy.",
        ["Main.SettingsSaved"] = "Settings saved and applied.",
        ["Main.TrayTipWithHotKey"] = "Minimized to system tray with memory trimmed. Press {0} anytime to open.",
        ["Main.TrayTipNoHotKey"] = "Minimized to system tray with memory trimmed. Click the tray icon to restore.",

        // Tray Menu
        ["Tray.ShowWindow"] = "Show Window",
        ["Tray.Settings"] = "Settings...",
        ["Tray.CheckUpdates"] = "Check for Updates...",
        ["Tray.Exit"] = "Exit Avaya Translator",

        // SettingsWindow
        ["Settings.Title"] = "Settings - Avaya Translator",
        ["Settings.TabConnection"] = "Connection & General",
        ["Settings.TabActions"] = "Text Actions & Prompts",
        ["Settings.SectionAi"] = "AI Provider (Defaults to Avaya WebAI; supports any OpenAI-Compatible API)",
        ["Settings.BaseUrl"] = "API Base URL",
        ["Settings.UseAvayaDefault"] = "Avaya Default",
        ["Settings.GetAvayaKey"] = "Get Avaya API Key ↗",
        ["Settings.ResolvedUrl"] = "Resolved endpoint: {0}",
        ["Settings.ApiKey"] = "API Key",
        ["Settings.Show"] = "Show",
        ["Settings.Hide"] = "Hide",
        ["Settings.Model"] = "Model",
        ["Settings.TestAndFetch"] = "Test & Fetch Models",
        ["Settings.Testing"] = "Testing connection...",
        ["Settings.Timeout"] = "Timeout (sec)",
        ["Settings.ApiKeyHint"] = "Optional for local models/gateways; stored locally with Windows DPAPI encryption",
        ["Settings.SectionProxy"] = "Independent Proxy (Applies only to Avaya Translator; never modifies Windows system proxy)",
        ["Settings.ProxyDirect"] = "Direct (Ignore system proxy)",
        ["Settings.ProxySystem"] = "Use system proxy",
        ["Settings.ProxyCustom"] = "Custom proxy",
        ["Settings.ProxyServer"] = "Proxy Server",
        ["Settings.ProxyAuth"] = "Auth (Optional)",
        ["Settings.ProxyUserTip"] = "Proxy username (leave blank if none)",
        ["Settings.ProxyPassTip"] = "Proxy password (leave blank if none)",
        ["Settings.BypassLocal"] = "Bypass proxy for local & intranet addresses (localhost / 127.0.0.1)",
        ["Settings.SectionGeneral"] = "Language, Tray Residency & Hotkey",
        ["Settings.Language"] = "UI Language",
        ["Settings.MinimizeToTray"] = "Hide to system tray and trim memory when closed/minimized (uncheck to stay on taskbar)",
        ["Settings.EnableHotKey"] = "Enable global hotkey:",
        ["Settings.HotKeyHint"] = "Click box and press shortcut keys (e.g. Ctrl+Alt+T)",
        ["Settings.AutoClipboard"] = "Auto-fill clipboard text when opened via global hotkey",
        ["Settings.AutoStart"] = "Start with Windows (current user, no admin required)",
        ["Settings.AutoCheckUpdates"] = "Automatically check for updates silently on startup (every 24h)",
        ["Settings.CurrentVersion"] = "Current version: v{0}",
        ["Settings.CheckUpdatesNow"] = "Check for Updates",
        ["Settings.ViewUpdate"] = "View & Download v{0}",
        ["Settings.ActionsListTitle"] = "Actions (shown in order on main window)",
        ["Settings.Add"] = "+ Add",
        ["Settings.Delete"] = "Delete",
        ["Settings.MoveUp"] = "Move Up",
        ["Settings.MoveDown"] = "Move Down",
        ["Settings.ResetDefaults"] = "Reset Defaults",
        ["Settings.ActionName"] = "Action Name",
        ["Settings.ActionEnabled"] = "Show on main window",
        ["Settings.ActionPrompt"] = "Prompt",
        ["Settings.ActionHint"] = "Tip: Sent as System Prompt by default with your input as the User message. Use {{text}} in the prompt if you want to control exact input placement.",
        ["Settings.FooterPrivacy"] = "Settings stored locally in %LOCALAPPDATA%\\AvayaTranslator. Text history is never saved to disk.",
        ["Settings.Cancel"] = "Cancel",
        ["Settings.Save"] = "Save & Apply",
        ["Settings.NewActionName"] = "Custom Action",
        ["Settings.NewActionPrompt"] = "Process the user's text according to the instructions and output only the final result.",
        ["Settings.ResetConfirmTitle"] = "Reset Default Actions",
        ["Settings.ResetConfirmBody"] = "Reset to the 3 built-in default actions? Your custom actions will be replaced.",
        ["Settings.ValidationTitle"] = "Validation",
        ["Settings.ProxyValidationTitle"] = "Proxy Validation",
        ["Settings.HotKeyValidationTitle"] = "Hotkey Validation",
        ["Settings.HotKeyInvalid"] = "Invalid hotkey format. Press a key combo (e.g. Ctrl+Alt+T) or disable the hotkey.",
        ["Settings.ActionValidationTitle"] = "Action Validation",
        ["Settings.ActionEmptyError"] = "Please keep at least one action with a non-empty name.",

        // First-Run ApiSetupWindow
        ["Setup.Title"] = "Welcome to Avaya Translator - AI Setup",
        ["Setup.Heading"] = "Configure AI Service",
        ["Setup.Subheading"] = "No AI configuration was detected yet. Avaya WebAI is pre-selected by default, or you can use any third-party OpenAI-compatible provider.",
        ["Setup.ProviderAvaya"] = "Avaya WebAI (Recommended, Internal Default)",
        ["Setup.ProviderThirdParty"] = "Third-Party OpenAI-Compatible Provider (OpenAI / DeepSeek / Ollama, etc.)",
        ["Setup.AvayaGuideLabel"] = "Need an API Key? Open Avaya WebAI Developer Settings to generate and copy one:",
        ["Setup.OpenKeyPage"] = "Open API Key Page ↗",
        ["Setup.ThirdPartyGuide"] = "Enter any OpenAI Chat Completions compatible Base URL (e.g. https://api.openai.com/v1 or http://127.0.0.1:11434/v1).",
        ["Setup.BaseUrl"] = "API Base URL",
        ["Setup.ApiKey"] = "API Key",
        ["Setup.ApiKeyPlaceholderAvaya"] = "Paste your API Key from webai.avaya.com",
        ["Setup.ApiKeyPlaceholderThirdParty"] = "Enter API Key (optional for local/no-auth gateways)",
        ["Setup.Model"] = "Model",
        ["Setup.ModelHint"] = "Click \"Test & Fetch Models\" to populate available models, or type a model name.",
        ["Setup.TestAndFetch"] = "Test & Fetch Models",
        ["Setup.ProxyTip"] = "Need an independent proxy to reach the API? Open Proxy & Advanced Settings below.",
        ["Setup.OpenProxySettings"] = "Proxy & Advanced...",
        ["Setup.Skip"] = "Skip for Now",
        ["Setup.SaveAndStart"] = "Save & Start",
        ["Setup.NeedApiKeyAvaya"] = "Please enter your Avaya WebAI API Key, or switch to a Third-Party OpenAI-Compatible Provider.",
        ["Setup.NeedModel"] = "Please click \"Test & Fetch Models\" to pick a model, or enter a model name.",
        ["Setup.AutoSelectingModel"] = "Auto-selected model: {0}",

        // UpdateWindow
        ["Update.Title"] = "Software Update - Avaya Translator",
        ["Update.NewVersionHeading"] = "New Version Available: v{0}",
        ["Update.VersionCompare"] = "Current: v{0}  →  Latest: v{1}",
        ["Update.PackageLabel"] = "Package:",
        ["Update.NoReleaseNotes"] = "Open the GitHub Release page for full release notes, or download the latest package directly.",
        ["Update.OpenReleasePage"] = "Open Release Page ↗",
        ["Update.Close"] = "Close",
        ["Update.Download"] = "Download to Downloads",
        ["Update.CancelDownload"] = "Cancel Download",
        ["Update.OpenFolder"] = "Show in Folder",
        ["Update.Downloading"] = "Downloading package...",
        ["Update.DownloadingProgress"] = "Downloading... {0:F0}%",
        ["Update.ReplaceHint"] = "Tip: Exit Avaya Translator from the system tray, then replace the old EXE with the downloaded file."
    };
}
