using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AvayaTranslator.Core.Services;
using AvayaTranslator.Services;

namespace AvayaTranslator;

public partial class App : Application
{
    private SingleInstanceManager? _singleInstance;
    private TrayIconService? _trayIcon;
    private OpenAiCompatibleClient? _aiClient;
    private HistoryService? _historyService;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 纯文本与表单工具无需加载整套 Direct3D9 显卡驱动/着色器编译栈，可大幅降低常驻内存与线程数
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        base.OnStartup(e);

        _singleInstance = new SingleInstanceManager();
        if (!_singleInstance.TryAcquireOrSignalExisting())
        {
            Shutdown(0);
            return;
        }

        var settingsService = new SettingsService();
        var settings = settingsService.LoadSettings();
        L.SetLanguage(settings.UiLanguage);
        ThemeService.ApplyTheme(settings.ThemeMode);
        ThemeService.ApplyFontSize(settings.FontSizePreset);
        ThemeService.StartSystemThemeWatcher();

        _historyService = new HistoryService(settingsService.ConfigDirectory);
        var actions = settingsService.LoadActions();
        _aiClient = new OpenAiCompatibleClient();
        var updateService = new UpdateService();

        _mainWindow = new MainWindow(settingsService, _historyService, _aiClient, updateService, settings, actions);
        MainWindow = _mainWindow;

        _trayIcon = new TrayIconService();
        _trayIcon.ToggleWindowRequested += (_, _) => _mainWindow.ToggleVisibilityFromTray();
        _trayIcon.OpenSettingsRequested += (_, _) => _mainWindow.OpenSettingsFromTray();
        _trayIcon.CheckUpdatesRequested += (_, _) => _mainWindow.CheckUpdatesFromTray();
        _trayIcon.ExitRequested += (_, _) => ExitApplication();

        _mainWindow.TrayBalloonRequested += (_, args) => _trayIcon.ShowBalloonTip(args.Title, args.Message);

        _singleInstance.StartListening(() =>
        {
            Dispatcher.BeginInvoke(() => _mainWindow.ShowAndActivate(readClipboard: false));
        });

        var startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (startMinimized && settings.MinimizeToTray && !settings.NeedsInitialSetup())
        {
            _mainWindow.InitializeHiddenForTray();
        }
        else
        {
            _mainWindow.Show();
        }
    }

    private void ExitApplication()
    {
        _mainWindow?.PrepareForExit();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeService.StopSystemThemeWatcher();
        _trayIcon?.Dispose();
        _aiClient?.Dispose();
        _historyService?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
