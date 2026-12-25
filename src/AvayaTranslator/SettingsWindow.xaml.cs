using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AvayaTranslator.Core.Models;
using AvayaTranslator.Core.Services;
using AvayaTranslator.Services;

namespace AvayaTranslator;

public partial class SettingsWindow : Window
{
    private readonly OpenAiCompatibleClient _aiClient;
    private readonly UpdateService _updateService;
    private readonly string _currentVersion;
    private readonly ObservableCollection<TextAction> _editableActions;
    private readonly string _originalLanguage;
    private CancellationTokenSource? _testCts;
    private CancellationTokenSource? _updateCts;
    private bool _suppressActionEditorEvents;
    private bool _suppressLanguageEvent;

    public AppSettings UpdatedSettings { get; private set; }
    public List<TextAction> UpdatedActions { get; private set; }
    public UpdateCheckResult? DiscoveredUpdate { get; private set; }

    public SettingsWindow(
        AppSettings currentSettings,
        List<TextAction> currentActions,
        OpenAiCompatibleClient aiClient,
        UpdateService updateService,
        string currentVersion,
        int initialTabIndex = 0)
    {
        InitializeComponent();

        _aiClient = aiClient;
        _updateService = updateService;
        _currentVersion = currentVersion;
        _originalLanguage = currentSettings.UiLanguage;
        UpdatedSettings = currentSettings.Clone();
        UpdatedActions = currentActions.Select(a => a.Clone()).ToList();
        _editableActions = new ObservableCollection<TextAction>(UpdatedActions);

        MainTabControl.SelectedIndex = Math.Clamp(initialTabIndex, 0, 1);

        LoadSettingsIntoControls(UpdatedSettings);
        ApplyLocalization();

        ActionsListBox.ItemsSource = _editableActions;
        if (_editableActions.Count > 0)
        {
            ActionsListBox.SelectedIndex = 0;
        }
        else
        {
            UpdateActionEditorState();
        }
    }

    private void ApplyLocalization()
    {
        Title = L.Get("Settings.Title");
        ConnectionTabItem.Header = L.Get("Settings.TabConnection");
        ActionsTabItem.Header = L.Get("Settings.TabActions");

        SectionAiTitle.Text = L.Get("Settings.SectionAi");
        UseAvayaDefaultButton.Content = L.Get("Settings.UseAvayaDefault");
        GetAvayaKeyButton.Content = L.Get("Settings.GetAvayaKey");
        BaseUrlLabel.Text = L.Get("Settings.BaseUrl");
        ApiKeyLabel.Text = L.Get("Settings.ApiKey");
        ShowApiKeyToggle.Content = ShowApiKeyToggle.IsChecked == true ? L.Get("Settings.Hide") : L.Get("Settings.Show");
        ModelLabel.Text = L.Get("Settings.Model");
        TestConnectionButton.Content = L.Get("Settings.TestAndFetch");
        TimeoutLabel.Text = L.Get("Settings.Timeout");
        ApiKeyHintText.Text = L.Get("Settings.ApiKeyHint");

        SectionProxyTitle.Text = L.Get("Settings.SectionProxy");
        ProxyDirectRadio.Content = L.Get("Settings.ProxyDirect");
        ProxySystemRadio.Content = L.Get("Settings.ProxySystem");
        ProxyCustomRadio.Content = L.Get("Settings.ProxyCustom");
        ProxyServerLabel.Text = L.Get("Settings.ProxyServer");
        ProxyAuthLabel.Text = L.Get("Settings.ProxyAuth");
        ProxyUserTextBox.ToolTip = L.Get("Settings.ProxyUserTip");
        ProxyPasswordBox.ToolTip = L.Get("Settings.ProxyPassTip");
        BypassLocalCheckBox.Content = L.Get("Settings.BypassLocal");

        SectionGeneralTitle.Text = L.Get("Settings.SectionGeneral");
        LanguageLabel.Text = L.Get("Settings.Language");
        MinimizeToTrayCheckBox.Content = L.Get("Settings.MinimizeToTray");
        GlobalHotKeyCheckBox.Content = L.Get("Settings.EnableHotKey");
        HotKeyHintText.Text = L.Get("Settings.HotKeyHint");
        AutoClipboardCheckBox.Content = L.Get("Settings.AutoClipboard");
        AutoStartCheckBox.Content = L.Get("Settings.AutoStart");
        AutoCheckUpdatesCheckBox.Content = L.Get("Settings.AutoCheckUpdates");
        CurrentVersionText.Text = L.Format("Settings.CurrentVersion", _currentVersion);
        CheckUpdatesButton.Content = L.Get("Settings.CheckUpdatesNow");
        if (DiscoveredUpdate is { Success: true, HasUpdate: true })
        {
            ViewUpdateButton.Content = L.Format("Settings.ViewUpdate", DiscoveredUpdate.LatestVersion);
        }

        ActionsListTitleText.Text = L.Get("Settings.ActionsListTitle");
        AddActionButton.Content = L.Get("Settings.Add");
        DeleteActionButton.Content = L.Get("Settings.Delete");
        MoveUpActionButton.Content = L.Get("Settings.MoveUp");
        MoveDownActionButton.Content = L.Get("Settings.MoveDown");
        ResetActionsButton.Content = L.Get("Settings.ResetDefaults");
        ActionNameLabel.Text = L.Get("Settings.ActionName");
        ActionEnabledCheckBox.Content = L.Get("Settings.ActionEnabled");
        ActionPromptLabel.Text = L.Get("Settings.ActionPrompt");
        ActionHintText.Text = L.Get("Settings.ActionHint");

        FooterPrivacyText.Text = L.Get("Settings.FooterPrivacy");
        CancelDialogButton.Content = L.Get("Settings.Cancel");
        SaveDialogButton.Content = L.Get("Settings.Save");

        UpdateResolvedUrlPreview();
    }

