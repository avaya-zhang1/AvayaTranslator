using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Navigation;
using AvayaTranslator.Core.Models;
using AvayaTranslator.Core.Services;
using AvayaTranslator.Services;

namespace AvayaTranslator;

public partial class ApiSetupWindow : Window
{
    private readonly OpenAiCompatibleClient _aiClient;
    private CancellationTokenSource? _cts;
    private string _lastThirdPartyUrl = "https://api.openai.com/v1";
    private string _avayaDraftKey = string.Empty;
    private string _thirdPartyDraftKey = string.Empty;
    private string _avayaDraftModel = string.Empty;
    private string _thirdPartyDraftModel = string.Empty;
    private bool _isInitializing = true;
    private bool _currentlyAvaya;

    public AppSettings UpdatedSettings { get; private set; }
    public bool OpenFullSettingsRequested { get; private set; }

    public ApiSetupWindow(AppSettings currentSettings, OpenAiCompatibleClient aiClient)
    {
        InitializeComponent();
        _aiClient = aiClient;
        UpdatedSettings = currentSettings.Clone();

        var isAvaya = string.IsNullOrWhiteSpace(UpdatedSettings.BaseUrl) ||
                      UpdatedSettings.BaseUrl.Contains("avaya.com", StringComparison.OrdinalIgnoreCase);

        _currentlyAvaya = isAvaya;
        if (isAvaya)
        {
            _avayaDraftKey = UpdatedSettings.ApiKey;
            _avayaDraftModel = UpdatedSettings.Model;
        }
        else
        {
            _lastThirdPartyUrl = UpdatedSettings.BaseUrl;
            _thirdPartyDraftKey = UpdatedSettings.ApiKey;
            _thirdPartyDraftModel = UpdatedSettings.Model;
        }

        AvayaProviderRadio.IsChecked = isAvaya;
        ThirdPartyProviderRadio.IsChecked = !isAvaya;

        BaseUrlTextBox.Text = isAvaya ? AppSettings.DefaultAvayaBaseUrl : UpdatedSettings.BaseUrl;
        SetApiKeyInput(UpdatedSettings.ApiKey);
        ModelComboBox.Text = UpdatedSettings.Model;

        _isInitializing = false;
        ThemeService.ApplyWindowChrome(this);
        UpdateProviderUi();
        ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        Title = L.Get("Setup.Title");
        HeadingText.Text = L.Get("Setup.Heading");
        SubheadingText.Text = L.Get("Setup.Subheading");
        QuickLangButton.Content = L.IsEnglish ? "简体中文" : "English";

        AvayaProviderRadio.Content = L.Get("Setup.ProviderAvaya");
        ThirdPartyProviderRadio.Content = L.Get("Setup.ProviderThirdParty");
        AvayaGuideLabelText.Text = L.Get("Setup.AvayaGuideLabel");
        OpenKeyPageButton.Content = L.Get("Setup.OpenKeyPage");
        ThirdPartyGuideText.Text = L.Get("Setup.ThirdPartyGuide");

        BaseUrlLabel.Text = L.Get("Setup.BaseUrl");
        ApiKeyLabel.Text = L.Get("Setup.ApiKey");
        ShowKeyToggle.Content = ShowKeyToggle.IsChecked == true ? L.Get("Settings.Hide") : L.Get("Settings.Show");
        ModelLabel.Text = L.Get("Setup.Model");
        TestFetchButton.Content = L.Get("Setup.TestAndFetch");
        ModelHintText.Text = L.Get("Setup.ModelHint");

        OpenProxySettingsButton.Content = L.Get("Setup.OpenProxySettings");
        SkipButton.Content = L.Get("Setup.Skip");
        SaveAndStartButton.Content = L.Get("Setup.SaveAndStart");
    }

    private void QuickLangButton_Click(object sender, RoutedEventArgs e)
    {
        var next = L.IsEnglish ? L.ZhCn : L.EnUs;
        UpdatedSettings.UiLanguage = next;
        L.SetLanguage(next);
        ApplyLocalization();
    }

    private string GetCurrentApiKeyInput()
    {
        return ShowKeyToggle.IsChecked == true
            ? ApiKeyVisibleTextBox.Text.Trim()
            : ApiKeyPasswordBox.Password.Trim();
    }

    private void SetApiKeyInput(string key)
    {
        ApiKeyPasswordBox.Password = key;
        ApiKeyVisibleTextBox.Text = key;
    }

