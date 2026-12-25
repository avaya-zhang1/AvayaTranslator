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

public sealed class AppSettings
{
    public const string DefaultAvayaBaseUrl = "https://gateway.webai.avaya.com/v1";
    public const string AvayaApiKeyGuideUrl = "https://webai.avaya.com/settings/developer";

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
            LastUpdateCheckUtc = LastUpdateCheckUtc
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
