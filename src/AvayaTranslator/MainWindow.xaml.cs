using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AvayaTranslator.Core.Models;
using AvayaTranslator.Core.Services;
using AvayaTranslator.Services;

namespace AvayaTranslator;

public readonly record struct TrayBalloonArgs(string Title, string Message);

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly OpenAiCompatibleClient _aiClient;
    private readonly UpdateService _updateService;
    private readonly GlobalHotKeyManager _hotKeyManager = new();
    private readonly MemoryTrimService _memoryTrimService = new();
    private readonly DispatcherTimer _renderTimer;
    private readonly StringBuilder _answerBuilder = new();
    private readonly StringBuilder _reasoningBuilder = new();

    private AppSettings _settings;
    private List<TextAction> _actions;
    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _updateCheckCts;
    private UpdateCheckResult? _availableUpdate;
    private TextAction? _lastOutputAction;
    private bool _isExiting;
    private bool _isStreaming;
    private bool _outputDirty;
    private bool _shownTrayTipThisSession;
    private bool _hotKeyAttached;
    private bool _initialSetupChecked;
    private bool _autoUpdateCheckScheduled;

    public event EventHandler<TrayBalloonArgs>? TrayBalloonRequested;

    public MainWindow(
        SettingsService settingsService,
        OpenAiCompatibleClient aiClient,
        UpdateService updateService,
        AppSettings settings,
        List<TextAction> actions)
    {
        InitializeComponent();

        _settingsService = settingsService;
        _aiClient = aiClient;
        _updateService = updateService;
        _settings = settings;
        _actions = actions;

        _renderTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(65)
        };
        _renderTimer.Tick += (_, _) =>
        {
            if (_outputDirty)
            {
                FlushOutputToUi();
            }
        };

        _hotKeyManager.HotKeyPressed += (_, _) =>
        {
            Dispatcher.BeginInvoke(() => ShowAndActivate(readClipboard: _settings.AutoReadClipboardOnHotKey));
        };

        ApplyLocalization();
        ApplySettingsToUi();
        RebuildActionButtons();
        SetStatus(L.Get("Main.Ready"));
    }

    public void InitializeHiddenForTray()
    {
        ShowInTaskbar = false;
        AttachAndRegisterHotKey();
        _memoryTrimService.ScheduleTrim(400);
        ScheduleAutoUpdateCheck();
    }

    public void PrepareForExit()
    {
        _isExiting = true;
        _activeCts?.Cancel();
        _activeCts?.Dispose();
        _updateCheckCts?.Cancel();
        _updateCheckCts?.Dispose();
        _renderTimer.Stop();
        _memoryTrimService.Dispose();
        _hotKeyManager.Dispose();
    }

    public static string GetCurrentAppVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
        {
            return UpdateService.NormalizeVersionDisplay(infoVer);
        }

        var ver = asm.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "1.0.0";
    }

    public void ToggleVisibilityFromTray()
    {
        if (IsVisible && WindowState != WindowState.Minimized && IsActive)
        {
            if (_settings.MinimizeToTray)
            {
                HideToTray(showTip: false);
            }
            else
            {
                WindowState = WindowState.Minimized;
            }
        }
        else
        {
            ShowAndActivate(readClipboard: false);
        }
    }

    public void OpenSettingsFromTray()
    {
        ShowAndActivate(readClipboard: false);
        OpenSettingsDialog();
    }

    public async void CheckUpdatesFromTray()
    {
        try
        {
            ShowAndActivate(readClipboard: false);
            await RunManualUpdateCheckAsync();
        }
        catch
        {
        }
    }

    public void ShowAndActivate(bool readClipboard)
    {
        _memoryTrimService.CancelPendingTrim();
        ShowInTaskbar = true;

        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        // 确保窗口从后台可靠置前
        var wasTopmost = Topmost;
        Topmost = true;
        Activate();
        Topmost = wasTopmost;

        if (readClipboard)
        {
            TryPopulateFromClipboard();
        }

        InputTextBox.Focus();
        InputTextBox.CaretIndex = InputTextBox.Text.Length;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        AttachAndRegisterHotKey();
    }

    private void Window_ContentRendered(object? sender, EventArgs e)
    {
        if (!_initialSetupChecked)
        {
            _initialSetupChecked = true;
            if (_settings.NeedsInitialSetup())
            {
                OpenInitialSetupDialog();
            }
        }

        ScheduleAutoUpdateCheck();
    }

    private void ScheduleAutoUpdateCheck()
    {
        if (_autoUpdateCheckScheduled || !_settings.AutoCheckUpdates)
        {
            return;
        }

        if (_settings.LastUpdateCheckUtc.HasValue &&
            DateTimeOffset.UtcNow - _settings.LastUpdateCheckUtc.Value < TimeSpan.FromHours(24))
        {
            return;
        }

        _autoUpdateCheckScheduled = true;
        _updateCheckCts?.Cancel();
        _updateCheckCts?.Dispose();
        var cts = new CancellationTokenSource();
        _updateCheckCts = cts;
        var token = cts.Token;
        var settingsSnapshot = _settings.Clone();

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4), token);
                var result = await _updateService.CheckForUpdatesAsync(settingsSnapshot, GetCurrentAppVersion(), token);
                if (!result.Success || token.IsCancellationRequested || _isExiting)
                {
                    return;
                }

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isExiting || token.IsCancellationRequested)
                    {
                        return;
                    }

                    _settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
                    try
                    {
                        _settingsService.SaveSettings(_settings);
                    }
                    catch
                    {
                    }

                    if (result.HasUpdate)
                    {
                        ApplyAvailableUpdate(result);
                    }
                });
            }
            catch
            {
                // 静默后台检查失败不打扰用户
            }
        }, token);
    }

    private async Task RunManualUpdateCheckAsync()
    {
        if (!_isStreaming)
        {
            SetStatus(L.Get("Main.CheckingUpdates"));
        }

        _updateCheckCts?.Cancel();
        _updateCheckCts?.Dispose();
        var cts = new CancellationTokenSource();
        _updateCheckCts = cts;
        var settingsSnapshot = _settings.Clone();

        var result = await _updateService.CheckForUpdatesAsync(settingsSnapshot, GetCurrentAppVersion(), cts.Token);
        if (_isExiting || cts != _updateCheckCts || cts.IsCancellationRequested)
        {
            return;
        }

        if (result.Success)
        {
            _settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            try
            {
                _settingsService.SaveSettings(_settings);
            }
            catch
            {
            }
        }

        if (!_isStreaming)
        {
            SetStatus(result.Message, isError: !result.Success);
        }

        if (result.Success && result.HasUpdate)
        {
            ApplyAvailableUpdate(result);
            OpenUpdateWindow(result);
        }
    }

    private void ApplyAvailableUpdate(UpdateCheckResult result)
    {
        _availableUpdate = result;
        UpdateBadgeText.Text = L.Format("Main.UpdateBadge", result.LatestVersion);
        UpdateBadgeButton.ToolTip = L.Format("Main.UpdateBadgeTip", result.LatestVersion);
        UpdateBadgeButton.Visibility = Visibility.Visible;
    }

    private void UpdateBadgeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is not null)
        {
            OpenUpdateWindow(_availableUpdate);
        }
    }

    private void OpenUpdateWindow(UpdateCheckResult release)
    {
        var dialog = new UpdateWindow(_settings, _updateService, release)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void OpenInitialSetupDialog()
    {
        _hotKeyManager.Unregister();

        var setupDialog = new ApiSetupWindow(_settings, _aiClient)
        {
            Owner = this
        };

        var result = setupDialog.ShowDialog();
        if (result == true)
        {
            _settings = setupDialog.UpdatedSettings;
            L.SetLanguage(_settings.UiLanguage);
            _settingsService.SaveSettings(_settings);

            ApplyLocalization();
            ApplySettingsToUi();
            RebuildActionButtons();

            if (setupDialog.OpenFullSettingsRequested)
            {
                OpenSettingsDialog(initialTabIndex: 0);
                return;
            }

            SetStatus(L.Get("Main.SettingsSaved"));
        }
        else
        {
            // 用户如果在首次引导窗口中切换了语言，也同步保留语言偏好
            if (!string.Equals(_settings.UiLanguage, setupDialog.UpdatedSettings.UiLanguage, StringComparison.OrdinalIgnoreCase))
            {
                _settings.UiLanguage = setupDialog.UpdatedSettings.UiLanguage;
                L.SetLanguage(_settings.UiLanguage);
                _settingsService.SaveSettings(_settings);
                ApplyLocalization();
                ApplySettingsToUi();
                RebuildActionButtons();
            }
        }

        AttachAndRegisterHotKey();
    }

    private void AttachAndRegisterHotKey()
    {
        if (!_hotKeyAttached)
        {
            _hotKeyManager.Attach(this);
            _hotKeyAttached = true;
        }

        var (ok, err) = _hotKeyManager.Register(_settings.GlobalHotKeyEnabled, _settings.GlobalHotKey);
        if (!ok && !string.IsNullOrWhiteSpace(err))
        {
            SetStatus(err, isError: true);
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        e.Cancel = true;
        if (_settings.MinimizeToTray)
        {
            HideToTray(showTip: true);
        }
        else
        {
            ShowInTaskbar = true;
            WindowState = WindowState.Minimized;
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _settings.MinimizeToTray && !_isExiting)
        {
            HideToTray(showTip: false);
        }
    }

    private void HideToTray(bool showTip)
    {
        ShowInTaskbar = false;
        Hide();

        // 隐藏到托盘后压缩堆并裁剪工作集，大幅压低后台常驻内存
        _memoryTrimService.ScheduleTrim(350);

        if (showTip && !_shownTrayTipThisSession)
        {
            _shownTrayTipThisSession = true;
            var tip = _settings.GlobalHotKeyEnabled && !string.IsNullOrWhiteSpace(_settings.GlobalHotKey)
                ? L.Format("Main.TrayTipWithHotKey", _settings.GlobalHotKey)
                : L.Get("Main.TrayTipNoHotKey");
            TrayBalloonRequested?.Invoke(this, new TrayBalloonArgs("Avaya Translator", tip));
        }
    }

    private void ApplyLocalization()
    {
        LangSwitchButton.Content = L.IsEnglish ? "中文" : "EN";
        PinToggleButton.Content = L.Get("Main.Pin");
        PinToggleButton.ToolTip = L.Get("Main.PinTip");
        SettingsButton.Content = L.Get("Main.Settings");
        SettingsButton.ToolTip = L.Get("Main.SettingsTip");
        ConfigBadgeButton.ToolTip = L.Get("Main.BadgeTip");

        InputTitleText.Text = L.Get("Main.InputTitle");
        InputCharCountText.Text = L.Format("Main.CharCount", InputTextBox.Text.Length);
        PasteInputButton.Content = L.Get("Main.Paste");
        ClearInputButton.Content = L.Get("Main.Clear");
        InputPlaceholderText.Text = L.Get("Main.InputPlaceholder");
        CancelButton.Content = L.Get("Main.Stop");

        OutputTitleText.Text = _lastOutputAction is null
            ? L.Get("Main.OutputTitle")
            : L.Format("Main.OutputTitleWithAction", _lastOutputAction.GetDisplayName(L.IsEnglish));
        MarkdownToggleButton.Content = L.Get("Main.MarkdownToggle");
        MarkdownToggleButton.ToolTip = L.Get("Main.MarkdownTip");
        UseAsInputButton.Content = L.Get("Main.UseAsInput");
        UseAsInputButton.ToolTip = L.Get("Main.UseAsInputTip");
        CopyResultButton.Content = L.Get("Main.CopyResult");
        ReasoningExpander.Header = L.Get("Main.ReasoningHeader");
        OutputPlaceholderText.Text = L.Get("Main.OutputPlaceholder");

        if (_availableUpdate is not null)
        {
            UpdateBadgeText.Text = L.Format("Main.UpdateBadge", _availableUpdate.LatestVersion);
            UpdateBadgeButton.ToolTip = L.Format("Main.UpdateBadgeTip", _availableUpdate.LatestVersion);
        }

        UpdateConfigBadge();
    }

    private void ApplySettingsToUi()
    {
        Topmost = _settings.AlwaysOnTop;
        PinToggleButton.IsChecked = _settings.AlwaysOnTop;
        MarkdownToggleButton.IsChecked = _settings.RenderMarkdown;
        UpdateOutputViewerMode();
        UpdateConfigBadge();
    }

    private void UpdateConfigBadge()
    {
        var model = string.IsNullOrWhiteSpace(_settings.Model)
            ? L.Get("Main.UnconfiguredModel")
            : _settings.Model.Trim();

        var proxyLabel = _settings.ProxyMode switch
        {
            ProxyMode.Direct => L.Get("Main.ProxyDirect"),
            ProxyMode.Custom => L.Format("Main.ProxyCustom",
                _settings.ProxyProtocol.ToString().ToLowerInvariant(),
                _settings.ProxyHost,
                _settings.ProxyPort),
            _ => L.Get("Main.ProxySystem")
        };

        ConfigBadgeText.Text = $"{model} · {proxyLabel}";
    }

    private void RebuildActionButtons()
    {
        ActionsWrapPanel.Children.Clear();
        var enabledActions = _actions.Where(a => a.IsEnabled && !string.IsNullOrWhiteSpace(a.Name)).ToList();

        if (enabledActions.Count == 0)
        {
            var hintBtn = new Button
            {
                Content = L.Get("Main.AddActionsHint"),
                Style = (Style)FindResource("ActionButtonStyle"),
                Margin = new Thickness(0, 0, 8, 6)
            };
            hintBtn.Click += (_, _) => OpenSettingsDialog(initialTabIndex: 1);
            ActionsWrapPanel.Children.Add(hintBtn);
            return;
        }

        var defaultActionId = enabledActions.Any(a => a.Id == _settings.LastActionId)
            ? _settings.LastActionId
            : enabledActions[0].Id;

        foreach (var action in enabledActions)
        {
            var isPrimary = action.Id == defaultActionId;
            var displayName = action.GetDisplayName(L.IsEnglish);
            var btn = new Button
            {
                Content = displayName,
                Tag = action,
                Style = (Style)FindResource(isPrimary ? "PrimaryButtonStyle" : "ActionButtonStyle"),
                Margin = new Thickness(0, 0, 8, 6),
                IsEnabled = !_isStreaming,
                ToolTip = isPrimary ? L.Get("Main.DefaultActionTip") : L.Format("Main.RunActionTip", displayName)
            };
            btn.Click += ActionButton_Click;
            ActionsWrapPanel.Children.Add(btn);
        }
    }

    private async void ActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TextAction action })
        {
            await RunActionAsync(action);
        }
    }

    private async Task RunActionAsync(TextAction action)
    {
        if (_isStreaming)
        {
            return;
        }

        if (_settings.NeedsInitialSetup())
        {
            SetStatus(L.Get("Main.NeedConfig"), isError: true);
            OpenInitialSetupDialog();
            return;
        }

        var inputText = InputTextBox.Text;
        if (string.IsNullOrWhiteSpace(inputText))
        {
            SetStatus(L.Get("Main.NeedInput"), isError: true);
            InputTextBox.Focus();
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.BaseUrl) || string.IsNullOrWhiteSpace(_settings.Model))
        {
            SetStatus(L.Get("Main.NeedConfig"), isError: true);
            OpenSettingsDialog(initialTabIndex: 0);
            return;
        }

        if (_settings.LastActionId != action.Id)
        {
            _settings.LastActionId = action.Id;
            try
            {
                _settingsService.SaveSettings(_settings);
            }
            catch
            {
            }
        }

        _activeCts?.Cancel();
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;

        _answerBuilder.Clear();
        _reasoningBuilder.Clear();
        _outputDirty = false;
        _lastOutputAction = action;
        var displayName = action.GetDisplayName(L.IsEnglish);
        ReasoningExpander.Visibility = Visibility.Collapsed;
        ReasoningExpander.IsExpanded = false;
        ReasoningTextBox.Clear();
        OutputTitleText.Text = L.Format("Main.OutputTitleWithAction", displayName);
        FlushOutputToUi();

        SetStreamingState(true, L.Format("Main.RunningAction", displayName));
        _renderTimer.Start();
        var sw = Stopwatch.StartNew();

        try
        {
            await _aiClient.StreamActionAsync(
                _settings,
                action,
                inputText,
                chunk =>
                {
                    lock (_answerBuilder)
                    {
                        if (!string.IsNullOrEmpty(chunk.AnswerDelta))
                        {
                            _answerBuilder.Append(chunk.AnswerDelta);
                        }

                        if (!string.IsNullOrEmpty(chunk.ReasoningDelta))
                        {
                            _reasoningBuilder.Append(chunk.ReasoningDelta);
                        }

                        _outputDirty = true;
                    }
                },
                ct);

            sw.Stop();
            _renderTimer.Stop();
            FlushOutputToUi();
            SetStreamingState(false, L.Format("Main.DoneElapsed", sw.Elapsed.TotalSeconds));
        }
        catch (OperationCanceledException)
        {
            _renderTimer.Stop();
            FlushOutputToUi();
            SetStreamingState(false, L.Get("Main.Stopped"));
        }
        catch (OpenAiClientException ex)
        {
            _renderTimer.Stop();
            FlushOutputToUi();
            SetStreamingState(false, ex.Message, isError: true);
        }
        catch (Exception ex)
        {
            _renderTimer.Stop();
            FlushOutputToUi();
            SetStreamingState(false, L.Format("Main.Failed", ex.Message), isError: true);
        }
    }

    private void FlushOutputToUi()
    {
        string answer;
        string reasoning;
        lock (_answerBuilder)
        {
            answer = _answerBuilder.ToString();
            reasoning = _reasoningBuilder.ToString();
            _outputDirty = false;
        }

        if (!string.IsNullOrEmpty(reasoning))
        {
            ReasoningExpander.Visibility = Visibility.Visible;
            ReasoningTextBox.Text = reasoning;
        }

        OutputPlaceholderText.Visibility = string.IsNullOrEmpty(answer) ? Visibility.Visible : Visibility.Collapsed;
        PlainOutputTextBox.Text = answer;

        if (_settings.RenderMarkdown)
        {
            MarkdownViewer.Document = MarkdownFlowRenderer.Render(answer);
        }
    }

    private void SetStreamingState(bool streaming, string status, bool isError = false)
    {
        _isStreaming = streaming;
        CancelButton.Visibility = streaming ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(status, isError);
        RebuildActionButtons();
    }

    private void SetStatus(string text, bool isError = false)
    {
        StatusTextBlock.Text = text;
        StatusTextBlock.ToolTip = text;
        StatusTextBlock.Foreground = isError
            ? (Brush)FindResource("BrandRedBrush")
            : (Brush)FindResource("TextSecondaryBrush");
    }

    private void LangSwitchButton_Click(object sender, RoutedEventArgs e)
    {
        var next = L.IsEnglish ? L.ZhCn : L.EnUs;
        _settings.UiLanguage = next;
        L.SetLanguage(next);
        try
        {
            _settingsService.SaveSettings(_settings);
        }
        catch
        {
        }

        ApplyLocalization();
        RebuildActionButtons();
        if (!_isStreaming)
        {
            SetStatus(L.Get("Main.Ready"));
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
    }

    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var len = InputTextBox.Text.Length;
        InputCharCountText.Text = L.Format("Main.CharCount", len);
        InputPlaceholderText.Visibility = len == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PasteInputButton_Click(object sender, RoutedEventArgs e)
    {
        TryPopulateFromClipboard();
        InputTextBox.Focus();
    }

    private void ClearInputButton_Click(object sender, RoutedEventArgs e)
    {
        InputTextBox.Clear();
        InputTextBox.Focus();
    }

    private void TryPopulateFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                var clip = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(clip))
                {
                    InputTextBox.Text = clip;
                    InputTextBox.CaretIndex = clip.Length;
                }
            }
        }
        catch
        {
        }
    }

    private async void CopyResultButton_Click(object sender, RoutedEventArgs e)
    {
        string text;
        lock (_answerBuilder)
        {
            text = _answerBuilder.ToString();
        }

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            CopyResultButton.Content = L.Get("Main.Copied");
            await Task.Delay(1400);
            CopyResultButton.Content = L.Get("Main.CopyResult");
        }
        catch
        {
            SetStatus(L.Get("Main.CopyFailed"), isError: true);
        }
    }

    private void UseAsInputButton_Click(object sender, RoutedEventArgs e)
    {
        string text;
        lock (_answerBuilder)
        {
            text = _answerBuilder.ToString();
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        InputTextBox.Text = text;
        InputTextBox.CaretIndex = text.Length;
        InputTextBox.Focus();
    }

    private void PinToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.AlwaysOnTop = PinToggleButton.IsChecked == true;
        Topmost = _settings.AlwaysOnTop;
        try
        {
            _settingsService.SaveSettings(_settings);
        }
        catch
        {
        }
    }

    private void MarkdownToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.RenderMarkdown = MarkdownToggleButton.IsChecked == true;
        UpdateOutputViewerMode();
        FlushOutputToUi();
        try
        {
            _settingsService.SaveSettings(_settings);
        }
        catch
        {
        }
    }

    private void UpdateOutputViewerMode()
    {
        MarkdownViewer.Visibility = _settings.RenderMarkdown ? Visibility.Visible : Visibility.Collapsed;
        PlainOutputTextBox.Visibility = _settings.RenderMarkdown ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsDialog(initialTabIndex: 0);
    }

    private void OpenSettingsDialog(int initialTabIndex = 0)
    {
        _hotKeyManager.Unregister();

        var dialog = new SettingsWindow(_settings, _actions, _aiClient, _updateService, GetCurrentAppVersion(), initialTabIndex)
        {
            Owner = this
        };

        var saved = dialog.ShowDialog() == true;
        if (dialog.DiscoveredUpdate is { Success: true, HasUpdate: true } foundUpdate)
        {
            ApplyAvailableUpdate(foundUpdate);
        }
        if (saved)
        {
            _settings = dialog.UpdatedSettings;
            _actions = dialog.UpdatedActions;
            L.SetLanguage(_settings.UiLanguage);
            _settingsService.SaveSettings(_settings);
            _settingsService.SaveActions(_actions);
            AutoStartService.SetEnabled(_settings.StartWithWindows);

            ApplyLocalization();
            ApplySettingsToUi();
            RebuildActionButtons();
            SetStatus(L.Get("Main.SettingsSaved"));
        }

        AttachAndRegisterHotKey();
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            var enabled = _actions.Where(a => a.IsEnabled && !string.IsNullOrWhiteSpace(a.Name)).ToList();
            if (enabled.Count > 0)
            {
                var target = enabled.FirstOrDefault(a => a.Id == _settings.LastActionId) ?? enabled[0];
                await RunActionAsync(target);
            }
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_isStreaming)
            {
                _activeCts?.Cancel();
            }
            else if (_settings.MinimizeToTray)
            {
                HideToTray(showTip: false);
            }
            else
            {
                WindowState = WindowState.Minimized;
            }
        }
    }
}
