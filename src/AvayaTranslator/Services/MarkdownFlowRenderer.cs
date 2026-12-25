using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace AvayaTranslator.Services;

/// <summary>
/// 轻量原生 WPF Markdown 渲染器（不依赖 WebView2）。
/// 支持标题、加粗、斜体、行内代码、代码块、无序/有序列表和段落。
/// </summary>
public static partial class MarkdownFlowRenderer
{
    private static readonly FontFamily UiFont = new("Segoe UI, Microsoft YaHei UI");
    private static readonly FontFamily CodeFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly Brush TextBrush = CreateFrozenBrush(0x1F, 0x29, 0x37);
    private static readonly Brush HeadingBrush = CreateFrozenBrush(0x11, 0x18, 0x27);
    private static readonly Brush CodeBgBrush = CreateFrozenBrush(0xF3, 0xF4, 0xF6);
    private static readonly Brush CodeBorderBrush = CreateFrozenBrush(0xE5, 0xE7, 0xEB);
    private static readonly Brush CodeTextBrush = CreateFrozenBrush(0xB9, 0x1C, 0x1C);
    private static readonly Brush QuoteBorderBrush = CreateFrozenBrush(0xD1, 0xD5, 0xDB);
    private static readonly Brush QuoteTextBrush = CreateFrozenBrush(0x4B, 0x55, 0x63);

    public static FlowDocument Render(string? markdown)
    {
        var doc = new FlowDocument
        {
            FontFamily = UiFont,
            FontSize = 14,
            Foreground = TextBrush,
            PagePadding = new Thickness(12, 10, 12, 10),
            LineHeight = 23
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
                    FontSize = 13,
                    Background = CodeBgBrush,
                    BorderBrush = CodeBorderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 4, 0, 8),
                    LineHeight = 20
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
                var p = new Paragraph
                {
                    Foreground = HeadingBrush,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = level switch { 1 => 18, 2 => 16, _ => 14.5 },
                    Margin = new Thickness(0, level == 1 ? 8 : 6, 0, 4)
                };
                AppendInlines(p.Inlines, headingText);
                doc.Blocks.Add(p);
                i++;
                continue;
            }

            // 引用块 >（兼容 > quote 与 >quote）
            if (trimmed.StartsWith('>'))
            {
                var quotePara = new Paragraph
                {
                    Foreground = QuoteTextBrush,
                    BorderBrush = QuoteBorderBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 2, 0, 2),
                    Margin = new Thickness(0, 2, 0, 6)
                };

                var first = true;
                while (i < lines.Length)
                {
                    var qt = lines[i].TrimStart();
                    if (!qt.StartsWith('>')) break;
                    if (!first) quotePara.Inlines.Add(new LineBreak());
                    var content = qt.Length > 1 ? qt[1..].TrimStart() : string.Empty;
                    AppendInlines(quotePara.Inlines, content);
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
                    AppendInlines(itemPara.Inlines, m.Groups[1].Value);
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
                    AppendInlines(itemPara.Inlines, m.Groups[1].Value);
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
                AppendInlines(para.Inlines, curr);
                firstLine = false;
                i++;
            }

            doc.Blocks.Add(para);
        }

        return doc;
    }

    private static void AppendInlines(InlineCollection inlines, string text)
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
                    FontSize = 13,
                    Background = CodeBgBrush,
                    Foreground = CodeTextBrush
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