    private void ProviderRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing || AvayaGuideBox is null || ThirdPartyGuideBox is null) return;

        var isAvaya = AvayaProviderRadio.IsChecked == true;
        if (isAvaya == _currentlyAvaya)
        {
            UpdateProviderUi();
            return;
        }

        // 切换服务商时隔离凭据和模型草稿，避免将 Avaya API Key 误发往第三方端点（或反之）
        if (_currentlyAvaya)
        {
            _avayaDraftKey = GetCurrentApiKeyInput();
            _avayaDraftModel = ModelComboBox.Text.Trim();
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(BaseUrlTextBox.Text) &&
                !BaseUrlTextBox.Text.Contains("avaya.com", StringComparison.OrdinalIgnoreCase))
            {
                _lastThirdPartyUrl = BaseUrlTextBox.Text.Trim();
            }

            _thirdPartyDraftKey = GetCurrentApiKeyInput();
            _thirdPartyDraftModel = ModelComboBox.Text.Trim();
        }

        _currentlyAvaya = isAvaya;
        ModelComboBox.ItemsSource = null;

        if (isAvaya)
        {
            BaseUrlTextBox.Text = AppSettings.DefaultAvayaBaseUrl;
            SetApiKeyInput(_avayaDraftKey);
            ModelComboBox.Text = _avayaDraftModel;
        }
        else
        {
            BaseUrlTextBox.Text = _lastThirdPartyUrl;
            SetApiKeyInput(_thirdPartyDraftKey);
            ModelComboBox.Text = _thirdPartyDraftModel;
        }

        StatusText.Visibility = Visibility.Collapsed;
        UpdateProviderUi();
    }

    private void UpdateProviderUi()
    {
        var isAvaya = AvayaProviderRadio.IsChecked == true;
        AvayaGuideBox.Visibility = isAvaya ? Visibility.Visible : Visibility.Collapsed;
        ThirdPartyGuideBox.Visibility = isAvaya ? Visibility.Collapsed : Visibility.Visible;
        BaseUrlTextBox.IsReadOnly = isAvaya;
        BaseUrlTextBox.Opacity = isAvaya ? 0.75 : 1.0;
    }

    private void ShowKeyToggle_Click(object sender, RoutedEventArgs e)
    {
        if (ShowKeyToggle.IsChecked == true)
        {
            ApiKeyVisibleTextBox.Text = ApiKeyPasswordBox.Password;
            ApiKeyPasswordBox.Visibility = Visibility.Collapsed;
            ApiKeyVisibleTextBox.Visibility = Visibility.Visible;
            ShowKeyToggle.Content = L.Get("Settings.Hide");
        }
        else
        {
            ApiKeyPasswordBox.Password = ApiKeyVisibleTextBox.Text;
            ApiKeyVisibleTextBox.Visibility = Visibility.Collapsed;
            ApiKeyPasswordBox.Visibility = Visibility.Visible;
            ShowKeyToggle.Content = L.Get("Settings.Show");
        }
    }

    private void AvayaKeyHyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        OpenBrowserUrl(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void OpenKeyPageButton_Click(object sender, RoutedEventArgs e)
    {
        OpenBrowserUrl(AppSettings.AvayaApiKeyGuideUrl);
    }

    private static void OpenBrowserUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private AppSettings CaptureCandidateSettings()
    {
        var s = UpdatedSettings.Clone();
        s.BaseUrl = BaseUrlTextBox.Text.Trim();
        s.ApiKey = ShowKeyToggle.IsChecked == true
            ? ApiKeyVisibleTextBox.Text.Trim()
            : ApiKeyPasswordBox.Password.Trim();
        s.Model = ModelComboBox.Text.Trim();
        s.UiLanguage = L.CurrentLanguage;
        return s;
    }

    private async void TestFetchButton_Click(object sender, RoutedEventArgs e)
    {
        await FetchModelsAsync();
    }

    private async Task<bool> FetchModelsAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        var candidate = CaptureCandidateSettings();
        TestFetchButton.IsEnabled = false;
        SaveAndStartButton.IsEnabled = false;
        ShowStatus(L.Get("Settings.Testing"), isError: false, isSuccess: false);

        try
        {
            var res = await _aiClient.TestConnectionAndListModelsAsync(candidate, _cts.Token);
            ShowStatus(res.Message, isError: !res.Success, isSuccess: res.Success);

            if (res.Models.Count > 0)
            {
                var current = ModelComboBox.Text.Trim();
                ModelComboBox.ItemsSource = res.Models;
                if (string.IsNullOrWhiteSpace(current))
                {
                    ModelComboBox.Text = res.Models[0];
                    ShowStatus($"{res.Message} {L.Format("Setup.AutoSelectingModel", res.Models[0])}", isError: false, isSuccess: true);
                }
                else
                {
                    ModelComboBox.Text = current;
                }
            }

            return res.Success;
        }
        finally
        {
            TestFetchButton.IsEnabled = true;
            SaveAndStartButton.IsEnabled = true;
        }
    }

    private async void SaveAndStartButton_Click(object sender, RoutedEventArgs e)
    {
        var candidate = CaptureCandidateSettings();

        try
        {
            _ = OpenAiCompatibleClient.NormalizeChatCompletionsUrl(candidate.BaseUrl, L.IsEnglish);
        }
        catch (OpenAiClientException ex)
        {
            ShowStatus(ex.Message, isError: true, isSuccess: false);
            return;
        }

        var isAvaya = AvayaProviderRadio.IsChecked == true;
        if (isAvaya && string.IsNullOrWhiteSpace(candidate.ApiKey))
        {
            ShowStatus(L.Get("Setup.NeedApiKeyAvaya"), isError: true, isSuccess: false);
            ApiKeyPasswordBox.Focus();
            return;
        }

        // 如果还没选模型，先尝试自动拉取一次 /models 帮用户填上
        if (string.IsNullOrWhiteSpace(candidate.Model))
        {
            await FetchModelsAsync();
            candidate = CaptureCandidateSettings();
            if (string.IsNullOrWhiteSpace(candidate.Model))
            {
                ShowStatus(L.Get("Setup.NeedModel"), isError: true, isSuccess: false);
                ModelComboBox.Focus();
                return;
            }
        }

        candidate.HasCompletedInitialSetup = true;
        UpdatedSettings = candidate;
        DialogResult = true;
    }

    private void OpenProxySettingsButton_Click(object sender, RoutedEventArgs e)
    {
        UpdatedSettings = CaptureCandidateSettings();
        OpenFullSettingsRequested = true;
        DialogResult = true;
    }

    private void SkipButton_Click(object sender, RoutedEventArgs e)
    {
        UpdatedSettings = CaptureCandidateSettings();
        DialogResult = false;
    }

    private void ShowStatus(string message, bool isError, bool isSuccess)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
        StatusText.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            isError ? "BrandRedBrush" : isSuccess ? "SuccessFgBrush" : "TextSecondaryBrush");
    }

    protected override void OnClosed(EventArgs e)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        base.OnClosed(e);
    }
}
