using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace AppLock.Services.Vault;

/// <summary>
/// Parses Markdown with Markdig and builds native WinUI controls directly from the AST.
/// Never uses WebView2 or HTML, never executes scripts, never fetches remote images,
/// and only opens http/https links on explicit user click.
/// </summary>
public static class MarkdownService
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoLinks()
        .DisableHtml()
        .Build();

    public static bool IsSafeExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    public static UIElement RenderToElement(string? markdown, Action<int, bool>? onTaskToggled = null)
    {
        var root = new StackPanel { Spacing = 8 };
        if (string.IsNullOrWhiteSpace(markdown))
        {
            root.Children.Add(new TextBlock
            {
                Text = "Nothing to preview yet.",
                FontSize = 13,
                Opacity = 0.6,
                FontStyle = Windows.UI.Text.FontStyle.Italic
            });
            return root;
        }

        try
        {
            int nextTaskIndex = 0;
            var doc = Markdown.Parse(markdown, Pipeline);
            foreach (var block in doc)
            {
                var el = RenderBlock(block, onTaskToggled, ref nextTaskIndex);
                if (el != null) root.Children.Add(el);
            }
        }
        catch
        {
            // Malformed input fallback: render raw text safely rather than crashing or blanking.
            root.Children.Add(new TextBlock
            {
                Text = markdown,
                FontSize = 13.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            });
        }

        return root;
    }

    private static UIElement? RenderBlock(Markdig.Syntax.Block block, Action<int, bool>? onTaskToggled, ref int nextTaskIndex)
    {
        switch (block)
        {
            case HeadingBlock h:
                return RenderHeading(h);

            case ParagraphBlock p:
                return RenderParagraph(p.Inline, 13.5);

            case FencedCodeBlock fcb:
                return RenderCodeBlock(ExtractCodeLines(fcb));

            case CodeBlock cb:
                return RenderCodeBlock(ExtractCodeLines(cb));

            case QuoteBlock qb:
                return RenderQuote(qb, onTaskToggled, ref nextTaskIndex);

            case ListBlock lb:
                return RenderList(lb, onTaskToggled, ref nextTaskIndex);

            case ThematicBreakBlock:
                return new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 6, 0, 6),
                    Background = GetBrush("DividerStrokeColorDefaultBrush")
                };

            case Table table:
                return RenderTable(table, onTaskToggled, ref nextTaskIndex);

            case HtmlBlock hb:
                // Never execute/render HTML; show literal text safely.
                return new TextBlock
                {
                    Text = ExtractCodeLines(hb),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 12,
                    Opacity = 0.7,
                    TextWrapping = TextWrapping.Wrap
                };

            default:
                if (block is LeafBlock leaf && leaf.Inline != null)
                    return RenderParagraph(leaf.Inline, 13.5);
                return null;
        }
    }

    private static UIElement RenderHeading(HeadingBlock h)
    {
        double size = h.Level switch
        {
            1 => 22,
            2 => 19,
            3 => 16.5,
            4 => 15,
            5 => 14,
            _ => 13.5
        };
        var rtb = RenderParagraph(h.Inline, size, isBold: true);
        rtb.Margin = new Thickness(0, h.Level <= 2 ? 6 : 3, 0, 2);
        return rtb;
    }

    private static RichTextBlock RenderParagraph(ContainerInline? container, double fontSize, bool isBold = false)
    {
        var rtb = new RichTextBlock
        {
            FontSize = fontSize,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var para = new Paragraph();
        if (container != null)
        {
            AppendInlines(para.Inlines, container, isBold, isItalic: false, isStrike: false);
        }
        rtb.Blocks.Add(para);
        return rtb;
    }

    private static void AppendInlines(
        InlineCollection target,
        ContainerInline container,
        bool isBold,
        bool isItalic,
        bool isStrike)
    {
        for (var cur = container.FirstChild; cur != null; cur = cur.NextSibling)
        {
            switch (cur)
            {
                case LiteralInline lit:
                    target.Add(MakeRun(lit.Content.ToString(), isBold, isItalic, isStrike));
                    break;

                case LineBreakInline lb:
                    if (lb.IsHard)
                        target.Add(new LineBreak());
                    else
                        target.Add(MakeRun(" ", isBold, isItalic, isStrike));
                    break;

                case CodeInline code:
                    target.Add(new Run
                    {
                        Text = code.Content,
                        FontFamily = new FontFamily("Consolas"),
                        FontWeight = isBold ? FontWeights.Bold : FontWeights.Normal,
                        FontStyle = isItalic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
                        Foreground = GetBrush("AccentTextFillColorPrimaryBrush")
                    });
                    break;

                case EmphasisInline emp:
                {
                    bool nextBold = isBold;
                    bool nextItalic = isItalic;
                    bool nextStrike = isStrike;
                    if (emp.DelimiterChar == '~') nextStrike = true;
                    else if (emp.DelimiterCount >= 2) nextBold = true;
                    else nextItalic = true;
                    AppendInlines(target, emp, nextBold, nextItalic, nextStrike);
                    break;
                }

                case LinkInline link:
                    if (link.IsImage)
                    {
                        // Never fetch remote images automatically.
                        string alt = ExtractInlineText(link);
                        if (string.IsNullOrWhiteSpace(alt)) alt = "image";
                        string url = link.Url ?? string.Empty;
                        string label = url.StartsWith("attachment:", StringComparison.OrdinalIgnoreCase)
                            ? $"[Attachment: {alt}]"
                            : $"[Image blocked: {alt}]";
                        target.Add(new Run
                        {
                            Text = label,
                            FontStyle = Windows.UI.Text.FontStyle.Italic,
                            Foreground = GetBrush("TextFillColorSecondaryBrush")
                        });
                    }
                    else
                    {
                        string? url = link.Url;
                        if (IsSafeExternalUrl(url))
                        {
                            var hl = new Hyperlink();
                            string safeUrl = url!;
                            hl.Click += (_, _) =>
                            {
                                try
                                {
                                    Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
                                }
                                catch { }
                            };
                            AppendInlines(hl.Inlines, link, isBold, isItalic, isStrike);
                            target.Add(hl);
                        }
                        else
                        {
                            // Unsafe scheme (e.g. javascript:) — render as plain inert text.
                            AppendInlines(target, link, isBold, isItalic, isStrike);
                        }
                    }
                    break;

                case AutolinkInline auto:
                    if (IsSafeExternalUrl(auto.Url))
                    {
                        var hl = new Hyperlink();
                        string safeUrl = auto.Url;
                        hl.Click += (_, _) =>
                        {
                            try
                            {
                                Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
                            }
                            catch { }
                        };
                        hl.Inlines.Add(MakeRun(auto.Url, isBold, isItalic, isStrike));
                        target.Add(hl);
                    }
                    else
                    {
                        target.Add(MakeRun(auto.Url, isBold, isItalic, isStrike));
                    }
                    break;

                case HtmlInline html:
                    target.Add(MakeRun(html.Tag, isBold, isItalic, isStrike));
                    break;

                case ContainerInline nested:
                    AppendInlines(target, nested, isBold, isItalic, isStrike);
                    break;
            }
        }
    }

    private static readonly System.Reflection.PropertyInfo? RunTextDecorationsProp =
        typeof(Run).GetProperty("TextDecorations");

    private static Run MakeRun(string text, bool isBold, bool isItalic, bool isStrike)
    {
        var run = new Run
        {
            Text = text,
            FontWeight = isBold ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = isItalic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal
        };
        if (isStrike && RunTextDecorationsProp != null)
        {
            RunTextDecorationsProp.SetValue(run, Enum.ToObject(RunTextDecorationsProp.PropertyType, 2)); // Strikethrough
        }
        return run;
    }

    private static UIElement RenderCodeBlock(string code)
    {
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = GetBrush("SubtleFillColorSecondaryBrush"),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Child = new TextBlock
            {
                Text = code,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            }
        };
    }

    private static UIElement RenderQuote(QuoteBlock qb, Action<int, bool>? onTaskToggled, ref int nextTaskIndex)
    {
        var inner = new StackPanel { Spacing = 4 };
        foreach (var child in qb)
        {
            var el = RenderBlock(child, onTaskToggled, ref nextTaskIndex);
            if (el != null) inner.Children.Add(el);
        }

        return new Border
        {
            BorderBrush = GetBrush("AccentFillColorDefaultBrush"),
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(12, 4, 8, 4),
            Background = GetBrush("SubtleFillColorTertiaryBrush"),
            CornerRadius = new CornerRadius(0, 4, 4, 0),
            Child = inner
        };
    }

    private static UIElement RenderList(ListBlock lb, Action<int, bool>? onTaskToggled, ref int nextTaskIndex)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(8, 0, 0, 0) };
        int index = 1;
        if (lb.IsOrdered && int.TryParse(lb.OrderedStart, out int startNum))
            index = startNum;

        foreach (var itemObj in lb)
        {
            if (itemObj is not ListItemBlock item) continue;

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var task = FindTaskList(item);
            if (task != null)
            {
                int capturedTaskIdx = nextTaskIndex++;
                var cb = new CheckBox
                {
                    IsChecked = task.Checked,
                    IsEnabled = onTaskToggled != null,
                    MinWidth = 0,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, -2, 0, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                if (onTaskToggled != null)
                {
                    cb.Checked += (_, _) => onTaskToggled(capturedTaskIdx, true);
                    cb.Unchecked += (_, _) => onTaskToggled(capturedTaskIdx, false);
                }
                Grid.SetColumn(cb, 0);
                row.Children.Add(cb);
            }
            else
            {
                var marker = new TextBlock
                {
                    Text = lb.IsOrdered ? $"{index}." : "•",
                    FontSize = 13.5,
                    MinWidth = 16,
                    TextAlignment = TextAlignment.Right,
                    Foreground = GetBrush("TextFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetColumn(marker, 0);
                row.Children.Add(marker);
            }

            var content = new StackPanel { Spacing = 4 };
            foreach (var sub in item)
            {
                var el = RenderBlock(sub, onTaskToggled, ref nextTaskIndex);
                if (el != null) content.Children.Add(el);
            }
            Grid.SetColumn(content, 1);
            row.Children.Add(content);

            panel.Children.Add(row);
            index++;
        }

        return panel;
    }

    private static TaskList? FindTaskList(ListItemBlock item)
    {
        foreach (var sub in item)
        {
            if (sub is ParagraphBlock p && p.Inline != null)
            {
                foreach (var inl in p.Inline)
                {
                    if (inl is TaskList tl) return tl;
                }
            }
        }
        return null;
    }

    private static UIElement RenderTable(Table table, Action<int, bool>? onTaskToggled, ref int nextTaskIndex)
    {
        var grid = new Grid();
        int colCount = table.ColumnDefinitions.Count;
        if (colCount <= 0) colCount = 1;
        for (int c = 0; c < colCount; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int rIdx = 0;
        foreach (var rowObj in table)
        {
            if (rowObj is not TableRow row) continue;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            int cIdx = 0;
            foreach (var cellObj in row)
            {
                if (cellObj is not TableCell cell || cIdx >= colCount) continue;
                var cellStack = new StackPanel();
                foreach (var b in cell)
                {
                    if (b is ParagraphBlock p)
                        cellStack.Children.Add(RenderParagraph(p.Inline, 12.5, isBold: row.IsHeader));
                    else if (RenderBlock(b, onTaskToggled, ref nextTaskIndex) is UIElement el)
                        cellStack.Children.Add(el);
                }

                var border = new Border
                {
                    BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(0, 0, cIdx < colCount - 1 ? 1 : 0, 1),
                    Background = row.IsHeader ? GetBrush("SubtleFillColorSecondaryBrush") : null,
                    Padding = new Thickness(8, 5, 8, 5),
                    Child = cellStack
                };
                Grid.SetRow(border, rIdx);
                Grid.SetColumn(border, cIdx);
                grid.Children.Add(border);
                cIdx++;
            }
            rIdx++;
        }

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = grid
        };
    }

    private static string ExtractCodeLines(LeafBlock block)
    {
        var lines = block.Lines;
        if (lines.Lines == null) return string.Empty;
        var list = new List<string>(lines.Count);
        for (int i = 0; i < lines.Count; i++)
            list.Add(lines.Lines[i].Slice.ToString());
        return string.Join("\n", list);
    }

    private static string ExtractInlineText(ContainerInline container)
    {
        var parts = new List<string>();
        foreach (var inl in container)
        {
            if (inl is LiteralInline lit) parts.Add(lit.Content.ToString());
            else if (inl is ContainerInline nested) parts.Add(ExtractInlineText(nested));
        }
        return string.Concat(parts);
    }

    private static Brush? GetBrush(string key)
    {
        if (Application.Current?.Resources?.TryGetValue(key, out var val) == true && val is Brush b)
            return b;
        return null;
    }
}
