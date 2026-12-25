using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AvayaTranslator.Core.Models;
using AvayaTranslator.Core.Services;
using AvayaTranslator.Services;
using Microsoft.Win32;

namespace AvayaTranslator;

public readonly record struct TrayBalloonArgs(string Title, string Message);

public partial class MainWindow : Window
{
    private sealed class HistoryDisplayItem(HistoryEntry entry, string timeLabel, string copyLabel, string deleteLabel)
    {
        public HistoryEntry Entry { get; } = entry;
        public string ActionName => string.IsNullOrWhiteSpace(Entry.ActionName) ? "-" : Entry.ActionName;
        public string TimeLabel { get; } = timeLabel;
        public string InputPreview { get; } = ToSingleLinePreview(entry.InputText, 120);
        public string OutputPreview { get; } = ToSingleLinePreview(entry.OutputText, 140);
        public string CopyButtonLabel { get; } = copyLabel;
        public string DeleteButtonLabel { get; } = deleteLabel;

        private static string ToSingleLinePreview(string? text, int maxLen)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            var compact = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return compact.Length <= maxLen ? compact : compact[..maxLen] + "...";
        }
    }

    private readonly SettingsService _settingsService;
    private readonly HistoryService _historyService;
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
    private string? _lastOutputActionNameOverride;
    private bool _isExiting;
    private bool _isStreaming;
    private bool _outputDirty;
    private bool _shownTrayTipThisSession;
    private bool _hotKeyAttached;
    private bool _initialSetupChecked;
    private bool _autoUpdateCheckScheduled;
    private bool _isHistoryDrawerOpen;
    private bool _suppressHistorySelection;
    private bool _themeRenderPending;
    private HistoryEntry? _reclickCandidateEntry;
    private ImageInput? _attachedImage;
    private BitmapSource? _attachedImageThumb;
    private int _imageLoadGeneration;

    public event EventHandler<TrayBalloonArgs>? TrayBalloonRequested;

    public MainWindow(
        SettingsService settingsService,
        HistoryService historyService,
        OpenAiCompatibleClient aiClient,
        UpdateService updateService,
        AppSettings settings,
        List<TextAction> actions)
    {
        InitializeComponent();

        _settingsService = settingsService;
        _historyService = historyService;
        _aiClient = aiClient;
        _updateService = updateService;
        _settings = settings;
        _actions = actions;

        _historyService.Load(_settings.HistoryMaxCount, _settings.PersistHistory);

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

        ThemeService.ThemeChanged += OnThemeChanged;
        ThemeService.ApplyWindowChrome(this);

        ApplyLocalization();
        ApplySettingsToUi();
        RebuildActionButtons();
        SetStatus(L.Get("Main.Ready"));
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (_isExiting || !_settings.RenderMarkdown || _themeRenderPending)
        {
            return;
        }

        bool hasAnswer;
        lock (_answerBuilder)
        {
            hasAnswer = _answerBuilder.Length > 0;
        }

        if (!hasAnswer)
        {
            return;
        }

        _themeRenderPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _themeRenderPending = false;
            if (!_isExiting && _settings.RenderMarkdown)
            {
                FlushOutputToUi();
            }
        });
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
        ThemeService.ThemeChanged -= OnThemeChanged;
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
        ThemeService.RefreshSystemThemeIfFollowing();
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
            TryPopulateFromClipboard(isAutoHotKey: true);
        }

        InputTextBox.Focus();
        InputTextBox.CaretIndex = InputTextBox.Text.Length;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        ThemeService.ApplyWindowChrome(this);
        AttachAndRegisterHotKey();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isHistoryDrawerOpen)
        {
            UpdateHistoryDrawerLayout();
        }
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
                OpenSettingsDialog(initialSectionIndex: 1);
                return;
            }

            SetStatus(L.Get("Main.SettingsSaved"));
        }
        else
        {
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
        PinToggleButton.ToolTip = L.Get("Main.PinTip");
        ThemeToggleButton.ToolTip = L.Get("Main.ThemeTip");
        SettingsButton.ToolTip = L.Get("Main.SettingsTip");
        ConfigBadgeButton.ToolTip = L.Get("Main.BadgeTip");
        HistoryToggleButton.ToolTip = L.Get("Main.HistoryTip");

        InputTitleText.Text = L.Get("Main.InputTitle");
        InputCharCountText.Text = L.Format("Main.CharCount", InputTextBox.Text.Length);
        UploadImageLabel.Text = L.Get("Main.UploadImage");
        UploadImageButton.ToolTip = L.Get("Main.UploadImageTip");
        PasteImageLabel.Text = L.Get("Main.PasteImage");
        PasteImageButton.ToolTip = L.Get("Main.PasteImageTip");
        PasteInputLabel.Text = L.Get("Main.Paste");
        PasteInputButton.ToolTip = L.Get("Main.PasteTip");
        ClearInputLabel.Text = L.Get("Main.Clear");
        UpdateInputPlaceholderText();
        ExtractImageTextLabel.Text = L.Get("Main.ExtractImageText");
        ExtractImageTextButton.ToolTip = L.Get("Main.ExtractImageTextTip");
        RemoveImageButton.ToolTip = L.Get("Main.RemoveImageTip");
        RefreshAttachedImageUi();
        CancelButton.Content = L.Get("Main.Stop");

        UpdateOutputTitleText();
        VisionWarningTitleText.Text = L.Get("Main.VisionUnsupportedTitle");
        SwitchModelButton.Content = L.Get("Main.VisionUnsupportedSwitchModel");
        DismissVisionWarningButton.ToolTip = L.Get("Main.VisionUnsupportedDismissTip");
        MarkdownToggleButton.Content = L.Get("Main.MarkdownToggle");
        MarkdownToggleButton.ToolTip = L.Get("Main.MarkdownTip");
        UseAsInputLabel.Text = L.Get("Main.UseAsInput");
        UseAsInputButton.ToolTip = L.Get("Main.UseAsInputTip");
        CopyResultLabel.Text = L.Get("Main.CopyResult");
        ReasoningExpander.Header = L.Get("Main.ReasoningHeader");
        OutputPlaceholderText.Text = L.Get("Main.OutputPlaceholder");

        HistoryDrawerTitleText.Text = L.Get("Main.HistoryDrawerTitle");
        CloseHistoryDrawerButton.Content = L.Get("Main.HistoryClose") + " ✕";
        HistorySearchPlaceholder.Text = L.Get("Main.HistorySearchPlaceholder");
        ClearHistoryButton.Content = L.Get("Main.HistoryClearAll");
        HistoryLimitFooterButton.ToolTip = L.Get("Main.HistoryLimitTip");

        if (_availableUpdate is not null)
        {
            UpdateBadgeText.Text = L.Format("Main.UpdateBadge", _availableUpdate.LatestVersion);
            UpdateBadgeButton.ToolTip = L.Format("Main.UpdateBadgeTip", _availableUpdate.LatestVersion);
        }

        UpdateConfigBadge();
        RefreshHistoryList();
    }

    private void UpdateOutputTitleText()
    {
        if (_lastOutputAction is not null)
        {
            OutputTitleText.Text = L.Format("Main.OutputTitleWithAction", _lastOutputAction.GetDisplayName(L.IsEnglish));
        }
        else if (!string.IsNullOrWhiteSpace(_lastOutputActionNameOverride))
        {
            OutputTitleText.Text = L.Format("Main.OutputTitleWithAction", _lastOutputActionNameOverride);
        }
        else
        {
            OutputTitleText.Text = L.Get("Main.OutputTitle");
        }
    }

    private void ApplySettingsToUi()
    {
        Topmost = _settings.AlwaysOnTop;
        PinToggleButton.IsChecked = _settings.AlwaysOnTop;
        MarkdownToggleButton.IsChecked = _settings.RenderMarkdown;
        UpdateOutputViewerMode();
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
        ConfigStatusDot.SetResourceReference(
            System.Windows.Shapes.Shape.FillProperty,
            _settings.NeedsInitialSetup() ? "BrandRedBrush" : "StatusDotOkBrush");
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
                Style = (Style)FindResource("ActionPillButtonStyle"),
                Margin = new Thickness(0, 0, 8, 6)
            };
            hintBtn.Click += (_, _) => OpenSettingsDialog(initialSectionIndex: 2);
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
                Content = isPrimary ? $"✦ {displayName}" : displayName,
                Tag = action,
                Style = (Style)FindResource(isPrimary ? "PrimaryPillButtonStyle" : "ActionPillButtonStyle"),
                Margin = new Thickness(0, 0, 7, 6),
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

    private async void ExtractImageTextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_attachedImage is null || _isStreaming)
        {
            return;
        }

        await RunActionAsync(TextAction.CreateImageOcrAction(L.IsEnglish));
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
        var attachedImage = _attachedImage;
        if (string.IsNullOrWhiteSpace(inputText) && attachedImage is null)
        {
            SetStatus(L.Get("Main.NeedInput"), isError: true);
            InputTextBox.Focus();
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.BaseUrl) || string.IsNullOrWhiteSpace(_settings.Model))
        {
            SetStatus(L.Get("Main.NeedConfig"), isError: true);
            OpenSettingsDialog(initialSectionIndex: 0);
            return;
        }

        if (action.Id != TextAction.BuiltInOcrActionId && _settings.LastActionId != action.Id)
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

        HideVisionWarning();
        _answerBuilder.Clear();
        _reasoningBuilder.Clear();
        _outputDirty = false;
        _lastOutputAction = action;
        _lastOutputActionNameOverride = null;
        var displayName = action.GetDisplayName(L.IsEnglish);
        ReasoningExpander.Visibility = Visibility.Collapsed;
        ReasoningExpander.IsExpanded = false;
        ReasoningTextBox.Clear();
        UpdateOutputTitleText();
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
                attachedImage,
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

            // 记录最近 N 次成功操作（N 上限 20）；图片不落盘仅记录轻量标记
            string finalAnswer;
            string finalReasoning;
            lock (_answerBuilder)
            {
                finalAnswer = _answerBuilder.ToString();
                finalReasoning = _reasoningBuilder.ToString();
            }

            var historyInputText = BuildHistoryInputSummary(inputText, attachedImage);

            var historySaveResult = new HistoryOperationResult(true);
            if (!string.IsNullOrWhiteSpace(finalAnswer) && _settings.HistoryMaxCount > 0)
            {
                historySaveResult = await _historyService.AddRecordAsync(
                    new HistoryEntry
                    {
                        TimestampUtc = DateTimeOffset.UtcNow,
                        ActionId = action.Id,
                        ActionName = displayName,
                        Model = _settings.Model,
                        InputText = historyInputText,
                        OutputText = finalAnswer,
                        ReasoningText = finalReasoning,
                        ElapsedSeconds = sw.Elapsed.TotalSeconds
                    },
                    _settings.HistoryMaxCount,
                    _settings.PersistHistory);
                RefreshHistoryList();
            }

            if (historySaveResult.Success)
            {
                SetStreamingState(false, L.Format("Main.DoneElapsed", sw.Elapsed.TotalSeconds));
            }
            else
            {
                SetStreamingState(
                    false,
                    L.Format("Main.DoneHistorySaveFailed", sw.Elapsed.TotalSeconds, historySaveResult.ErrorMessage ?? string.Empty),
                    isError: true);
            }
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
            if (ex.IsVisionUnsupported)
            {
                ShowVisionWarning(ex.Message);
                SetStreamingState(false, L.Get("Main.VisionUnsupportedStatus"), isError: true);
            }
            else
            {
                SetStreamingState(false, ex.Message, isError: true);
            }
        }
        catch (Exception ex)
        {
            _renderTimer.Stop();
            FlushOutputToUi();
            SetStreamingState(false, L.Format("Main.Failed", ex.Message), isError: true);
        }
    }

    private static string BuildHistoryInputSummary(string inputText, ImageInput? attachedImage)
    {
        if (attachedImage is null)
        {
            return inputText;
        }

        var tag = $"[{L.Get("Main.HistoryImageTag")}: {attachedImage.DisplayName}]";
        return string.IsNullOrWhiteSpace(inputText) ? tag : $"{tag}\n{inputText}";
    }

    private void ShowVisionWarning(string detailMessage)
    {
        VisionWarningTitleText.Text = L.Get("Main.VisionUnsupportedTitle");
        VisionWarningDetailText.Text = detailMessage;
        VisionWarningBanner.Visibility = Visibility.Visible;
    }

    private void HideVisionWarning()
    {
        VisionWarningBanner.Visibility = Visibility.Collapsed;
        VisionWarningDetailText.Text = string.Empty;
    }

    private void SwitchModelButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsDialog(initialSectionIndex: 0);
    }

    private void DismissVisionWarningButton_Click(object sender, RoutedEventArgs e)
    {
        HideVisionWarning();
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
        else
        {
            ReasoningExpander.Visibility = Visibility.Collapsed;
            ReasoningTextBox.Clear();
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
        UploadImageButton.IsEnabled = !streaming;
        PasteImageButton.IsEnabled = !streaming;
        PasteInputButton.IsEnabled = !streaming;
        ClearInputButton.IsEnabled = !streaming;
        ExtractImageTextButton.IsEnabled = !streaming && _attachedImage is not null;
        RemoveImageButton.IsEnabled = !streaming;
        SetStatus(status, isError, isBusy: streaming);
        RebuildActionButtons();
    }

    private void SetStatus(string text, bool isError = false, bool isBusy = false)
    {
        StatusTextBlock.Text = text;
        StatusTextBlock.ToolTip = text;
        StatusTextBlock.SetResourceReference(
            TextBlock.ForegroundProperty,
            isError ? "BrandRedBrush" : "TextSecondaryBrush");
        StatusDot.SetResourceReference(
            System.Windows.Shapes.Shape.FillProperty,
            isError || isBusy ? "BrandRedBrush" : "StatusDotOkBrush");
    }

    // --- History Drawer Logic ---

    private void HistoryToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SetHistoryDrawerOpen(HistoryToggleButton.IsChecked == true);
    }

    private void CloseHistoryDrawerButton_Click(object sender, RoutedEventArgs e)
    {
        SetHistoryDrawerOpen(false);
    }

    private void SetHistoryDrawerOpen(bool open)
    {
        _isHistoryDrawerOpen = open;
        _reclickCandidateEntry = null;
        HistoryToggleButton.IsChecked = open;
        HistoryDrawerBorder.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        UpdateHistoryDrawerLayout();

        if (open)
        {
            RefreshHistoryList();
            HistorySearchTextBox.Focus();
        }
    }

    private void UpdateHistoryDrawerLayout()
    {
        if (!_isHistoryDrawerOpen)
        {
            HistoryColumn.Width = new GridLength(0);
            Grid.SetColumn(HistoryDrawerBorder, 1);
            HistoryDrawerBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
            HistoryDrawerBorder.Width = double.NaN;
            return;
        }

        // 宽屏并排停靠，窄屏右侧覆盖，保证主输入输出卡片始终舒适可读
        if (ActualWidth >= 760)
        {
            HistoryColumn.Width = new GridLength(278);
            Grid.SetColumn(HistoryDrawerBorder, 1);
            HistoryDrawerBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
            HistoryDrawerBorder.Width = double.NaN;
        }
        else
        {
            HistoryColumn.Width = new GridLength(0);
            Grid.SetColumn(HistoryDrawerBorder, 0);
            HistoryDrawerBorder.HorizontalAlignment = HorizontalAlignment.Right;
            HistoryDrawerBorder.Width = 274;
        }
    }

    private void UpdateHistoryHeaderAndFooter()
    {
        var total = _historyService.Count;
        var limit = AppSettings.ClampHistoryMaxCount(_settings.HistoryMaxCount);
        HistoryToggleLabel.Text = limit > 0
            ? L.Format("Main.HistoryWithCount", total, limit)
            : L.Get("Main.History");
        HistoryLimitFooterButton.Content = L.Format("Main.HistoryLimitFooter", limit);
        ClearHistoryButton.IsEnabled = total > 0;
    }

    private void RefreshHistoryList()
    {
        UpdateHistoryHeaderAndFooter();

        var query = HistorySearchTextBox.Text;
        HistorySearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

        var limit = AppSettings.ClampHistoryMaxCount(_settings.HistoryMaxCount);
        var matched = limit > 0 ? _historyService.Search(query) : [];
        HistoryCountBadgeText.Text = $"{matched.Count} / {limit}";

        var copyLabel = L.Get("Main.HistoryCopy");
        var deleteLabel = L.Get("Main.HistoryDelete");
        var items = matched
            .Select(e => new HistoryDisplayItem(e, FormatRelativeTime(e.TimestampUtc), copyLabel, deleteLabel))
            .ToList();

        _suppressHistorySelection = true;
        try
        {
            HistoryListBox.ItemsSource = items;
            HistoryListBox.SelectedIndex = -1;
        }
        finally
        {
            _suppressHistorySelection = false;
        }

        if (items.Count == 0)
        {
            HistoryEmptyText.Visibility = Visibility.Visible;
            if (limit <= 0)
            {
                HistoryEmptyText.Text = L.Get("Main.HistoryDisabled");
            }
            else if (!string.IsNullOrWhiteSpace(query))
            {
                HistoryEmptyText.Text = L.Format("Main.HistoryNoMatch", query.Trim());
            }
            else
            {
                HistoryEmptyText.Text = L.Get("Main.HistoryEmpty");
            }
        }
        else
        {
            HistoryEmptyText.Visibility = Visibility.Collapsed;
        }
    }

    private void HistorySearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshHistoryList();
    }

    private void HistoryListBoxItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _reclickCandidateEntry = !IsInsideButton(e.OriginalSource) &&
                                 sender is ListBoxItem { IsSelected: true, DataContext: HistoryDisplayItem item }
            ? item.Entry
            : null;
    }

    private void HistoryListBoxItem_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var candidate = _reclickCandidateEntry;
        _reclickCandidateEntry = null;

        if (!IsInsideButton(e.OriginalSource) && !_isStreaming && candidate is not null)
        {
            RestoreHistoryEntry(candidate);
        }
    }

    private void HistoryListBoxItem_KeyDown(object sender, KeyEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource))
        {
            return;
        }

        if ((e.Key == Key.Enter || e.Key == Key.Space) &&
            !_isStreaming &&
            sender is ListBoxItem { DataContext: HistoryDisplayItem item })
        {
            e.Handled = true;
            RestoreHistoryEntry(item.Entry);
        }
    }

    private static bool IsInsideButton(object? source)
    {
        var current = source as DependencyObject;
        while (current is not null)
        {
            if (current is Button)
            {
                return true;
            }

            if (current is ListBoxItem)
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void HistoryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _reclickCandidateEntry = null;
        if (_suppressHistorySelection || _isStreaming)
        {
            return;
        }

        if (HistoryListBox.SelectedItem is HistoryDisplayItem item)
        {
            RestoreHistoryEntry(item.Entry);
        }
    }

    private void RestoreHistoryEntry(HistoryEntry entry)
    {
        ClearAttachedImage();
        HideVisionWarning();
        InputTextBox.Text = entry.InputText;
        InputTextBox.CaretIndex = InputTextBox.Text.Length;

        lock (_answerBuilder)
        {
            _answerBuilder.Clear();
            _answerBuilder.Append(entry.OutputText);
            _reasoningBuilder.Clear();
            _reasoningBuilder.Append(entry.ReasoningText);
            _outputDirty = false;
        }

        _lastOutputAction = _actions.FirstOrDefault(a => a.Id == entry.ActionId);
        _lastOutputActionNameOverride = _lastOutputAction is null ? entry.ActionName : null;
        ReasoningExpander.IsExpanded = false;
        UpdateOutputTitleText();
        FlushOutputToUi();
        SetStatus(L.Format("Main.HistoryRestored", FormatRelativeTime(entry.TimestampUtc)));
    }

    private void HistoryItemCopyButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: HistoryEntry entry } && !string.IsNullOrEmpty(entry.OutputText))
        {
            try
            {
                Clipboard.SetText(entry.OutputText);
                SetStatus(L.Get("Main.Copied"));
            }
            catch
            {
                SetStatus(L.Get("Main.CopyFailed"), isError: true);
            }
        }
    }

    private async void HistoryItemDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: HistoryEntry entry })
        {
            var res = await _historyService.RemoveAsync(entry.Id, _settings.PersistHistory);
            RefreshHistoryList();
            if (!res.Success && !string.IsNullOrWhiteSpace(res.ErrorMessage))
            {
                SetStatus(L.Format("Main.HistoryDeleteFailed", res.ErrorMessage), isError: true);
            }
        }
    }

    private async void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        var count = _historyService.Count;
        if (count == 0) return;

        var confirm = MessageBox.Show(
            this,
            L.Format("Main.HistoryClearConfirmBody", count),
            L.Get("Main.HistoryClearConfirmTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        ClearHistoryButton.IsEnabled = false;
        var res = await _historyService.ClearAsync(deleteDiskFile: true);
        RefreshHistoryList();
        if (res.Success)
        {
            SetStatus(L.Get("Settings.HistoryCleared"));
        }
        else
        {
            var msg = L.Format("Main.HistoryClearFailed", res.ErrorMessage ?? string.Empty);
            SetStatus(msg, isError: true);
            MessageBox.Show(this, msg, L.Get("Main.HistoryClearConfirmTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void HistoryLimitFooterButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSettingsDialog(initialSectionIndex: 3);
    }

    private static string FormatRelativeTime(DateTimeOffset utcTime)
    {
        var local = utcTime.ToLocalTime();
        var now = DateTimeOffset.Now;
        var diff = now - local;

        if (diff.TotalSeconds < 60)
        {
            return L.Get("Main.TimeJustNow");
        }

        if (diff.TotalMinutes < 60)
        {
            return L.Format("Main.TimeMinutesAgo", (int)diff.TotalMinutes);
        }

        if (local.Date == now.Date)
        {
            return L.Format("Main.TimeHoursAgo", Math.Max(1, (int)diff.TotalHours));
        }

        if (local.Date == now.Date.AddDays(-1))
        {
            return L.Format("Main.TimeYesterday", local.ToString("HH:mm"));
        }

        return local.ToString("MM-dd HH:mm");
    }

    // --- Header & Workspace Actions ---

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.ThemeMode = ThemeService.IsDark ? AppThemeMode.Light : AppThemeMode.Dark;
        ThemeService.ApplyTheme(_settings.ThemeMode);
        try
        {
            _settingsService.SaveSettings(_settings);
        }
        catch
        {
        }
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

    private void UpdateInputPlaceholderText()
    {
        InputPlaceholderText.Text = _attachedImage is not null
            ? L.Get("Main.InputPlaceholderWithImage")
            : L.Get("Main.InputPlaceholder");
        InputPlaceholderText.Visibility = InputTextBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetAttachedImage(ImageInput image, BitmapSource? thumbnail)
    {
        _imageLoadGeneration++;
        _attachedImage = image;
        _attachedImageThumb = thumbnail;
        HideVisionWarning();
        RefreshAttachedImageUi();
        UpdateInputPlaceholderText();
    }

    internal void ClearAttachedImage()
    {
        _imageLoadGeneration++;
        if (_attachedImage is null && _attachedImageThumb is null)
        {
            return;
        }

        _attachedImage = null;
        _attachedImageThumb = null;
        AttachedImageThumb.Source = null;
        HideVisionWarning();
        RefreshAttachedImageUi();
        UpdateInputPlaceholderText();
    }

    private void RefreshAttachedImageUi()
    {
        if (_attachedImage is null)
        {
            ImageAttachmentBorder.Visibility = Visibility.Collapsed;
            AttachedImageThumb.Source = null;
            AttachedImageNameText.Text = string.Empty;
            AttachedImageMetaText.Text = string.Empty;
            ExtractImageTextButton.IsEnabled = false;
            return;
        }

        AttachedImageThumb.Source = _attachedImageThumb;
        AttachedImageNameText.Text = _attachedImage.DisplayName;
        AttachedImageMetaText.Text = L.Format(
            "Main.ImageMetaFormat",
            _attachedImage.Width,
            _attachedImage.Height,
            ImageAttachmentService.FormatFileSize(_attachedImage.ByteLength));
        ExtractImageTextButton.IsEnabled = !_isStreaming;
        RemoveImageButton.IsEnabled = !_isStreaming;
        ImageAttachmentBorder.Visibility = Visibility.Visible;
    }

    private async void UploadImageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStreaming)
        {
            return;
        }

        var dlg = new OpenFileDialog
        {
            Title = L.Get("Main.ImageFileDialogTitle"),
            Filter = L.Get("Main.ImageFileDialogFilter"),
            CheckFileExists = true,
            Multiselect = false
        };

        if (dlg.ShowDialog(this) != true)
        {
            return;
        }

        await LoadAndAttachImageFileAsync(dlg.FileName);
    }

    private async Task LoadAndAttachImageFileAsync(string filePath)
    {
        var gen = ++_imageLoadGeneration;
        SetStatus(L.Get("Main.ProcessingImage"), isBusy: true);
        var result = await ImageAttachmentService.LoadFromFileAsync(filePath, L.IsEnglish);
        ApplyImageLoadResult(result, gen, reportError: true);
    }

    private void ApplyImageLoadResult(ImageLoadResult result, int generation, bool reportError)
    {
        if (_isExiting || _isStreaming || generation != _imageLoadGeneration)
        {
            return;
        }

        if (!result.Success || result.Image is null)
        {
            if (reportError)
            {
                SetStatus(result.ErrorMessage ?? L.Get("Main.Failed"), isError: true);
            }

            return;
        }

        SetAttachedImage(result.Image, result.Thumbnail);
        SetStatus(L.Format(
            "Main.ImageAttachedStatus",
            result.Image.DisplayName,
            result.Image.Width,
            result.Image.Height,
            ImageAttachmentService.FormatFileSize(result.Image.ByteLength)));
    }

    private void RemoveImageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStreaming)
        {
            return;
        }

        ClearAttachedImage();
        SetStatus(L.Get("Main.Ready"));
        InputTextBox.Focus();
    }

    private void InputCard_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!_isStreaming && TryGetDroppedImageFile(e.Data, out _))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private async void InputCard_PreviewDrop(object sender, DragEventArgs e)
    {
        if (!_isStreaming && TryGetDroppedImageFile(e.Data, out var filePath) && filePath is not null)
        {
            e.Handled = true;
            await LoadAndAttachImageFileAsync(filePath);
        }
    }

    private static bool TryGetDroppedImageFile(IDataObject data, out string? filePath)
    {
        filePath = null;
        if (!data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        if (data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var f in files)
            {
                if (ImageAttachmentService.IsSupportedImageFile(f) && File.Exists(f))
                {
                    filePath = f;
                    return true;
                }
            }
        }

        return false;
    }

    private async void PasteImageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStreaming)
        {
            return;
        }

        await TryAttachImageFromClipboardAsync(reportError: true, includeFileDrop: true);
    }

    private void PasteInputButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStreaming)
        {
            return;
        }

        TryPopulateFromClipboard(isAutoHotKey: false);
        InputTextBox.Focus();
    }

    private void ClearInputButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isStreaming)
        {
            return;
        }

        InputTextBox.Clear();
        ClearAttachedImage();
        InputTextBox.Focus();
    }

    private async Task TryAttachImageFromClipboardAsync(bool reportError, bool includeFileDrop)
    {
        var gen = ++_imageLoadGeneration;
        SetStatus(L.Get("Main.ProcessingImage"), isBusy: true);
        var result = await ImageAttachmentService.TryLoadFromClipboardAsync(L.IsEnglish, includeFileDrop);
        ApplyImageLoadResult(result, gen, reportError);
    }

    private static bool HasNonWhitespaceClipboardText()
    {
        try
        {
            return Clipboard.ContainsText() && !string.IsNullOrWhiteSpace(Clipboard.GetText());
        }
        catch
        {
            return false;
        }
    }

    private void TryPopulateFromClipboard(bool isAutoHotKey = false)
    {
        if (_isStreaming)
        {
            return;
        }

        try
        {
            if (Clipboard.ContainsText())
            {
                var clip = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(clip))
                {
                    InputTextBox.Text = clip;
                    InputTextBox.CaretIndex = clip.Length;
                    return;
                }
            }

            if (isAutoHotKey)
            {
                // 全局热键自动读取时，仅在当前无图片且剪贴板为直接截图位图时附带图片，不覆写已有图片，也不误抓资源管理器复制的文件
                if (_attachedImage is null && ImageAttachmentService.HasDirectClipboardImage())
                {
                    _ = TryAttachImageFromClipboardAsync(reportError: false, includeFileDrop: false);
                }
            }
            else if (ImageAttachmentService.HasClipboardImage())
            {
                _ = TryAttachImageFromClipboardAsync(reportError: true, includeFileDrop: true);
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
            CopyResultLabel.Text = L.Get("Main.Copied");
            CopyResultButton.SetResourceReference(ForegroundProperty, "SuccessFgBrush");
            await Task.Delay(1400);
            CopyResultLabel.Text = L.Get("Main.CopyResult");
            CopyResultButton.ClearValue(ForegroundProperty);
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

        ClearAttachedImage();
        HideVisionWarning();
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
        OpenSettingsDialog(initialSectionIndex: 0);
    }

    private void OpenSettingsDialog(int initialSectionIndex = 0)
    {
        _hotKeyManager.Unregister();

        var dialog = new SettingsWindow(
            _settings,
            _actions,
            _aiClient,
            _updateService,
            _historyService,
            GetCurrentAppVersion(),
            initialSectionIndex)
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
            ThemeService.ApplyTheme(_settings.ThemeMode);
            ThemeService.ApplyFontSize(_settings.FontSizePreset);
            _settingsService.SaveSettings(_settings);
            _settingsService.SaveActions(_actions);
            AutoStartService.SetEnabled(_settings.StartWithWindows);

            ApplyLocalization();
            ApplySettingsToUi();
            RebuildActionButtons();
            HideVisionWarning();
            SetStatus(L.Get("Main.SettingsSaved"));

            _ = ApplyHistoryRetentionAfterSettingsSaveAsync(_settings.HistoryMaxCount, _settings.PersistHistory);
        }
        else
        {
            // 用户如果在设置中点击了立即清空历史但最终点了取消，仍刷新列表计数
            RefreshHistoryList();
        }

        AttachAndRegisterHotKey();
    }

    private async Task ApplyHistoryRetentionAfterSettingsSaveAsync(int maxCount, bool persistHistory)
    {
        var retentionResult = await _historyService.ApplyRetentionAsync(maxCount, persistHistory);
        if (_isExiting)
        {
            return;
        }

        RefreshHistoryList();
        if (!retentionResult.Success && !_isStreaming)
        {
            SetStatus(L.Format("Main.HistorySyncFailed", retentionResult.ErrorMessage ?? string.Empty), isError: true);
        }
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!_isStreaming &&
                !ReferenceEquals(Keyboard.FocusedElement, HistorySearchTextBox) &&
                !HasNonWhitespaceClipboardText() &&
                ImageAttachmentService.HasClipboardImage())
            {
                e.Handled = true;
                await TryAttachImageFromClipboardAsync(reportError: true, includeFileDrop: true);
            }
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            var enabled = _actions.Where(a => a.IsEnabled && !string.IsNullOrWhiteSpace(a.Name)).ToList();
            if (enabled.Count > 0)
            {
                var target = enabled.FirstOrDefault(a => a.Id == _settings.LastActionId) ?? enabled[0];
                await RunActionAsync(target);
            }
        }
        else if (e.Key == Key.H && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            SetHistoryDrawerOpen(!_isHistoryDrawerOpen);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_isStreaming)
            {
                _activeCts?.Cancel();
            }
            else if (_isHistoryDrawerOpen)
            {
                SetHistoryDrawerOpen(false);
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
