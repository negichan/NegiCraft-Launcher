using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace NegiCraftLauncher.App.Avalonia.Views;

/// <summary>
/// 将 Modrinth README 的 Markdown（含常见简单 HTML 标签）渲染为可读的 Avalonia 原生控件树。
/// 与 WPF 侧 <c>BuildMarkdownDocument</c> 的解析规则保持一致。
/// </summary>
internal static class MarkdownView
{
    private static readonly SolidColorBrush BodyFg = new(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush HeadingFg = new(Color.FromRgb(0xFA, 0xFA, 0xFA));
    private static readonly SolidColorBrush MutedFg = new(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush QuoteBorder = new(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CodeBg = new(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush InlineCodeBg = new(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush CodeFg = new(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush HrBrush = new(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush TableHeaderBg = new(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LinkFg = new(Color.FromRgb(0x93, 0xC5, 0xFD));
    private static readonly FontFamily MonoFont = new("Consolas");

    private static readonly Regex InlinePattern = new(
        @"(\[([^\]]+)\]\((https?://[^\s)]+)\))" +
        @"|(`([^`]+)`)" +
        @"|(\*\*([^*]+)\*\*|__([^_]+)__)" +
        @"|(~~([^~]+)~~)" +
        @"|(\*([^*\s][^*]*)\*)" +
        @"|(https?://[^\s<>]+)",
        RegexOptions.Compiled);

    public static Control Build(string? markdown, Action<string> onLinkClick)
    {
        var panel = new StackPanel { Spacing = 0 };
        if (string.IsNullOrWhiteSpace(markdown)) return panel;

        var normalized = NormalizeMarkdown(markdown);
        var lines = normalized.Split('\n');
        var i = 0;
        var inCode = false;
        var codeLines = new List<string>();

        void FlushCodeBlock()
        {
            if (codeLines.Count == 0) return;
            panel.Children.Add(new Border
            {
                Background = CodeBg,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9),
                Margin = new Thickness(0, 4, 0, 10),
                Child = new SelectableTextBlock
                {
                    Text = string.Join("\n", codeLines),
                    FontFamily = MonoFont,
                    FontSize = 12,
                    LineHeight = 18,
                    Foreground = CodeFg,
                    TextWrapping = TextWrapping.Wrap,
                },
            });
            codeLines.Clear();
        }

        while (i < lines.Length)
        {
            var rawLine = lines[i];
            var trimmed = rawLine.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    inCode = false;
                    FlushCodeBlock();
                }
                else
                {
                    inCode = true;
                }
                i++;
                continue;
            }

            if (inCode)
            {
                codeLines.Add(rawLine);
                i++;
                continue;
            }

            if (trimmed.Length == 0)
            {
                i++;
                continue;
            }

            var strippedImgs = Regex.Replace(trimmed, @"!\[[^\]]*\]\([^)]+\)", "").Trim();
            if (strippedImgs.Length == 0)
            {
                i++;
                continue;
            }
            trimmed = strippedImgs;

            // Horizontal rule
            if (trimmed is "---" or "***" or "___" || Regex.IsMatch(trimmed, @"^([-*_]\s*){3,}$"))
            {
                panel.Children.Add(new Border
                {
                    Height = 1,
                    Background = HrBrush,
                    Margin = new Thickness(0, 8, 0, 8),
                });
                i++;
                continue;
            }

            // Heading
            var hMatch = Regex.Match(trimmed, @"^(#{1,6})\s+(.*)$");
            if (hMatch.Success)
            {
                var level = hMatch.Groups[1].Value.Length;
                var tb = CreateInlineTextBlock(
                    hMatch.Groups[2].Value.Trim(),
                    level switch { 1 => 18, 2 => 15.5, 3 => 14, _ => 13 },
                    level switch { 1 => 25, 2 => 22, _ => 20 },
                    HeadingFg,
                    FontWeight.SemiBold,
                    onLinkClick);
                tb.Margin = new Thickness(0, panel.Children.Count == 0 ? 0 : 12, 0, 5);
                panel.Children.Add(tb);
                i++;
                continue;
            }

            // Blockquote
            if (trimmed.StartsWith(">", StringComparison.Ordinal))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith(">", StringComparison.Ordinal))
                {
                    quoteLines.Add(lines[i].Trim().TrimStart('>').Trim());
                    i++;
                }
                var qtb = CreateInlineTextBlock(
                    string.Join("\n", quoteLines),
                    13, 21, MutedFg, FontWeight.Normal, onLinkClick);
                panel.Children.Add(new Border
                {
                    BorderBrush = QuoteBorder,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(12, 2, 0, 2),
                    Margin = new Thickness(2, 4, 0, 8),
                    Child = qtb,
                });
                continue;
            }

            // Pipe table
            if (trimmed.Contains('|') && i + 1 < lines.Length &&
                Regex.IsMatch(lines[i + 1].Trim(), @"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)+\|?$"))
            {
                var tableRows = new List<string[]> { SplitTableRow(trimmed) };
                i += 2;
                while (i < lines.Length && lines[i].Trim().Contains('|') && lines[i].Trim().Length > 0)
                {
                    tableRows.Add(SplitTableRow(lines[i].Trim()));
                    i++;
                }

                var colCount = tableRows.Max(r => r.Length);
                var grid = new Grid { Margin = new Thickness(0, 4, 0, 10) };
                for (var c = 0; c < colCount; c++)
                    grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                for (var r = 0; r < tableRows.Count; r++)
                {
                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    for (var c = 0; c < colCount; c++)
                    {
                        var cellText = c < tableRows[r].Length ? tableRows[r][c] : "";
                        var cell = new Border
                        {
                            Background = r == 0 ? TableHeaderBg : Brushes.Transparent,
                            BorderBrush = HrBrush,
                            BorderThickness = new Thickness(0, 0, 0, 1),
                            Padding = new Thickness(8, 5),
                            Child = CreateInlineTextBlock(
                                cellText, 12.5, 19, BodyFg,
                                r == 0 ? FontWeight.SemiBold : FontWeight.Normal,
                                onLinkClick),
                        };
                        Grid.SetRow(cell, r);
                        Grid.SetColumn(cell, c);
                        grid.Children.Add(cell);
                    }
                }
                panel.Children.Add(grid);
                continue;
            }

            // Bullet or numbered list
            var ulMatch = Regex.Match(trimmed, @"^[-*+]\s+(.*)$");
            var olMatch = Regex.Match(trimmed, @"^(\d+)\.\s+(.*)$");
            if (ulMatch.Success || olMatch.Success)
            {
                var prefix = ulMatch.Success ? "•" : $"{olMatch.Groups[1].Value}.";
                var content = ulMatch.Success ? ulMatch.Groups[1].Value : olMatch.Groups[2].Value;
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto *"),
                    Margin = new Thickness(6, 1, 0, 3),
                };
                var bullet = new TextBlock
                {
                    Text = prefix,
                    FontSize = 13,
                    LineHeight = 21,
                    Foreground = MutedFg,
                    MinWidth = ulMatch.Success ? 14 : 20,
                    Margin = new Thickness(0, 0, 4, 0),
                };
                Grid.SetColumn(bullet, 0);
                var itemText = CreateInlineTextBlock(content, 13, 21, BodyFg, FontWeight.Normal, onLinkClick);
                Grid.SetColumn(itemText, 1);
                row.Children.Add(bullet);
                row.Children.Add(itemText);
                panel.Children.Add(row);
                i++;
                continue;
            }

            // Normal paragraph
            var para = CreateInlineTextBlock(trimmed, 13, 21, BodyFg, FontWeight.Normal, onLinkClick);
            para.Margin = new Thickness(0, 0, 0, 8);
            panel.Children.Add(para);
            i++;
        }

        if (inCode) FlushCodeBlock();
        return panel;
    }

    private static string NormalizeMarkdown(string markdown)
    {
        var normalized = WebUtility.HtmlDecode(markdown.Replace("\r\n", "\n").Replace('\r', '\n'));
        normalized = Regex.Replace(normalized, @"<\s*br\s*/?\s*>", "\n", RegexOptions.IgnoreCase);
        normalized = Regex.Replace(
            normalized,
            @"<\s*a[^>]*href\s*=\s*[""']([^""']+)[""'][^>]*>(.*?)<\s*/\s*a\s*>",
            m =>
            {
                var inner = Regex.Replace(m.Groups[2].Value, @"<[^>]+>", "").Trim();
                return inner.Length > 0 ? $"[{inner}]({m.Groups[1].Value})" : "";
            },
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"<\s*h1[^>]*>(.*?)<\s*/\s*h1\s*>", "\n# $1\n", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"<\s*h2[^>]*>(.*?)<\s*/\s*h2\s*>", "\n## $1\n", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"<\s*h3[^>]*>(.*?)<\s*/\s*h3\s*>", "\n### $1\n", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"<\s*(?:strong|b)[^>]*>(.*?)<\s*/\s*(?:strong|b)\s*>", "**$1**", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"<\s*(?:em|i)[^>]*>(.*?)<\s*/\s*(?:em|i)\s*>", "*$1*", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"<\s*code[^>]*>(.*?)<\s*/\s*code\s*>", "`$1`", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        normalized = Regex.Replace(normalized, @"<\s*/?\s*(?:p|div|center|section|summary|details|ul|ol|li|hr)[^>]*>", "\n", RegexOptions.IgnoreCase);
        normalized = Regex.Replace(normalized, @"<img[^>]*>", "", RegexOptions.IgnoreCase);
        normalized = Regex.Replace(normalized, @"<[^>]+>", "");
        return normalized;
    }

    private static string[] SplitTableRow(string line) =>
        line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();

    private static TextBlock CreateInlineTextBlock(
        string text,
        double fontSize,
        double lineHeight,
        IBrush foreground,
        FontWeight fontWeight,
        Action<string> onLinkClick)
    {
        var tb = new SelectableTextBlock
        {
            FontSize = fontSize,
            LineHeight = lineHeight,
            Foreground = foreground,
            FontWeight = fontWeight,
            TextWrapping = TextWrapping.Wrap,
        };
        var inlines = tb.Inlines!;
        var last = 0;

        foreach (Match m in InlinePattern.Matches(text))
        {
            if (m.Index > last)
                inlines.Add(new Run(text[last..m.Index]));

            if (m.Groups[1].Success)
            {
                inlines.Add(MakeLinkInline(m.Groups[2].Value, m.Groups[3].Value, fontSize, onLinkClick));
            }
            else if (m.Groups[4].Success)
            {
                inlines.Add(new InlineUIContainer(new Border
                {
                    Background = InlineCodeBg,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 0),
                    Child = new TextBlock
                    {
                        Text = m.Groups[5].Value,
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11, fontSize - 1),
                        Foreground = CodeFg,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                })
                {
                    BaselineAlignment = BaselineAlignment.Center,
                });
            }
            else if (m.Groups[6].Success)
            {
                var val = m.Groups[7].Success ? m.Groups[7].Value : m.Groups[8].Value;
                inlines.Add(new Run(val) { FontWeight = FontWeight.SemiBold });
            }
            else if (m.Groups[9].Success)
            {
                inlines.Add(new Run(m.Groups[10].Value) { TextDecorations = TextDecorations.Strikethrough });
            }
            else if (m.Groups[11].Success)
            {
                inlines.Add(new Run(m.Groups[12].Value) { FontStyle = FontStyle.Italic });
            }
            else if (m.Groups[13].Success)
            {
                var url = m.Groups[13].Value;
                inlines.Add(MakeLinkInline(url, url, fontSize, onLinkClick));
            }

            last = m.Index + m.Length;
        }

        if (last < text.Length)
            inlines.Add(new Run(text[last..]));

        return tb;
    }

    private static InlineUIContainer MakeLinkInline(string label, string url, double fontSize, Action<string> onLinkClick)
    {
        var linkBtn = new Button
        {
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = false,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock
            {
                Text = label,
                FontSize = fontSize,
                Foreground = LinkFg,
                TextDecorations = TextDecorations.Underline,
            },
        };
        ToolTip.SetTip(linkBtn, url);
        linkBtn.Click += (_, _) => onLinkClick(url);
        return new InlineUIContainer(linkBtn) { BaselineAlignment = BaselineAlignment.Center };
    }
}