    private void LoadSettingsIntoControls(AppSettings s)
    {
        BaseUrlTextBox.Text = s.BaseUrl;
        ApiKeyPasswordBox.Password = s.ApiKey;
        ApiKeyVisibleTextBox.Text = s.ApiKey;
        ModelComboBox.Text = s.Model;
        TimeoutTextBox.Text = s.TimeoutSeconds.ToString();

        ProxyDirectRadio.IsChecked = s.ProxyMode == ProxyMode.Direct;
        ProxySystemRadio.IsChecked = s.ProxyMode == ProxyMode.System;
        ProxyCustomRadio.IsChecked = s.ProxyMode == ProxyMode.Custom;

        ProxyProtocolComboBox.SelectedIndex = s.ProxyProtocol switch
        {
            ProxyProtocol.Https => 1,
            ProxyProtocol.Socks5 => 2,
            _ => 0
        };
        ProxyHostTextBox.Text = s.ProxyHost;
        ProxyPortTextBox.Text = s.ProxyPort.ToString();
        ProxyUserTextBox.Text = s.ProxyUsername;
        ProxyPasswordBox.Password = s.ProxyPassword;
        BypassLocalCheckBox.IsChecked = s.BypassProxyOnLocal;

        _suppressLanguageEvent = true;
        LanguageComboBox.SelectedIndex = string.Equals(s.UiLanguage, L.EnUs, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _suppressLanguageEvent = false;

        MinimizeToTrayCheckBox.IsChecked = s.MinimizeToTray;
        GlobalHotKeyCheckBox.IsChecked = s.GlobalHotKeyEnabled;
        HotKeyRecorderTextBox.Text = s.GlobalHotKey;
        AutoClipboardCheckBox.IsChecked = s.AutoReadClipboardOnHotKey;
        AutoStartCheckBox.IsChecked = s.StartWithWindows;
        AutoCheckUpdatesCheckBox.IsChecked = s.AutoCheckUpdates;

        UpdateResolvedUrlPreview();
        UpdateCustomProxyPanelState();
    }

    private AppSettings BuildSettingsFromControls()
    {
        var s = UpdatedSettings.Clone();
        s.BaseUrl = BaseUrlTextBox.Text.Trim();
        s.ApiKey = ShowApiKeyToggle.IsChecked == true
            ? ApiKeyVisibleTextBox.Text.Trim()
            : ApiKeyPasswordBox.Password.Trim();
        s.Model = ModelComboBox.Text.Trim();

        if (!int.TryParse(TimeoutTextBox.Text.Trim(), out var timeout))
        {
            timeout = 90;
        }
        s.TimeoutSeconds = Math.Clamp(timeout, 10, 600);

        s.ProxyMode = ProxyDirectRadio.IsChecked == true
            ? ProxyMode.Direct
            : ProxyCustomRadio.IsChecked == true
                ? ProxyMode.Custom
                : ProxyMode.System;

        s.ProxyProtocol = ProxyProtocolComboBox.SelectedIndex switch
        {
            1 => ProxyProtocol.Https,
            2 => ProxyProtocol.Socks5,
            _ => ProxyProtocol.Http
        };
        s.ProxyHost = ProxyHostTextBox.Text.Trim();
        if (!int.TryParse(ProxyPortTextBox.Text.Trim(), out var port))
        {
            port = 7890;
        }
        s.ProxyPort = Math.Clamp(port, 1, 65535);
        s.ProxyUsername = ProxyUserTextBox.Text.Trim();
        s.ProxyPassword = ProxyPasswordBox.Password;
        s.BypassProxyOnLocal = BypassLocalCheckBox.IsChecked == true;

        s.UiLanguage = LanguageComboBox.SelectedIndex == 1 ? L.EnUs : L.ZhCn;
        s.MinimizeToTray = MinimizeToTrayCheckBox.IsChecked == true;
        s.GlobalHotKeyEnabled = GlobalHotKeyCheckBox.IsChecked == true;
        s.GlobalHotKey = HotKeyRecorderTextBox.Text.Trim();
        s.AutoReadClipboardOnHotKey = AutoClipboardCheckBox.IsChecked == true;
        s.StartWithWindows = AutoStartCheckBox.IsChecked == true;
        s.AutoCheckUpdates = AutoCheckUpdatesCheckBox.IsChecked == true;

        return s;
    }

    private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguageEvent) return;
        var selectedLang = LanguageComboBox.SelectedIndex == 1 ? L.EnUs : L.ZhCn;
        L.SetLanguage(selectedLang);
        ApplyLocalization();
    }

    private void UseAvayaDefaultButton_Click(object sender, RoutedEventArgs e)
    {
        var wasThirdParty = !string.IsNullOrWhiteSpace(BaseUrlTextBox.Text) &&
                            !BaseUrlTextBox.Text.Contains("avaya.com", StringComparison.OrdinalIgnoreCase);
        BaseUrlTextBox.Text = AppSettings.DefaultAvayaBaseUrl;
        if (wasThirdParty)
        {
            ApiKeyPasswordBox.Password = string.Empty;
            ApiKeyVisibleTextBox.Text = string.Empty;
        }
    }

    private void GetAvayaKeyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(AppSettings.AvayaApiKeyGuideUrl) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void BaseUrlTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateResolvedUrlPreview();
    }

    private void UpdateResolvedUrlPreview()
    {
        if (ResolvedUrlPreviewText is null) return;
        try
        {
            var resolved = OpenAiCompatibleClient.NormalizeChatCompletionsUrl(BaseUrlTextBox.Text, L.IsEnglish);
            ResolvedUrlPreviewText.Text = L.Format("Settings.ResolvedUrl", resolved);
            ResolvedUrlPreviewText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        }
        catch (OpenAiClientException ex)
        {
            ResolvedUrlPreviewText.Text = ex.Message;
            ResolvedUrlPreviewText.Foreground = (Brush)FindResource("BrandRedBrush");
        }
    }

    private void ShowApiKeyToggle_Click(object sender, RoutedEventArgs e)
    {
        if (ShowApiKeyToggle.IsChecked == true)
        {
            ApiKeyVisibleTextBox.Text = ApiKeyPasswordBox.Password;
            ApiKeyPasswordBox.Visibility = Visibility.Collapsed;
            ApiKeyVisibleTextBox.Visibility = Visibility.Visible;
            ShowApiKeyToggle.Content = L.Get("Settings.Hide");
        }
        else
        {
            ApiKeyPasswordBox.Password = ApiKeyVisibleTextBox.Text;
            ApiKeyVisibleTextBox.Visibility = Visibility.Collapsed;
            ApiKeyPasswordBox.Visibility = Visibility.Visible;
            ShowApiKeyToggle.Content = L.Get("Settings.Show");
        }
    }

    private void ProxyModeRadio_Changed(object sender, RoutedEventArgs e)
    {
        UpdateCustomProxyPanelState();
    }

    private void UpdateCustomProxyPanelState()
    {
        if (CustomProxyPanel is null) return;
        var isCustom = ProxyCustomRadio.IsChecked == true;
        CustomProxyPanel.IsEnabled = isCustom;
        CustomProxyPanel.Opacity = isCustom ? 1.0 : 0.45;
    }

    private async void TestConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        _testCts?.Cancel();
        _testCts?.Dispose();
        _testCts = new CancellationTokenSource();

        var candidate = BuildSettingsFromControls();
        TestConnectionButton.IsEnabled = false;
        TestResultText.Visibility = Visibility.Visible;
        TestResultText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        TestResultText.Text = L.Get("Settings.Testing");

        try
        {
            var result = await _aiClient.TestConnectionAndListModelsAsync(candidate, _testCts.Token);
            TestResultText.Text = result.Message;
            TestResultText.Foreground = result.Success
                ? new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D))
                : (Brush)FindResource("BrandRedBrush");

            if (result.Models.Count > 0)
            {
                var currentText = ModelComboBox.Text;
                ModelComboBox.ItemsSource = result.Models;
                ModelComboBox.Text = string.IsNullOrWhiteSpace(currentText) ? result.Models[0] : currentText;
            }
        }
        finally
        {
            TestConnectionButton.IsEnabled = true;
        }
    }

    private void HotKeyRecorderTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Back || key == Key.Delete)
        {
            HotKeyRecorderTextBox.Text = string.Empty;
            return;
        }

        var formatted = GlobalHotKeyManager.FormatHotKey(Keyboard.Modifiers, key);
        if (!string.IsNullOrEmpty(formatted))
        {
            HotKeyRecorderTextBox.Text = formatted;
        }
    }

    // --- Tab 2: Actions Management ---

    private void ActionsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionEditorState();
    }

    private void UpdateActionEditorState()
    {
        _suppressActionEditorEvents = true;
        try
        {
            if (ActionsListBox.SelectedItem is TextAction selected)
            {
                ActionEditorGrid.IsEnabled = true;
                ActionNameTextBox.Text = selected.Name;
                ActionEnabledCheckBox.IsChecked = selected.IsEnabled;
                ActionPromptTextBox.Text = selected.Prompt;
            }
            else
            {
                ActionEditorGrid.IsEnabled = false;
                ActionNameTextBox.Text = string.Empty;
                ActionEnabledCheckBox.IsChecked = false;
                ActionPromptTextBox.Text = string.Empty;
            }
        }
        finally
        {
            _suppressActionEditorEvents = false;
        }
    }

    private void ActionEditor_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressActionEditorEvents || ActionsListBox.SelectedItem is not TextAction selected)
        {
            return;
        }

        selected.Name = ActionNameTextBox.Text;
        selected.IsEnabled = ActionEnabledCheckBox.IsChecked == true;
        selected.Prompt = ActionPromptTextBox.Text;
        ActionsListBox.Items.Refresh();
    }

    private void AddActionButton_Click(object sender, RoutedEventArgs e)
    {
        var newAction = new TextAction
        {
            Name = L.Get("Settings.NewActionName"),
            IsEnabled = true,
            Prompt = L.Get("Settings.NewActionPrompt")
        };
        _editableActions.Add(newAction);
        ActionsListBox.SelectedItem = newAction;
        ActionNameTextBox.Focus();
        ActionNameTextBox.SelectAll();
    }

    private void DeleteActionButton_Click(object sender, RoutedEventArgs e)
    {
        var idx = ActionsListBox.SelectedIndex;
        if (idx < 0) return;

        _editableActions.RemoveAt(idx);
        if (_editableActions.Count > 0)
        {
            ActionsListBox.SelectedIndex = Math.Min(idx, _editableActions.Count - 1);
        }
        else
        {
            UpdateActionEditorState();
        }
    }

    private void MoveUpActionButton_Click(object sender, RoutedEventArgs e)
    {
        var idx = ActionsListBox.SelectedIndex;
        if (idx <= 0) return;

        _editableActions.Move(idx, idx - 1);
        ActionsListBox.SelectedIndex = idx - 1;
    }

    private void MoveDownActionButton_Click(object sender, RoutedEventArgs e)
    {
        var idx = ActionsListBox.SelectedIndex;
        if (idx < 0 || idx >= _editableActions.Count - 1) return;

        _editableActions.Move(idx, idx + 1);
        ActionsListBox.SelectedIndex = idx + 1;
    }

    private void ResetActionsButton_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            this,
            L.Get("Settings.ResetConfirmBody"),
            L.Get("Settings.ResetConfirmTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        _editableActions.Clear();
        foreach (var item in TextAction.CreateDefaults(L.CurrentLanguage))
        {
            _editableActions.Add(item);
        }

        ActionsListBox.SelectedIndex = 0;
    }

    // --- Save & Cancel ---

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var candidate = BuildSettingsFromControls();

        try
        {
            _ = OpenAiCompatibleClient.NormalizeChatCompletionsUrl(candidate.BaseUrl, L.IsEnglish);
        }
        catch (OpenAiClientException ex)
        {
            MainTabControl.SelectedIndex = 0;
            MessageBox.Show(this, ex.Message, L.Get("Settings.ValidationTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (candidate.ProxyMode == ProxyMode.Custom)
        {
            try
            {
                _ = ProxyHttpClientFactory.BuildProxyUri(candidate);
            }
            catch (Exception ex)
            {
                MainTabControl.SelectedIndex = 0;
                MessageBox.Show(this, ex.Message, L.Get("Settings.ProxyValidationTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        if (candidate.GlobalHotKeyEnabled &&
            !GlobalHotKeyManager.TryParseHotKey(candidate.GlobalHotKey, out _, out _))
        {
            MainTabControl.SelectedIndex = 0;
            MessageBox.Show(this, L.Get("Settings.HotKeyInvalid"), L.Get("Settings.HotKeyValidationTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var cleanedActions = _editableActions
            .Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .Select(a =>
            {
                var c = a.Clone();
                c.Name = c.Name.Trim();
                return c;
            })
            .ToList();

        if (cleanedActions.Count == 0)
        {
            MainTabControl.SelectedIndex = 1;
            MessageBox.Show(this, L.Get("Settings.ActionEmptyError"), L.Get("Settings.ActionValidationTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!string.IsNullOrWhiteSpace(candidate.BaseUrl) &&
            (!string.IsNullOrWhiteSpace(candidate.ApiKey) || !candidate.BaseUrl.Contains("avaya.com", StringComparison.OrdinalIgnoreCase)))
        {
            candidate.HasCompletedInitialSetup = true;
        }

        UpdatedSettings = candidate;
        UpdatedActions = cleanedActions;
        DialogResult = true;
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();

        var candidate = BuildSettingsFromControls();
        CheckUpdatesButton.IsEnabled = false;
        ViewUpdateButton.Visibility = Visibility.Collapsed;
        UpdateStatusText.Visibility = Visibility.Visible;
        UpdateStatusText.Foreground = (Brush)FindResource("TextSecondaryBrush");
        UpdateStatusText.Text = L.Get("Main.CheckingUpdates");

        try
        {
            var result = await _updateService.CheckForUpdatesAsync(candidate, _currentVersion, _updateCts.Token);
            UpdateStatusText.Text = result.Message;
            UpdateStatusText.Foreground = result.Success
                ? new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D))
                : (Brush)FindResource("BrandRedBrush");

            if (result.Success)
            {
                UpdatedSettings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
            }

            if (result.Success && result.HasUpdate)
            {
                DiscoveredUpdate = result;
                ViewUpdateButton.Content = L.Format("Settings.ViewUpdate", result.LatestVersion);
                ViewUpdateButton.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void ViewUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (DiscoveredUpdate is null) return;
        var candidate = BuildSettingsFromControls();
        var dialog = new UpdateWindow(candidate, _updateService, DiscoveredUpdate)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _testCts?.Cancel();
        _updateCts?.Cancel();
        L.SetLanguage(_originalLanguage);
        DialogResult = false;
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DialogResult != true)
        {
            L.SetLanguage(_originalLanguage);
        }

        _testCts?.Cancel();
        _testCts?.Dispose();
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        base.OnClosed(e);
    }
}
