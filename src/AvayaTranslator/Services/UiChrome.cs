using System.Windows;

namespace AvayaTranslator.Services;

public static class UiChrome
{
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.RegisterAttached(
            "CornerRadius",
            typeof(CornerRadius),
            typeof(UiChrome),
            new FrameworkPropertyMetadata(new CornerRadius(7)));

    public static CornerRadius GetCornerRadius(DependencyObject obj) =>
        (CornerRadius)obj.GetValue(CornerRadiusProperty);

    public static void SetCornerRadius(DependencyObject obj, CornerRadius value) =>
        obj.SetValue(CornerRadiusProperty, value);
}
