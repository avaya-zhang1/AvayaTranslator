using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AvayaTranslator.Core.Models;
using Microsoft.Win32;

namespace AvayaTranslator.Services;

/// <summary>
/// 管理 Windows 11 Fluent 浅色/深色动态主题与原生 DWM 标题栏配色同步（零额外依赖）。
/// </summary>
public static class ThemeService
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;

    private static AppThemeMode _currentMode = AppThemeMode.System;
    private static AppFontSizePreset _currentFontSizePreset = AppFontSizePreset.Normal;
    private static bool _isDark;
    private static bool _themeApplied;
    private static bool _fontSizeApplied;
    private static bool _watcherStarted;

    internal static Func<bool>? SystemDarkThemeDetectorOverride { get; set; }

    public static AppThemeMode CurrentMode => _currentMode;
    public static AppFontSizePreset CurrentFontSizePreset => _currentFontSizePreset;
    public static bool IsDark => _isDark;

    public static event EventHandler? ThemeChanged;

    public readonly record struct FontMetrics(
        double Editor,
        double Placeholder,
        double Reasoning,
        double Code,
        double LineHeight,
        double Heading1,
        double Heading2,
        double Heading3,
        double HistoryInput,
        double HistoryOutput);

    public static FontMetrics GetFontMetrics(AppFontSizePreset preset)
    {
        return preset switch
        {
            AppFontSizePreset.Small => new FontMetrics(12.5, 12.0, 11.5, 11.5, 20.5, 15.5, 14.0, 13.0, 11.5, 11.0),
            AppFontSizePreset.Large => new FontMetrics(16.0, 15.5, 14.0, 14.5, 27.0, 20.0, 17.5, 16.5, 13.0, 12.5),
            AppFontSizePreset.ExtraLarge => new FontMetrics(18.5, 17.5, 15.5, 16.5, 31.0, 23.0, 20.0, 19.0, 14.0, 13.5),
            _ => new FontMetrics(14.0, 13.5, 12.5, 13.0, 23.5, 17.5, 15.5, 14.5, 12.0, 11.5)
        };
    }

    public static void ApplyFontSize(AppFontSizePreset preset)
    {
        if (_fontSizeApplied && _currentFontSizePreset == preset)
        {
            return;
        }

        _currentFontSizePreset = preset;
        _fontSizeApplied = true;
        var m = GetFontMetrics(preset);

        if (Application.Current is { Resources: { } resources })
        {
            resources["EditorFontSize"] = m.Editor;
            resources["PlaceholderFontSize"] = m.Placeholder;
            resources["ReasoningFontSize"] = m.Reasoning;
            resources["HistoryInputFontSize"] = m.HistoryInput;
            resources["HistoryOutputFontSize"] = m.HistoryOutput;
        }

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void StartSystemThemeWatcher()
    {
        if (_watcherStarted || !OperatingSystem.IsWindows())
        {
            return;
        }

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _watcherStarted = true;
    }

    public static void StopSystemThemeWatcher()
    {
        if (!_watcherStarted || !OperatingSystem.IsWindows())
        {
            return;
        }

        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _watcherStarted = false;
    }

    public static void RefreshSystemThemeIfFollowing()
    {
        if (_currentMode != AppThemeMode.System)
        {
            return;
        }

        var systemDark = DetectSystemDarkTheme();
        if (systemDark != _isDark)
        {
            ApplyTheme(AppThemeMode.System);
        }
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _currentMode != AppThemeMode.System)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        _ = dispatcher.BeginInvoke(RefreshSystemThemeIfFollowing);
    }

    public static bool DetectSystemDarkTheme()
    {
        if (SystemDarkThemeDetectorOverride is not null)
        {
            return SystemDarkThemeDetectorOverride();
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value)
            {
                return value == 0;
            }
        }
        catch
        {
        }

        return false;
    }

    public static void ApplyTheme(AppThemeMode mode)
    {
        var dark = mode switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            _ => DetectSystemDarkTheme()
        };

        if (_themeApplied && _currentMode == mode && _isDark == dark)
        {
            return;
        }

        var visualChanged = !_themeApplied || _isDark != dark;
        _currentMode = mode;
        _isDark = dark;
        _themeApplied = true;

        if (!visualChanged)
        {
            return;
        }

        if (Application.Current is { Resources: { } resources })
        {
            if (dark)
            {
                ApplyDarkResources(resources);
            }
            else
            {
                ApplyLightResources(resources);
            }

            foreach (Window win in Application.Current.Windows)
            {
                ApplyWindowChrome(win);
            }
        }

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    public static void ApplyWindowChrome(Window window)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var helper = new WindowInteropHelper(window);
        if (helper.Handle == IntPtr.Zero)
        {
            window.SourceInitialized -= OnWindowSourceInitialized;
            window.SourceInitialized += OnWindowSourceInitialized;
            return;
        }

        ApplyDwmAttributes(helper.Handle, _isDark);
    }

    private static void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window win)
        {
            win.SourceInitialized -= OnWindowSourceInitialized;
            var hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ApplyDwmAttributes(hwnd, _isDark);
            }
        }
    }

    private static void ApplyDwmAttributes(IntPtr hwnd, bool dark)
    {
        try
        {
            int useDark = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));

            // COLORREF 格式为 0x00BBGGRR，与 CanvasBgBrush 严格一致，让 Windows 11 原生标题栏与界面无缝融合
            int captionColorRef = dark
                ? ToColorRef(0x1C, 0x1E, 0x22)
                : ToColorRef(0xF3, 0xF5, 0xF8);
            _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColorRef, sizeof(int));
        }
        catch
        {
            // Windows 10 旧版忽略 DWMWA_CAPTION_COLOR
        }
    }

    private static int ToColorRef(byte r, byte g, byte b) => r | (g << 8) | (b << 16);

    private static void ApplyLightResources(ResourceDictionary r)
    {
        SetBrush(r, "BrandRedBrush", 0xDA, 0x29, 0x1C);
        SetBrush(r, "BrandRedHoverBrush", 0xBE, 0x20, 0x15);
        SetBrush(r, "BrandRedPressedBrush", 0x9F, 0x1A, 0x11);
        SetBrush(r, "BrandSoftBgBrush", 0xFE, 0xF2, 0xF2);
        SetBrush(r, "BrandSoftBorderBrush", 0xF8, 0xC6, 0xC2);
        SetBrush(r, "BrandGuideTextBrush", 0x7F, 0x1D, 0x1D);

        SetBrush(r, "CanvasBgBrush", 0xF3, 0xF5, 0xF8);
        SetBrush(r, "NavBgBrush", 0xEB, 0xEF, 0xF4);
        SetBrush(r, "CardBgBrush", 0xFF, 0xFF, 0xFF);
        SetBrush(r, "CardSubtleBgBrush", 0xF8, 0xFA, 0xFC);
        SetBrush(r, "BorderBrushLight", 0xE2, 0xE6, 0xEC);
        SetBrush(r, "BorderStrongBrush", 0xCB, 0xD3, 0xDE);

        SetBrush(r, "TextPrimaryBrush", 0x18, 0x18, 0x1B);
        SetBrush(r, "TextSecondaryBrush", 0x64, 0x74, 0x8B);
        SetBrush(r, "TextMutedBrush", 0x94, 0xA3, 0xB8);

        SetBrush(r, "SubtleBgBrush", 0xEE, 0xF2, 0xF6);
        SetBrush(r, "SubtleHoverBrush", 0xE2, 0xE8, 0xF0);
        SetBrush(r, "InputBgBrush", 0xFF, 0xFF, 0xFF);
        SetBrush(r, "InputDisabledBgBrush", 0xF1, 0xF5, 0xF9);

        SetBrush(r, "SuccessBgBrush", 0xEC, 0xFD, 0xF5);
        SetBrush(r, "SuccessHoverBrush", 0xD1, 0xFA, 0xE5);
        SetBrush(r, "SuccessBorderBrush", 0xA7, 0xF3, 0xD0);
        SetBrush(r, "SuccessFgBrush", 0x15, 0x80, 0x3D);
        SetBrush(r, "StatusDotOkBrush", 0x22, 0xC5, 0x5E);

        SetBrush(r, "ToggleTrackOffBrush", 0xCB, 0xD5, 0xE1);
        SetBrush(r, "ScrollThumbBrush", 0xCB, 0xD5, 0xE1);
        SetBrush(r, "ScrollThumbHoverBrush", 0x94, 0xA3, 0xB8);
    }

    private static void ApplyDarkResources(ResourceDictionary r)
    {
        SetBrush(r, "BrandRedBrush", 0xEF, 0x44, 0x44);
        SetBrush(r, "BrandRedHoverBrush", 0xDC, 0x26, 0x26);
        SetBrush(r, "BrandRedPressedBrush", 0xB9, 0x1C, 0x1C);
        SetBrush(r, "BrandSoftBgBrush", 0x3B, 0x22, 0x25);
        SetBrush(r, "BrandSoftBorderBrush", 0x7F, 0x2D, 0x32);
        SetBrush(r, "BrandGuideTextBrush", 0xFC, 0xA5, 0xA5);

        SetBrush(r, "CanvasBgBrush", 0x1C, 0x1E, 0x22);
        SetBrush(r, "NavBgBrush", 0x16, 0x18, 0x1C);
        SetBrush(r, "CardBgBrush", 0x25, 0x28, 0x2E);
        SetBrush(r, "CardSubtleBgBrush", 0x2D, 0x31, 0x38);
        SetBrush(r, "BorderBrushLight", 0x36, 0x3B, 0x44);
        SetBrush(r, "BorderStrongBrush", 0x4B, 0x52, 0x60);

        SetBrush(r, "TextPrimaryBrush", 0xF3, 0xF4, 0xF6);
        SetBrush(r, "TextSecondaryBrush", 0x9C, 0xA3, 0xAF);
        SetBrush(r, "TextMutedBrush", 0x6B, 0x72, 0x80);

        SetBrush(r, "SubtleBgBrush", 0x2E, 0x32, 0x3A);
        SetBrush(r, "SubtleHoverBrush", 0x38, 0x3E, 0x48);
        SetBrush(r, "InputBgBrush", 0x1E, 0x21, 0x26);
        SetBrush(r, "InputDisabledBgBrush", 0x2A, 0x2D, 0x34);

        SetBrush(r, "SuccessBgBrush", 0x18, 0x33, 0x24);
        SetBrush(r, "SuccessHoverBrush", 0x1E, 0x42, 0x2E);
        SetBrush(r, "SuccessBorderBrush", 0x28, 0x5E, 0x3E);
        SetBrush(r, "SuccessFgBrush", 0x4A, 0xDE, 0x80);
        SetBrush(r, "StatusDotOkBrush", 0x4A, 0xDE, 0x80);

        SetBrush(r, "ToggleTrackOffBrush", 0x47, 0x55, 0x69);
        SetBrush(r, "ScrollThumbBrush", 0x4B, 0x55, 0x63);
        SetBrush(r, "ScrollThumbHoverBrush", 0x6B, 0x72, 0x80);
    }

    private static void SetBrush(ResourceDictionary r, string key, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        r[key] = brush;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);
}
