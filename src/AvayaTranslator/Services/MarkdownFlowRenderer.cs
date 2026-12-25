using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using AvayaTranslator.Core.Models;

namespace AvayaTranslator.Services;

/// <summary>
/// 轻量原生 WPF Markdown 渲染器（不依赖 WebView2）。
/// 支持标题、加粗、斜体、行内代码、代码块、无序/有序列表和段落。
/// </summary>
public static partial class MarkdownFlowRenderer
{
    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily CodeFont = new("Cascadia Mono, Consolas, Courier New");

    // Light palette
    private static readonly Brush LightTextBrush = CreateFrozenBrush(0x18, 0x18, 0x1B);
    private static readonly Brush LightHeadingBrush = CreateFrozenBrush(0x0F, 0x17, 0x2A);
    private static readonly Brush LightCodeBgBrush = CreateFrozenBrush(0xF1, 0xF5, 0xF9);
    private static readonly Brush LightCodeBorderBrush = CreateFrozenBrush(0xE2, 0xE8, 0xF0);
    private static readonly Brush LightCodeTextBrush = CreateFrozenBrush(0xB9, 0x1C, 0x1C);
    private static readonly Brush LightQuoteBorderBrush = CreateFrozenBrush(0xDA, 0x29, 0x1C);
    private static readonly Brush LightQuoteBgBrush = CreateFrozenBrush(0xF8, 0xFA, 0xFC);
    private static readonly Brush LightQuoteTextBrush = CreateFrozenBrush(0x47, 0x55, 0x69);

    // Dark palette
    private static readonly Brush DarkTextBrush = CreateFrozenBrush(0xF3, 0xF4, 0xF6);
    private static readonly Brush DarkHeadingBrush = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
    private static readonly Brush DarkCodeBgBrush = CreateFrozenBrush(0x1E, 0x21, 0x26);
    private static readonly Brush DarkCodeBorderBrush = CreateFrozenBrush(0x36, 0x3B, 0x44);
    private static readonly Brush DarkCodeTextBrush = CreateFrozenBrush(0xFC, 0xA5, 0xA5);
    private static readonly Brush DarkQuoteBorderBrush = CreateFrozenBrush(0xEF, 0x44, 0x44);
    private static readonly Brush DarkQuoteBgBrush = CreateFrozenBrush(0x2D, 0x31, 0x38);
    private static readonly Brush DarkQuoteTextBrush = CreateFrozenBrush(0xCB, 0xD5, 0xE1);

    private readonly record struct Palette(
        Brush Text,
        Brush Heading,
        Brush CodeBg,
        Brush CodeBorder,
        Brush CodeText,
        Brush QuoteBorder,
        Brush QuoteBg,
        Brush QuoteText);

    public static FlowDocument Render(string? markdown, bool? isDark = null, AppFontSizePreset? fontSizePreset = null)
    {
        var dark = isDark ?? ThemeService.IsDark;
        var metrics = ThemeService.GetFontMetrics(fontSizePreset ?? ThemeService.CurrentFontSizePreset);
        var p = dark
            ? new Palette(DarkTextBrush, DarkHeadingBrush, DarkCodeBgBrush, DarkCodeBorderBrush, DarkCodeTextBrush, DarkQuoteBorderBrush, DarkQuoteBgBrush, DarkQuoteTextBrush)
            : new Palette(LightTextBrush, LightHeadingBrush, LightCodeBgBrush, LightCodeBorderBrush, LightCodeTextBrush, LightQuoteBorderBrush, LightQuoteBgBrush, LightQuoteTextBrush);

        var doc = new FlowDocument
        {
            FontFamily = UiFont,
            FontSize = metrics.Editor,
            Foreground = p.Text,
            PagePadding = new Thickness(6, 4, 6, 6),
            LineHeight = metrics.LineHeight
        };

        if (string.IsNullOrEmpty(markdown))
        {
            return doc;
        }

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var i = 0;

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            // 空行跳过
            if (string.IsNullOrWhiteSpace(line))
            {
                i++;
                continue;
            }

            // 围栏代码块 ```
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                i++;
                var sb = new StringBuilder();
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(lines[i]);
                    i++;
                }

                if (i < lines.Length) i++; // skip closing ```

