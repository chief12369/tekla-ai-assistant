using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace TeklaAI.UI
{
    /// <summary>轻量 Markdown → WPF 元素（段落 / 标题 / 列表 / 引用 / 表格 / 代码块 / 分隔线）。</summary>
    public static class MarkdownBuilder
    {
        private static readonly Color CText = Color.FromRgb(0x1B, 0x22, 0x33);
        private static readonly Color CText2 = Color.FromRgb(0x5B, 0x64, 0x78);
        private static readonly Color CAccent = Color.FromRgb(0x4F, 0x46, 0xE5);
        private static readonly Color CBorder = Color.FromRgb(0xE6, 0xE8, 0xF0);
        private static readonly Color CCodeBg = Color.FromRgb(0xF6, 0xF7, 0xFB);
        private static readonly Color CInlineCodeBg = Color.FromRgb(0xEC, 0xEE, 0xF6);
        private static readonly Color CInlineCodeFg = Color.FromRgb(0x3B, 0x3F, 0xA8);
        private static readonly Color CQuoteBar = Color.FromRgb(0xC5, 0xC8, 0xF2);
        private static readonly Color CHeaderBg = Color.FromRgb(0xF3, 0xF5, 0xFA);

        private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Segoe UI, Arial");
        private static readonly FontFamily MonoFont = new FontFamily("Consolas, Cascadia Mono, Microsoft YaHei UI");

        private static readonly Regex InlineRx = new Regex(
            @"`([^`]+)`|\*\*([^*]+)\*\*|__([^_]+)__|\*([^*\s][^*]*?)\*|\[([^\]]+)\]\(([^)]+)\)",
            RegexOptions.Compiled);

        private static readonly Regex ListRx = new Regex(@"^(\s*)([-*+]|\d+[.)])\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex HeadingRx = new Regex(@"^(#{1,4})\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex HrRx = new Regex(@"^(\-{3,}|\*{3,}|_{3,})$", RegexOptions.Compiled);
        private static readonly Regex TableSepRx = new Regex(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)+\|?\s*$", RegexOptions.Compiled);

        public static List<UIElement> Build(string md, double baseFontSize = 13.5)
        {
            var blocks = new List<UIElement>();
            if (string.IsNullOrEmpty(md)) return blocks;
            var lines = md.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            int i = 0;
            while (i < lines.Length)
            {
                string line = lines[i];
                string trimmed = line.Trim();
                if (trimmed.Length == 0) { i++; continue; }

                // ---- code fence ----
                if (trimmed.StartsWith("```"))
                {
                    string lang = trimmed.Substring(3).Trim();
                    i++;
                    var sb = new StringBuilder();
                    while (i < lines.Length && !lines[i].Trim().StartsWith("```"))
                    {
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append(lines[i]);
                        i++;
                    }
                    if (i < lines.Length) i++; // skip closing fence
                    blocks.Add(BuildCodeBlock(sb.ToString(), lang));
                    continue;
                }

                // ---- horizontal rule ----
                if (HrRx.IsMatch(trimmed))
                {
                    blocks.Add(new Border { Height = 1, Background = new SolidColorBrush(CBorder), Margin = new Thickness(0, 4, 0, 10) });
                    i++;
                    continue;
                }

                // ---- heading ----
                var hm = HeadingRx.Match(trimmed);
                if (hm.Success)
                {
                    int level = hm.Groups[1].Value.Length;
                    double size = level == 1 ? baseFontSize + 4 : level == 2 ? baseFontSize + 2.5 : baseFontSize + 1.2;
                    var tb = new TextBlock
                    {
                        FontFamily = UiFont,
                        FontSize = size,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(CText),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, level <= 2 ? 6 : 4, 0, 6),
                    };
                    AddInlines(tb, hm.Groups[2].Value.Trim(), size, CText);
                    blocks.Add(tb);
                    i++;
                    continue;
                }

                // ---- table ----
                if (trimmed.StartsWith("|") && i + 1 < lines.Length && TableSepRx.IsMatch(lines[i + 1]))
                {
                    var rows = new List<string[]>();
                    var header = SplitRow(lines[i]);
                    rows.Add(header);
                    i += 2;
                    while (i < lines.Length && lines[i].Trim().StartsWith("|")) { rows.Add(SplitRow(lines[i])); i++; }
                    blocks.Add(BuildTable(rows, baseFontSize));
                    continue;
                }

                // ---- blockquote ----
                if (trimmed.StartsWith(">"))
                {
                    var qlines = new List<string>();
                    while (i < lines.Length && lines[i].Trim().StartsWith(">"))
                    {
                        qlines.Add(lines[i].Trim().TrimStart('>').Trim());
                        i++;
                    }
                    var tb = new TextBlock
                    {
                        FontFamily = UiFont, FontSize = baseFontSize - 0.5, Foreground = new SolidColorBrush(CText2),
                        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
                    };
                    for (int k = 0; k < qlines.Count; k++)
                    {
                        if (k > 0) tb.Inlines.Add(new LineBreak());
                        AddInlines(tb, qlines[k], baseFontSize - 0.5, CText2);
                    }
                    blocks.Add(new Border
                    {
                        BorderBrush = new SolidColorBrush(CQuoteBar), BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(10, 2, 0, 2), Margin = new Thickness(0, 0, 0, 6), Child = tb
                    });
                    continue;
                }

                // ---- list item ----
                var lm = ListRx.Match(line);
                if (lm.Success)
                {
                    int indent = lm.Groups[1].Value.Replace("\t", "  ").Length;
                    string marker = lm.Groups[2].Value;
                    bool ordered = marker.Length > 1 || char.IsDigit(marker[0]);
                    string bullet = ordered ? marker : "•";
                    var content = lm.Groups[3].Value;
                    // 合并紧随其后的缩进续行
                    var extra = new List<string>();
                    int j = i + 1;
                    while (j < lines.Length && lines[j].Trim().Length > 0 && !IsBlockStart(lines, j) && !ListRx.IsMatch(lines[j]) && (lines[j].StartsWith("  ") || lines[j].StartsWith("\t")))
                    {
                        extra.Add(lines[j].Trim());
                        j++;
                    }
                    var text = extra.Count > 0 ? content + "\n" + string.Join("\n", extra) : content;
                    blocks.Add(BuildListItem(bullet, text, indent >= 2 ? 18 : 2, baseFontSize));
                    i = j;
                    continue;
                }

                // ---- paragraph ----
                var para = new List<string>();
                while (i < lines.Length && lines[i].Trim().Length > 0 && !IsBlockStart(lines, i))
                {
                    para.Add(lines[i].Trim());
                    i++;
                }
                if (para.Count == 0) { i++; continue; }
                var ptb = new TextBlock
                {
                    FontFamily = UiFont, FontSize = baseFontSize, Foreground = new SolidColorBrush(CText),
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
                };
                for (int k = 0; k < para.Count; k++)
                {
                    if (k > 0) ptb.Inlines.Add(new LineBreak());
                    AddInlines(ptb, para[k], baseFontSize, CText);
                }
                blocks.Add(ptb);
            }
            // 去掉最后一个元素多余的底边距
            if (blocks.Count > 0)
            {
                var last = blocks[blocks.Count - 1];
                if (last is TextBlock ltb) ltb.Margin = new Thickness(ltb.Margin.Left, ltb.Margin.Top, ltb.Margin.Right, 0);
                else if (last is FrameworkElement fe && last is Border) fe.Margin = new Thickness(fe.Margin.Left, 0, fe.Margin.Right, 0);
            }
            return blocks;
        }

        private static bool IsBlockStart(string[] lines, int i)
        {
            var t = lines[i].Trim();
            if (t.Length == 0) return true;
            if (t.StartsWith("```")) return true;
            if (t.StartsWith(">")) return true;
            if (HeadingRx.IsMatch(t)) return true;
            if (HrRx.IsMatch(t)) return true;
            if (ListRx.IsMatch(lines[i])) return true;
            if (t.StartsWith("|") && i + 1 < lines.Length && TableSepRx.IsMatch(lines[i + 1])) return true;
            return false;
        }

        private static string[] SplitRow(string line)
        {
            var t = line.Trim();
            if (t.StartsWith("|")) t = t.Substring(1);
            if (t.EndsWith("|")) t = t.Substring(0, t.Length - 1);
            return t.Split('|').Select(s => s.Trim()).ToArray();
        }

        private static UIElement BuildListItem(string bullet, string text, double leftMargin, double baseFontSize)
        {
            var grid = new Grid { Margin = new Thickness(leftMargin, 0, 0, 5) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var b = new TextBlock
            {
                Text = bullet, FontFamily = UiFont, FontSize = baseFontSize, Foreground = new SolidColorBrush(CAccent),
                FontWeight = FontWeights.SemiBold, MinWidth = bullet == "•" ? 14 : 20, Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(b, 0);
            grid.Children.Add(b);

            var tb = new TextBlock
            {
                FontFamily = UiFont, FontSize = baseFontSize, Foreground = new SolidColorBrush(CText),
                TextWrapping = TextWrapping.Wrap,
            };
            var parts = text.Split('\n');
            for (int k = 0; k < parts.Length; k++)
            {
                if (k > 0) tb.Inlines.Add(new LineBreak());
                AddInlines(tb, parts[k], baseFontSize, CText);
            }
            Grid.SetColumn(tb, 1);
            grid.Children.Add(tb);
            return grid;
        }

        public static UIElement BuildCodeBlock(string code, string lang)
        {
            var outer = new Border
            {
                Background = new SolidColorBrush(CCodeBg),
                BorderBrush = new SolidColorBrush(CBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 0, 0, 8),
            };
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // header row
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var langLabel = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(lang) ? "代码" : lang,
                FontFamily = UiFont, FontSize = 10.5, Foreground = new SolidColorBrush(CText2),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 5, 0, 3),
            };
            Grid.SetColumn(langLabel, 0);
            header.Children.Add(langLabel);

            var copyBtn = new Button { Content = "复制", Style = SafeStyle("LinkBtn"), Margin = new Thickness(0, 3, 6, 2) };
            copyBtn.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(code ?? "");
                    copyBtn.Content = "已复制 ✓";
                    var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
                    t.Tick += (s2, e2) => { t.Stop(); copyBtn.Content = "复制"; };
                    t.Start();
                }
                catch { }
            };
            Grid.SetColumn(copyBtn, 1);
            header.Children.Add(copyBtn);
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            var tb = new TextBox
            {
                Text = code ?? "",
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                FontFamily = MonoFont,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x25, 0x2A, 0x3A)),
                TextWrapping = TextWrapping.NoWrap,
                AcceptsReturn = true,
                Padding = new Thickness(10, 4, 10, 10),
                MaxHeight = 340,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                SelectionBrush = new SolidColorBrush(CAccent),
            };
            Grid.SetRow(tb, 1);
            grid.Children.Add(tb);

            outer.Child = grid;
            return outer;
        }

        private static UIElement BuildTable(List<string[]> rows, double baseFontSize)
        {
            int cols = rows.Max(r => r.Length);
            var grid = new Grid();
            for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int r = 0; r < rows.Count; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            for (int r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                for (int c = 0; c < cols; c++)
                {
                    string cell = c < row.Length ? row[c] : "";
                    var tb = new TextBlock
                    {
                        FontFamily = UiFont, FontSize = baseFontSize - 1.5,
                        FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = new SolidColorBrush(CText), TextWrapping = TextWrapping.Wrap, MaxWidth = 260,
                    };
                    AddInlines(tb, cell, baseFontSize - 1.5, CText);
                    var cellBorder = new Border
                    {
                        Child = tb,
                        Padding = new Thickness(8, 5, 8, 5),
                        BorderBrush = new SolidColorBrush(CBorder),
                        BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0),
                        Background = r == 0 ? new SolidColorBrush(CHeaderBg) : System.Windows.Media.Brushes.Transparent,
                    };
                    Grid.SetRow(cellBorder, r);
                    Grid.SetColumn(cellBorder, c);
                    grid.Children.Add(cellBorder);
                }
            }
            var outer = new Border
            {
                BorderBrush = new SolidColorBrush(CBorder), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Child = grid, Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Left,
            };
            var sv = new ScrollViewer
            {
                Content = outer, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Margin = new Thickness(0, 0, 0, 8),
            };
            outer.Margin = new Thickness(0);
            return sv;
        }

        public static void AddInlines(TextBlock tb, string text, double fontSize, Color fg)
        {
            if (string.IsNullOrEmpty(text)) return;
            int pos = 0;
            foreach (Match m in InlineRx.Matches(text))
            {
                if (m.Index > pos)
                {
                    tb.Inlines.Add(new Run(text.Substring(pos, m.Index - pos)) { Foreground = new SolidColorBrush(fg) });
                }
                if (m.Groups[1].Success) // `code`
                {
                    tb.Inlines.Add(new Run(m.Groups[1].Value)
                    {
                        FontFamily = MonoFont, FontSize = fontSize - 0.5, Background = new SolidColorBrush(CInlineCodeBg),
                        Foreground = new SolidColorBrush(CInlineCodeFg),
                    });
                }
                else if (m.Groups[2].Success || m.Groups[3].Success)
                {
                    var inner = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                    tb.Inlines.Add(new Run(inner) { FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(fg) });
                }
                else if (m.Groups[4].Success)
                {
                    tb.Inlines.Add(new Run(m.Groups[4].Value) { FontStyle = FontStyles.Italic, Foreground = new SolidColorBrush(fg) });
                }
                else if (m.Groups[5].Success)
                {
                    var link = new Run(m.Groups[5].Value)
                    {
                        Foreground = new SolidColorBrush(CAccent), TextDecorations = TextDecorations.Underline,
                    };
                    tb.Inlines.Add(link);
                }
                pos = m.Index + m.Length;
            }
            if (pos < text.Length)
            {
                tb.Inlines.Add(new Run(text.Substring(pos)) { Foreground = new SolidColorBrush(fg) });
            }
        }

        private static Style SafeStyle(string key)
        {
            try { return Application.Current.TryFindResource(key) as Style; } catch { return null; }
        }
    }
}
