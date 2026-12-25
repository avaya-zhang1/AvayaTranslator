using System.Text.Encodings.Web;
using System.Text.Json;
using AvayaTranslator.Core.Models;

namespace AvayaTranslator.Core.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string ConfigDirectory { get; }
    public string SettingsFilePath => Path.Combine(ConfigDirectory, "settings.json");
    public string ActionsFilePath => Path.Combine(ConfigDirectory, "actions.json");

    public SettingsService(string? configDirectory = null)
    {
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AvayaTranslator")
            : configDirectory;
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFilePath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(SettingsFilePath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            settings.ApiKey = CredentialProtector.Unprotect(settings.EncryptedApiKey);
            settings.ProxyPassword = CredentialProtector.Unprotect(settings.EncryptedProxyPassword);
            settings.TimeoutSeconds = Math.Clamp(settings.TimeoutSeconds, 10, 600);
            settings.ProxyPort = Math.Clamp(settings.ProxyPort, 1, 65535);
            settings.HistoryMaxCount = AppSettings.ClampHistoryMaxCount(settings.HistoryMaxCount);
            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var toSave = settings.Clone();
        toSave.HistoryMaxCount = AppSettings.ClampHistoryMaxCount(toSave.HistoryMaxCount);
        toSave.EncryptedApiKey = CredentialProtector.Protect(toSave.ApiKey);
        toSave.EncryptedProxyPassword = CredentialProtector.Protect(toSave.ProxyPassword);

        var json = JsonSerializer.Serialize(toSave, JsonOptions);
        WriteAtomic(SettingsFilePath, json);
    }

    public List<TextAction> LoadActions()
    {
        try
        {
            if (!File.Exists(ActionsFilePath))
            {
                var defaults = TextAction.CreateDefaults();
                SaveActions(defaults);
                return defaults;
            }

            var json = File.ReadAllText(ActionsFilePath);
            var actions = JsonSerializer.Deserialize<List<TextAction>>(json, JsonOptions);
            if (actions is null || actions.Count == 0)
            {
                return TextAction.CreateDefaults();
            }

            foreach (var action in actions)
            {
                if (string.IsNullOrWhiteSpace(action.Id))
                {
                    action.Id = Guid.NewGuid().ToString("N")[..8];
                }
            }

            return actions;
        }
        catch
        {
            return TextAction.CreateDefaults();
        }
    }

    public void SaveActions(List<TextAction> actions)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var json = JsonSerializer.Serialize(actions, JsonOptions);
        WriteAtomic(ActionsFilePath, json);
    }

    private static void WriteAtomic(string filePath, string content)
    {
        var tempPath = filePath + ".tmp";
        File.WriteAllText(tempPath, content);
        File.Move(tempPath, filePath, overwrite: true);
    }
}