                var codePara = new Paragraph(new Run(sb.ToString()))
                {
                    FontFamily = CodeFont,
                    FontSize = metrics.Code,
                    Foreground = p.Text,
                    Background = p.CodeBg,
                    BorderBrush = p.CodeBorder,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(11, 8, 11, 8),
                    Margin = new Thickness(0, 4, 0, 8),
                    LineHeight = metrics.Code + 7
                };
                doc.Blocks.Add(codePara);
                continue;
            }

            // 标题 # / ## / ###
            var headingMatch = HeadingRegex().Match(trimmed);
            if (headingMatch.Success)
            {
                var level = headingMatch.Groups[1].Value.Length;
                var headingText = headingMatch.Groups[2].Value.Trim();
                var hp = new Paragraph
                {
                    Foreground = p.Heading,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = level switch { 1 => metrics.Heading1, 2 => metrics.Heading2, _ => metrics.Heading3 },
                    Margin = new Thickness(0, level == 1 ? 8 : 6, 0, 4)
                };
                AppendInlines(hp.Inlines, headingText, p, metrics.Code);
                doc.Blocks.Add(hp);
                i++;
                continue;
            }

            // 引用块 >（兼容 > quote 与 >quote）
            if (trimmed.StartsWith('>'))
            {
                var quotePara = new Paragraph
                {
                    Foreground = p.QuoteText,
                    Background = p.QuoteBg,
                    BorderBrush = p.QuoteBorder,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(11, 6, 10, 6),
                    Margin = new Thickness(0, 4, 0, 8)
                };

                var first = true;
                while (i < lines.Length)
                {
                    var qt = lines[i].TrimStart();
                    if (!qt.StartsWith('>')) break;
                    if (!first) quotePara.Inlines.Add(new LineBreak());
                    var content = qt.Length > 1 ? qt[1..].TrimStart() : string.Empty;
                    AppendInlines(quotePara.Inlines, content, p, metrics.Code);
                    first = false;
                    i++;
                }

                doc.Blocks.Add(quotePara);
                continue;
            }

            // 无序列表
            if (BulletRegex().IsMatch(trimmed))
            {
                var list = new List
                {
                    MarkerStyle = TextMarkerStyle.Disc,
                    Margin = new Thickness(0, 2, 0, 6),
                    Padding = new Thickness(20, 0, 0, 0)
                };

                while (i < lines.Length)
                {
                    var m = BulletRegex().Match(lines[i].TrimStart());
                    if (!m.Success) break;
                    var itemPara = new Paragraph { Margin = new Thickness(0, 1, 0, 3) };
                    AppendInlines(itemPara.Inlines, m.Groups[1].Value, p, metrics.Code);
                    list.ListItems.Add(new ListItem(itemPara));
                    i++;
                }

                doc.Blocks.Add(list);
                continue;
            }

            // 有序列表
            if (OrderedRegex().IsMatch(trimmed))
            {
                var list = new List
                {
                    MarkerStyle = TextMarkerStyle.Decimal,
                    Margin = new Thickness(0, 2, 0, 6),
                    Padding = new Thickness(22, 0, 0, 0)
                };

                while (i < lines.Length)
                {
                    var m = OrderedRegex().Match(lines[i].TrimStart());
                    if (!m.Success) break;
                    var itemPara = new Paragraph { Margin = new Thickness(0, 1, 0, 3) };
                    AppendInlines(itemPara.Inlines, m.Groups[1].Value, p, metrics.Code);
                    list.ListItems.Add(new ListItem(itemPara));
                    i++;
                }

                doc.Blocks.Add(list);
                continue;
            }

            // 普通段落（合并连续非特殊行；首行必消费以防止任何边界条件导致死循环）
            var para = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
            var firstLine = true;
            while (i < lines.Length)
            {
                var curr = lines[i];
                var ct = curr.TrimStart();
                if (!firstLine &&
                    (string.IsNullOrWhiteSpace(curr) ||
                     ct.StartsWith("```", StringComparison.Ordinal) ||
                     ct.StartsWith('>') ||
                     HeadingRegex().IsMatch(ct) ||
                     BulletRegex().IsMatch(ct) ||
                     OrderedRegex().IsMatch(ct)))
                {
                    break;
                }

                if (!firstLine) para.Inlines.Add(new LineBreak());
                AppendInlines(para.Inlines, curr, p, metrics.Code);
                firstLine = false;
                i++;
            }

            doc.Blocks.Add(para);
        }

        return doc;
    }

    private static void AppendInlines(InlineCollection inlines, string text, Palette p, double codeFontSize)
    {
        var lastIndex = 0;
        foreach (Match match in InlineTokenRegex().Matches(text))
        {
            if (match.Index > lastIndex)
            {
                inlines.Add(new Run(text[lastIndex..match.Index]));
            }

            if (match.Groups["code"].Success)
            {
                inlines.Add(new Run(match.Groups["code"].Value)
                {
                    FontFamily = CodeFont,
                    FontSize = codeFontSize,
                    Background = p.CodeBg,
                    Foreground = p.CodeText
                });
            }
            else if (match.Groups["bold"].Success)
            {
                inlines.Add(new Bold(new Run(match.Groups["bold"].Value)));
            }
            else if (match.Groups["italic"].Success)
            {
                inlines.Add(new Italic(new Run(match.Groups["italic"].Value)));
            }

            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < text.Length)
        {
            inlines.Add(new Run(text[lastIndex..]));
        }
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    [GeneratedRegex(@"^(#{1,4})\s+(.+)$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^[-*•]\s+(.+)$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^\d+\.\s+(.+)$")]
    private static partial Regex OrderedRegex();

    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<bold>[^*]+)\*\*|\*(?<italic>[^*\r\n]+)\*")]
    private static partial Regex InlineTokenRegex();
}
