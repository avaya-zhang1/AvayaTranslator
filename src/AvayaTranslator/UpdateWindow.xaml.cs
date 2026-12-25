using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using AvayaTranslator.Core.Models;
using AvayaTranslator.Core.Services;
using AvayaTranslator.Services;

namespace AvayaTranslator;

public partial class UpdateWindow : Window
{
    private sealed class AssetDisplayItem(UpdateReleaseAsset asset)
    {
        public UpdateReleaseAsset Asset { get; } = asset;

        public override string ToString()
        {
            if (Asset.Size <= 0) return Asset.Name;
            var sizeStr = Asset.Size >= 1024 * 1024
                ? $"{Asset.Size / (1024.0 * 1024.0):F1} MB"
                : $"{Asset.Size / 1024.0:F0} KB";
            return $"{Asset.Name} ({sizeStr})";
        }
    }

    private readonly AppSettings _settings;
    private readonly UpdateService _updateService;
    private readonly UpdateCheckResult _release;
    private CancellationTokenSource? _downloadCts;
    private string? _downloadedFilePath;
    private bool _isDownloading;

    public UpdateWindow(AppSettings settings, UpdateService updateService, UpdateCheckResult release)
    {
        InitializeComponent();

        _settings = settings;
        _updateService = updateService;
        _release = release;

        ThemeService.ThemeChanged += OnThemeChanged;
        ThemeService.ApplyWindowChrome(this);
        ApplyLocalization();
        PopulateContent();
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var notes = string.IsNullOrWhiteSpace(_release.ReleaseNotes)
                ? L.Get("Update.NoReleaseNotes")
                : _release.ReleaseNotes;
            NotesViewer.Document = MarkdownFlowRenderer.Render(notes);
        });
    }

    private void ApplyLocalization()
    {
        Title = L.Get("Update.Title");
        HeadingText.Text = L.Format("Update.NewVersionHeading", _release.LatestVersion);
        VersionCompareText.Text = L.Format("Update.VersionCompare", _release.CurrentVersion, _release.LatestVersion);
        PackageLabel.Text = L.Get("Update.PackageLabel");
        OpenReleasePageButton.Content = L.Get("Update.OpenReleasePage");
        CloseButton.Content = L.Get("Update.Close");
        DownloadButton.Content = L.Get("Update.Download");
    }

    private void PopulateContent()
    {
        var notes = string.IsNullOrWhiteSpace(_release.ReleaseNotes)
            ? L.Get("Update.NoReleaseNotes")
            : _release.ReleaseNotes;
        NotesViewer.Document = MarkdownFlowRenderer.Render(notes);

        var downloadable = _release.Assets
            .Where(a => !a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            .Select(a => new AssetDisplayItem(a))
            .ToList();

        AssetComboBox.ItemsSource = downloadable;

        if (downloadable.Count > 0)
        {
            var preferStandalone = UpdateService.DetectIsStandaloneBuild();
            var preferred = UpdateService.SelectPreferredAsset(_release.Assets, preferStandalone);
            var selected = downloadable.FirstOrDefault(x => x.Asset.Name == preferred?.Name) ?? downloadable[0];
            AssetComboBox.SelectedItem = selected;
        }
        else
        {
            DownloadButton.IsEnabled = false;
        }
    }

    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_downloadedFilePath) && File.Exists(_downloadedFilePath))
        {
            RevealInExplorer(_downloadedFilePath);
            return;
        }

        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }

        if (AssetComboBox.SelectedItem is not AssetDisplayItem item)
        {
            return;
        }

        _isDownloading = true;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();

        AssetComboBox.IsEnabled = false;
        DownloadButton.Content = L.Get("Update.CancelDownload");
        DownloadProgressBar.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = item.Asset.Size <= 0;
        DownloadProgressBar.Value = 0;
        ShowStatus(L.Get("Update.Downloading"), isError: false, isSuccess: false);

        var downloadsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");

        var currentCts = _downloadCts;
        var progress = new Progress<double>(pct =>
        {
            if (!_isDownloading || currentCts.IsCancellationRequested)
            {
                return;
            }

            DownloadProgressBar.IsIndeterminate = false;
            DownloadProgressBar.Value = pct;
            ShowStatus(L.Format("Update.DownloadingProgress", pct), isError: false, isSuccess: false);
        });

        try
        {
            var result = await _updateService.DownloadAndVerifyAsync(
                _settings,
                _release,
                item.Asset,
                downloadsDir,
                progress,
                currentCts.Token);

            _isDownloading = false;

            if (result.Success && !string.IsNullOrWhiteSpace(result.LocalFilePath))
            {
                _downloadedFilePath = result.LocalFilePath;
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = 100;
                ShowStatus($"{result.Message}\n{L.Get("Update.ReplaceHint")}", isError: false, isSuccess: true);
                DownloadButton.Content = L.Get("Update.OpenFolder");
                RevealInExplorer(_downloadedFilePath);
            }
            else
            {
                DownloadProgressBar.Visibility = Visibility.Collapsed;
                ShowStatus(result.Message, isError: true, isSuccess: false);
                DownloadButton.Content = L.Get("Update.Download");
            }
        }
        finally
        {
            _isDownloading = false;
            AssetComboBox.IsEnabled = string.IsNullOrWhiteSpace(_downloadedFilePath);
        }
    }

    private void OpenReleasePageButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var url = UpdateService.IsSafeWebUrl(_release.ReleaseUrl)
                ? _release.ReleaseUrl
                : UpdateService.DefaultWebLatestUrl;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        Close();
    }

    private static void RevealInExplorer(string filePath)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
            {
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void ShowStatus(string text, bool isError, bool isSuccess)
    {
        StatusText.Text = text;
        StatusText.Visibility = Visibility.Visible;
        StatusText.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            isError ? "BrandRedBrush" : isSuccess ? "SuccessFgBrush" : "TextSecondaryBrush");
    }

    protected override void OnClosed(EventArgs e)
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        base.OnClosed(e);
    }
}
