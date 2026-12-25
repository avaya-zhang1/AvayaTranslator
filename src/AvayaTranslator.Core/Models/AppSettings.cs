using System.Text.Json.Serialization;

namespace AvayaTranslator.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProxyMode
{
    Direct,
    System,
    Custom
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProxyProtocol
{
    Http,
    Https,
    Socks5
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppThemeMode
{
    System,
    Light,
    Dark
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AppFontSizePreset
{
    Small,
    Normal,
    Large,
    ExtraLarge
}

public sealed class AppSettings
{
    public const string DefaultAvayaBaseUrl = "https://gateway.webai.avaya.com/v1";
    public const string AvayaApiKeyGuideUrl = "https://webai.avaya.com/settings/developer";
    public const int MinHistoryMaxCount = 0;
    public const int MaxHistoryMaxCount = 20;
    public const int DefaultHistoryMaxCount = 20;

    public string BaseUrl { get; set; } = DefaultAvayaBaseUrl;

    [JsonIgnore]
    public string ApiKey { get; set; } = string.Empty;

    public string EncryptedApiKey { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = 90;

    public ProxyMode ProxyMode { get; set; } = ProxyMode.System;

    public ProxyProtocol ProxyProtocol { get; set; } = ProxyProtocol.Http;

    public string ProxyHost { get; set; } = "127.0.0.1";

    public int ProxyPort { get; set; } = 7890;

    public string ProxyUsername { get; set; } = string.Empty;

    [JsonIgnore]
    public string ProxyPassword { get; set; } = string.Empty;

    public string EncryptedProxyPassword { get; set; } = string.Empty;

    public bool BypassProxyOnLocal { get; set; } = true;

    /// <summary>
    /// True: 关闭或最小化时隐藏到右下角系统托盘；False: 常驻任务栏。
    /// </summary>
    public bool MinimizeToTray { get; set; } = true;

    public bool GlobalHotKeyEnabled { get; set; } = true;

    public string GlobalHotKey { get; set; } = "Ctrl+Alt+T";

    public bool AutoReadClipboardOnHotKey { get; set; } = true;

    public bool StartWithWindows { get; set; } = false;

    public bool AlwaysOnTop { get; set; } = false;

    public bool RenderMarkdown { get; set; } = true;

    public string LastActionId { get; set; } = string.Empty;

    /// <summary>
    /// 界面语言："zh-CN" 或 "en-US"
    /// </summary>
    public string UiLanguage { get; set; } = "zh-CN";

    /// <summary>
    /// 是否已完成首次 AI 配置引导
    /// </summary>
    public bool HasCompletedInitialSetup { get; set; } = false;

    /// <summary>
    /// 是否自动后台检查新版本（每 24 小时最多一次）
    /// </summary>
    public bool AutoCheckUpdates { get; set; } = true;

    public DateTimeOffset? LastUpdateCheckUtc { get; set; }

    /// <summary>
    /// 界面主题：跟随系统 / 浅色 / 深色
    /// </summary>
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    /// <summary>
    /// 字体大小预设：小 / 正常 / 大 / 特大
    /// </summary>
    public AppFontSizePreset FontSizePreset { get; set; } = AppFontSizePreset.Normal;

    /// <summary>
    /// 保留最近 N 次操作历史（范围 0~20，0 表示关闭）
    /// </summary>
    public int HistoryMaxCount { get; set; } = DefaultHistoryMaxCount;

    /// <summary>
    /// True: 使用 Windows DPAPI 本地加密保存历史（跨重启保留）；False: 仅本次会话内存保存
    /// </summary>
    public bool PersistHistory { get; set; } = true;

    public static int ClampHistoryMaxCount(int value)
    {
        return Math.Clamp(value, MinHistoryMaxCount, MaxHistoryMaxCount);
    }

    public bool IsEnglishUi => string.Equals(UiLanguage, "en-US", StringComparison.OrdinalIgnoreCase);

    public bool IsAvayaGateway =>
        !string.IsNullOrWhiteSpace(BaseUrl) &&
        BaseUrl.Contains("avaya.com", StringComparison.OrdinalIgnoreCase);

    public bool NeedsInitialSetup()
    {
        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            return true;
        }

        if (IsAvayaGateway && string.IsNullOrWhiteSpace(ApiKey))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(Model))
        {
            return true;
        }

        return false;
    }

    public AppSettings Clone()
    {
        return new AppSettings
        {
            BaseUrl = BaseUrl,
            ApiKey = ApiKey,
            EncryptedApiKey = EncryptedApiKey,
            Model = Model,
            TimeoutSeconds = TimeoutSeconds,
            ProxyMode = ProxyMode,
            ProxyProtocol = ProxyProtocol,
            ProxyHost = ProxyHost,
            ProxyPort = ProxyPort,
            ProxyUsername = ProxyUsername,
            ProxyPassword = ProxyPassword,
            EncryptedProxyPassword = EncryptedProxyPassword,
            BypassProxyOnLocal = BypassProxyOnLocal,
            MinimizeToTray = MinimizeToTray,
            GlobalHotKeyEnabled = GlobalHotKeyEnabled,
            GlobalHotKey = GlobalHotKey,
            AutoReadClipboardOnHotKey = AutoReadClipboardOnHotKey,
            StartWithWindows = StartWithWindows,
            AlwaysOnTop = AlwaysOnTop,
            RenderMarkdown = RenderMarkdown,
            LastActionId = LastActionId,
            UiLanguage = UiLanguage,
            HasCompletedInitialSetup = HasCompletedInitialSetup,
            AutoCheckUpdates = AutoCheckUpdates,
            LastUpdateCheckUtc = LastUpdateCheckUtc,
            ThemeMode = ThemeMode,
            FontSizePreset = FontSizePreset,
            HistoryMaxCount = ClampHistoryMaxCount(HistoryMaxCount),
            PersistHistory = PersistHistory
        };
    }

    public string GetNetworkFingerprint()
    {
        return string.Join("|",
            ProxyMode,
            ProxyProtocol,
            ProxyHost?.Trim(),
            ProxyPort,
            ProxyUsername?.Trim(),
            ProxyPassword,
            BypassProxyOnLocal,
            TimeoutSeconds);
    }
}
