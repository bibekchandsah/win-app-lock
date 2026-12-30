using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Markdig;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace AppLock.Services.Vault;

/// <summary>
/// Parses Markdown with Markdig and builds native WinUI controls directly from the AST.
/// Never uses WebView2 and never executes scripts. Supports safe presentational HTML,
/// HTML entities, Math/LaTeX, Mermaid diagrams, and vault/local/base64/click-to-load images.
/// </summary>
public static class MarkdownService
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseMathematics()
        .Build();

    private static readonly HttpClient ImageHttpClient = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static bool IsSafeExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    public static UIElement RenderToElement(
        string? markdown,
        Action<int, bool>? onTaskToggled = null,
        Func<string, byte[]?>? attachmentLoader = null)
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
            string normalized = NormalizeEmphasisWhitespace(markdown);
            var doc = Markdown.Parse(normalized, Pipeline);
            foreach (var block in doc)
            {
                var el = RenderBlock(block, onTaskToggled, attachmentLoader, ref nextTaskIndex);
                if (el != null) root.Children.Add(el);
            }
        }
        catch
        {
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

    private static UIElement? RenderBlock(
        Markdig.Syntax.Block block,
        Action<int, bool>? onTaskToggled,
        Func<string, byte[]?>? attachmentLoader,
        ref int nextTaskIndex)
    {
        switch (block)
        {
            case HeadingBlock h:
                return RenderHeading(h, attachmentLoader);

            case MathBlock mb:
                return RenderMathBlock(ExtractCodeLines(mb));

            case ParagraphBlock p:
                return RenderParagraphBlock(p.Inline, 13.5, isBold: false, attachmentLoader);

            case FencedCodeBlock fcb:
            {
                string info = fcb.Info?.Trim() ?? string.Empty;
                string code = ExtractCodeLines(fcb);
                if (string.Equals(info, "mermaid", StringComparison.OrdinalIgnoreCase))
                    return RenderMermaidBlock(code);
                if (string.Equals(info, "math", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(info, "latex", StringComparison.OrdinalIgnoreCase))
                    return RenderMathBlock(code);
                return RenderCodeBlock(code, info);
            }

            case CodeBlock cb:
                return RenderCodeBlock(ExtractCodeLines(cb), null);

            case QuoteBlock qb:
                return RenderQuote(qb, onTaskToggled, attachmentLoader, ref nextTaskIndex);

            case ListBlock lb:
                return RenderList(lb, onTaskToggled, attachmentLoader, ref nextTaskIndex);

            case ThematicBreakBlock:
                return new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 6, 0, 6),
                    Background = GetBrush("DividerStrokeColorDefaultBrush")
                };

            case Table table:
                return RenderTable(table, onTaskToggled, attachmentLoader, ref nextTaskIndex);

            case HtmlBlock hb:
                return RenderSafeHtmlBlock(ExtractCodeLines(hb), attachmentLoader);

            default:
                if (block is LeafBlock leaf && leaf.Inline != null)
                    return RenderParagraphBlock(leaf.Inline, 13.5, isBold: false, attachmentLoader);
                return null;
        }
    }

    private static UIElement RenderHeading(HeadingBlock h, Func<string, byte[]?>? attachmentLoader)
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
        var el = RenderParagraphBlock(h.Inline, size, isBold: true, attachmentLoader);
        if (el is FrameworkElement fe)
            fe.Margin = new Thickness(0, h.Level <= 2 ? 6 : 3, 0, 2);
        return el;
    }

    private static UIElement RenderParagraphBlock(
        ContainerInline? container,
        double fontSize,
        bool isBold,
        Func<string, byte[]?>? attachmentLoader)
    {
        if (container != null)
        {
            bool hasStandaloneImage = false;
            for (var c = container.FirstChild; c != null; c = c.NextSibling)
            {
                if (c is LinkInline li && li.IsImage) { hasStandaloneImage = true; break; }
            }

            if (hasStandaloneImage)
            {
                var stack = new StackPanel { Spacing = 6 };
                var buffer = new List<Markdig.Syntax.Inlines.Inline>();

                void FlushTextBuffer()
                {
                    if (buffer.Count == 0) return;
                    bool anyVisible = buffer.Any(b => b is not LiteralInline lit || !string.IsNullOrWhiteSpace(lit.Content.ToString()));
                    if (anyVisible)
                    {
                        var rtb = CreateRichTextBlock(fontSize);
                        var para = new Paragraph();
                        var state = new InlineFormatState { Bold = isBold };
                        foreach (var item in buffer)
                            AppendSingleInline(para.Inlines, item, state, attachmentLoader);
                        rtb.Blocks.Add(para);
                        stack.Children.Add(rtb);
                    }
                    buffer.Clear();
                }

                for (var cur = container.FirstChild; cur != null; cur = cur.NextSibling)
                {
                    if (cur is LinkInline img && img.IsImage)
                    {
                        FlushTextBuffer();
                        string alt = ExtractInlineText(img);
                        stack.Children.Add(RenderImageCard(alt, img.Url ?? string.Empty, attachmentLoader));
                    }
                    else
                    {
                        buffer.Add(cur);
                    }
                }
                FlushTextBuffer();
                return stack;
            }
        }

        return RenderParagraph(container, fontSize, isBold, attachmentLoader);
    }

    private static RichTextBlock CreateRichTextBlock(double fontSize) => new()
    {
        FontSize = fontSize,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true
    };

    private static RichTextBlock RenderParagraph(
        ContainerInline? container,
        double fontSize,
        bool isBold = false,
        Func<string, byte[]?>? attachmentLoader = null)
    {
        var rtb = CreateRichTextBlock(fontSize);
        var para = new Paragraph();
        if (container != null)
        {
            var state = new InlineFormatState { Bold = isBold };
            AppendInlines(para.Inlines, container, state, attachmentLoader);
        }
        rtb.Blocks.Add(para);
        return rtb;
    }

    private struct InlineFormatState
    {
        public bool Bold;
        public bool Italic;
        public bool Strike;
        public bool Underline;
        public Color? HighlightBg;
    }

    private static void AppendInlines(
        InlineCollection target,
        ContainerInline container,
        InlineFormatState state,
        Func<string, byte[]?>? attachmentLoader)
    {
        for (var cur = container.FirstChild; cur != null; cur = cur.NextSibling)
        {
            AppendSingleInline(target, cur, ref state, attachmentLoader);
        }
    }

    private static void AppendSingleInline(
        InlineCollection target,
        Markdig.Syntax.Inlines.Inline cur,
        InlineFormatState state,
        Func<string, byte[]?>? attachmentLoader)
    {
        AppendSingleInline(target, cur, ref state, attachmentLoader);
    }

    private static void AppendSingleInline(
        InlineCollection target,
        Markdig.Syntax.Inlines.Inline cur,
        ref InlineFormatState state,
        Func<string, byte[]?>? attachmentLoader)
    {
        switch (cur)
        {
            case LiteralInline lit:
            {
                string decoded = WebUtility.HtmlDecode(lit.Content.ToString());
                target.Add(MakeStyledInline(decoded, state));
                break;
            }

            case LineBreakInline:
                target.Add(new LineBreak());
                break;

            case MathInline math:
            {
                string pretty = FormatLatexToReadable(math.Content.ToString());
                var span = new InlineUIContainer
                {
                    Child = new Border
                    {
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(4, 0, 4, 1),
                        Background = GetBrush("SubtleFillColorSecondaryBrush"),
                        Child = new TextBlock
                        {
                            Text = pretty,
                            FontFamily = new FontFamily("Cambria Math, Consolas"),
                            FontStyle = Windows.UI.Text.FontStyle.Italic,
                            FontSize = 13.5,
                            Foreground = GetBrush("AccentTextFillColorPrimaryBrush")
                        }
                    }
                };
                target.Add(span);
                break;
            }

            case CodeInline code:
                target.Add(new Run
                {
                    Text = code.Content,
                    FontFamily = new FontFamily("Consolas"),
                    FontWeight = state.Bold ? FontWeights.Bold : FontWeights.Normal,
                    FontStyle = state.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
                    Foreground = GetBrush("AccentTextFillColorPrimaryBrush")
                });
                break;

            case EmphasisInline emp:
            {
                var next = state;
                if (emp.DelimiterChar == '~') next.Strike = true;
                else if (emp.DelimiterCount >= 2) next.Bold = true;
                else next.Italic = true;
                AppendInlines(target, emp, next, attachmentLoader);
                break;
            }

            case LinkInline link:
                if (link.IsImage)
                {
                    string alt = ExtractInlineText(link);
                    target.Add(new InlineUIContainer
                    {
                        Child = RenderImageCard(alt, link.Url ?? string.Empty, attachmentLoader)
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
                            try { Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true }); } catch { }
                        };
                        AppendInlines(hl.Inlines, link, state, attachmentLoader);
                        target.Add(hl);
                    }
                    else
                    {
                        AppendInlines(target, link, state, attachmentLoader);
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
                        try { Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true }); } catch { }
                    };
                    hl.Inlines.Add(MakeStyledInline(auto.Url, state));
                    target.Add(hl);
                }
                else
                {
                    target.Add(MakeStyledInline(auto.Url, state));
                }
                break;

            case HtmlEntityInline ent:
                target.Add(MakeStyledInline(ent.Transcoded.ToString(), state));
                break;

            case HtmlInline html:
                ApplyInlineHtmlTag(html.Tag, target, ref state);
                break;

            case ContainerInline nested:
                AppendInlines(target, nested, state, attachmentLoader);
                break;
        }
    }

    private static void ApplyInlineHtmlTag(string rawTag, InlineCollection target, ref InlineFormatState state)
    {
        if (string.IsNullOrWhiteSpace(rawTag)) return;
        string t = rawTag.Trim();

        if (Regex.IsMatch(t, @"^<br\s*/?>$", RegexOptions.IgnoreCase))
        {
            target.Add(new LineBreak());
            return;
        }
        if (Regex.IsMatch(t, @"^<u>$", RegexOptions.IgnoreCase)) { state.Underline = true; return; }
        if (Regex.IsMatch(t, @"^</u>$", RegexOptions.IgnoreCase)) { state.Underline = false; return; }
        if (Regex.IsMatch(t, @"^<(b|strong)>$", RegexOptions.IgnoreCase)) { state.Bold = true; return; }
        if (Regex.IsMatch(t, @"^</(b|strong)>$", RegexOptions.IgnoreCase)) { state.Bold = false; return; }
        if (Regex.IsMatch(t, @"^<(i|em)>$", RegexOptions.IgnoreCase)) { state.Italic = true; return; }
        if (Regex.IsMatch(t, @"^</(i|em)>$", RegexOptions.IgnoreCase)) { state.Italic = false; return; }
        if (Regex.IsMatch(t, @"^<(s|del|strike)>$", RegexOptions.IgnoreCase)) { state.Strike = true; return; }
        if (Regex.IsMatch(t, @"^</(s|del|strike)>$", RegexOptions.IgnoreCase)) { state.Strike = false; return; }

        var markOpen = Regex.Match(t, @"^<mark(?:\s+bg=[""'](#[0-9a-fA-F]{6})[""'])?[^>]*>$", RegexOptions.IgnoreCase);
        if (markOpen.Success)
        {
            string hex = markOpen.Groups[1].Success ? markOpen.Groups[1].Value : "#FFE600";
            state.HighlightBg = ParseHexColor(hex);
            return;
        }
        if (Regex.IsMatch(t, @"^</mark>$", RegexOptions.IgnoreCase))
        {
            state.HighlightBg = null;
            return;
        }

        // Ignore closing/opening span/sub/sup/font/p safely; show script/iframe tags as inert text.
        if (Regex.IsMatch(t, @"^</?(span|sub|sup|small|big|font|p|div)[^>]*>$", RegexOptions.IgnoreCase))
            return;

        target.Add(MakeStyledInline(t, state));
    }

    private static readonly System.Reflection.PropertyInfo? RunTextDecorationsProp =
        typeof(Run).GetProperty("TextDecorations");

    private static Microsoft.UI.Xaml.Documents.Inline MakeStyledInline(string text, InlineFormatState state)
    {
        if (state.HighlightBg.HasValue)
        {
            Color bg = state.HighlightBg.Value;
            // Choose dark or light foreground based on luminance for readability
            double lum = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
            Color fg = lum > 0.55 ? Colors.Black : Colors.White;

            var tb = new TextBlock
            {
                Text = text,
                FontWeight = state.Bold ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = state.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
                Foreground = new SolidColorBrush(fg),
                TextWrapping = TextWrapping.Wrap
            };
            return new InlineUIContainer
            {
                Child = new Border
                {
                    Background = new SolidColorBrush(bg),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(3, 0, 3, 0),
                    Child = tb
                }
            };
        }

        var run = new Run
        {
            Text = text,
            FontWeight = state.Bold ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = state.Italic ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal
        };

        // TextDecorations flags: Underline = 1, Strikethrough = 2
        int dec = (state.Underline ? 1 : 0) | (state.Strike ? 2 : 0);
        if (dec != 0 && RunTextDecorationsProp != null)
        {
            RunTextDecorationsProp.SetValue(run, Enum.ToObject(RunTextDecorationsProp.PropertyType, dec));
        }
        return run;
    }

    private static UIElement RenderImageCard(string alt, string url, Func<string, byte[]?>? attachmentLoader)
    {
        string displayAlt = string.IsNullOrWhiteSpace(alt) ? "Image" : alt;
        string trimmedUrl = url.Trim();

        // 1. Vault attachment image (attachment:<guid or name>)
        if (trimmedUrl.StartsWith("attachment:", StringComparison.OrdinalIgnoreCase) && attachmentLoader != null)
        {
            string key = trimmedUrl.Substring("attachment:".Length).Trim();
            try
            {
                var bytes = attachmentLoader(key);
                if (bytes != null && bytes.Length > 0)
                    return BuildImageContainer(displayAlt, bytes);
            }
            catch { }
        }

        // 2. Inline data URI base64 image
        if (trimmedUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            int comma = trimmedUrl.IndexOf(',');
            if (comma > 0)
            {
                try
                {
                    var bytes = Convert.FromBase64String(trimmedUrl[(comma + 1)..]);
                    return BuildImageContainer(displayAlt, bytes);
                }
                catch { }
            }
        }

        // 3. Local file path or file:// URI
        string? localPath = null;
        if (trimmedUrl.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var fileUri))
        {
            localPath = fileUri.LocalPath;
        }
        else if (Path.IsPathRooted(trimmedUrl))
        {
            localPath = trimmedUrl;
        }

        if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
        {
            try
            {
                var bytes = File.ReadAllBytes(localPath);
                return BuildImageContainer(displayAlt, bytes);
            }
            catch { }
        }

        // 4. Remote HTTP/HTTPS image — privacy-safe click-to-load card
        if (IsSafeExternalUrl(trimmedUrl))
        {
            var host = new StackPanel { Spacing = 6 };
            var infoRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            infoRow.Children.Add(new FontIcon { Glyph = "\uEB9F", FontSize = 16, Foreground = GetBrush("TextFillColorSecondaryBrush") });
            infoRow.Children.Add(new TextBlock
            {
                Text = displayAlt,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            var loadBtn = new Button
            {
                Content = "Load image",
                FontSize = 11.5,
                Padding = new Thickness(10, 3, 10, 3),
                CornerRadius = new CornerRadius(5)
            };
            infoRow.Children.Add(loadBtn);
            host.Children.Add(infoRow);
            host.Children.Add(new TextBlock
            {
                Text = trimmedUrl,
                FontSize = 10.5,
                Opacity = 0.6,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var card = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Background = GetBrush("SubtleFillColorSecondaryBrush"),
                Padding = new Thickness(10, 8, 10, 8),
                Child = host
            };

            loadBtn.Click += async (_, _) =>
            {
                loadBtn.IsEnabled = false;
                loadBtn.Content = "Loading…";
                try
                {
                    var bytes = await ImageHttpClient.GetByteArrayAsync(trimmedUrl);
                    var bmp = await LoadBitmapFromBytesAsync(bytes);
                    var img = new Image { Source = bmp, MaxHeight = 420, Stretch = Stretch.Uniform };
                    var inner = new StackPanel { Spacing = 4 };
                    inner.Children.Add(img);
                    if (!string.IsNullOrWhiteSpace(alt))
                        inner.Children.Add(new TextBlock { Text = alt, FontSize = 11, Opacity = 0.7 });
                    card.Child = inner;
                }
                catch
                {
                    loadBtn.Content = "Retry";
                    loadBtn.IsEnabled = true;
                }
            };

            return card;
        }

        // Fallback placeholder
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Background = GetBrush("SubtleFillColorSecondaryBrush"),
            Padding = new Thickness(10, 6, 10, 6),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uEB9F", FontSize = 14, Opacity = 0.7 },
                    new TextBlock { Text = $"{displayAlt} (image unavailable)", FontSize = 12, Opacity = 0.75 }
                }
            }
        };
    }

    private static UIElement BuildImageContainer(string alt, byte[] bytes)
    {
        var bmp = new BitmapImage();
        using (var ms = new MemoryStream(bytes))
        {
            bmp.SetSource(ms.AsRandomAccessStream());
        }
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(new Image
        {
            Source = bmp,
            MaxHeight = 420,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left
        });
        if (!string.IsNullOrWhiteSpace(alt) && alt != "Image")
            panel.Children.Add(new TextBlock { Text = alt, FontSize = 11, Opacity = 0.65 });
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6),
            Child = panel
        };
    }

    private static async Task<BitmapImage> LoadBitmapFromBytesAsync(byte[] bytes)
    {
        var bmp = new BitmapImage();
        using var ras = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
        }
        ras.Seek(0);
        await bmp.SetSourceAsync(ras);
        return bmp;
    }

    private static UIElement RenderMathBlock(string latex)
    {
        string pretty = FormatLatexToReadable(latex);
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = GetBrush("SubtleFillColorSecondaryBrush"),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 10, 14, 10),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = pretty,
                        FontFamily = new FontFamily("Cambria Math, Consolas"),
                        FontSize = 15,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                }
            }
        };
    }

    private static string FormatLatexToReadable(string latex)
    {
        if (string.IsNullOrWhiteSpace(latex)) return string.Empty;
        string s = latex.Trim();

        // Fractions & roots
        s = Regex.Replace(s, @"\\frac\{([^{}]+)\}\{([^{}]+)\}", "($1) / ($2)");
        s = Regex.Replace(s, @"\\sqrt\{([^{}]+)\}", "√($1)");

        var replacements = new (string Cmd, string Sym)[]
        {
            (@"\alpha", "α"), (@"\beta", "β"), (@"\gamma", "γ"), (@"\delta", "δ"),
            (@"\epsilon", "ε"), (@"\theta", "θ"), (@"\lambda", "λ"), (@"\mu", "μ"),
            (@"\pi", "π"), (@"\sigma", "σ"), (@"\phi", "φ"), (@"\omega", "ω"),
            (@"\Delta", "Δ"), (@"\Sigma", "∑"), (@"\Omega", "Ω"), (@"\Pi", "∏"),
            (@"\sum", "∑"), (@"\prod", "∏"), (@"\int", "∫"), (@"\infty", "∞"),
            (@"\partial", "∂"), (@"\nabla", "∇"), (@"\pm", "±"), (@"\mp", "∓"),
            (@"\times", "×"), (@"\cdot", "·"), (@"\div", "÷"), (@"\neq", "≠"),
            (@"\leq", "≤"), (@"\geq", "≥"), (@"\approx", "≈"), (@"\equiv", "≡"),
            (@"\in", "∈"), (@"\notin", "∉"), (@"\subset", "⊂"), (@"\cup", "∪"),
            (@"\cap", "∩"), (@"\rightarrow", "→"), (@"\to", "→"), (@"\leftarrow", "←"),
            (@"\leftrightarrow", "↔"), (@"\Rightarrow", "⇒"), (@"\forall", "∀"),
            (@"\exists", "∃"), (@"\degree", "°"), (@"\left", ""), (@"\right", ""),
            (@"\,", " "), (@"\;", " "), (@"\!", ""), (@"\{", "{"), (@"\}", "}")
        };
        foreach (var (cmd, sym) in replacements)
            s = s.Replace(cmd, sym, StringComparison.Ordinal);

        return s;
    }

    private static UIElement RenderMermaidBlock(string source)
    {
        var lines = source.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .ToList();
        string headerType = lines.FirstOrDefault() ?? "diagram";

        var stack = new StackPanel { Spacing = 8 };

        // Header bar
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new FontIcon { Glyph = "\uE9D2", FontSize = 13, Foreground = GetBrush("AccentFillColorDefaultBrush") });
        titleStack.Children.Add(new TextBlock { Text = $"Mermaid • {headerType}", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Opacity = 0.85 });
        Grid.SetColumn(titleStack, 0);
        header.Children.Add(titleStack);

        var toggleBtn = new Button
        {
            Content = "Source",
            FontSize = 10.5,
            Padding = new Thickness(8, 2, 8, 2),
            CornerRadius = new CornerRadius(4)
        };
        Grid.SetColumn(toggleBtn, 1);
        header.Children.Add(toggleBtn);
        stack.Children.Add(header);

        // Native visual edges for flowchart/graph diagrams
        var visualPanel = new StackPanel { Spacing = 6 };
        var edgeMatches = new List<(string From, string Arrow, string Label, string To)>();
        foreach (var line in lines.Skip(1))
        {
            if (line.StartsWith("%%")) continue;
            var m = Regex.Match(line, @"^(.+?)\s*(-->|-->\|([^|]+)\||->|==>|-.->|->>|-->>)\s*(?:\|([^|]+)\|\s*)?(.+?);?$");
            if (m.Success)
            {
                string label = m.Groups[3].Success ? m.Groups[3].Value : (m.Groups[4].Success ? m.Groups[4].Value : string.Empty);
                edgeMatches.Add((CleanMermaidNode(m.Groups[1].Value), m.Groups[2].Value, label.Trim(), CleanMermaidNode(m.Groups[5].Value)));
            }
        }

        if (edgeMatches.Count > 0)
        {
            foreach (var (from, _, label, to) in edgeMatches)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                row.Children.Add(MakeMermaidNodeBox(from));
                var arrowText = string.IsNullOrEmpty(label) ? "→" : $"— {label} →";
                row.Children.Add(new TextBlock
                {
                    Text = arrowText,
                    FontSize = 12,
                    Opacity = 0.75,
                    VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(MakeMermaidNodeBox(to));
                visualPanel.Children.Add(row);
            }
        }
        else
        {
            visualPanel.Children.Add(new TextBlock
            {
                Text = source,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            });
        }

        var sourceBox = new TextBlock
        {
            Text = source,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11.5,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Visibility = Visibility.Collapsed
        };

        toggleBtn.Click += (_, _) =>
        {
            bool showSource = sourceBox.Visibility == Visibility.Collapsed;
            sourceBox.Visibility = showSource ? Visibility.Visible : Visibility.Collapsed;
            visualPanel.Visibility = showSource ? Visibility.Collapsed : Visibility.Visible;
            toggleBtn.Content = showSource ? "Diagram" : "Source";
        };

        stack.Children.Add(visualPanel);
        stack.Children.Add(sourceBox);

        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = GetBrush("SubtleFillColorSecondaryBrush"),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 10),
            Child = stack
        };
    }

    private static string CleanMermaidNode(string raw)
    {
        string s = raw.Trim();
        var m = Regex.Match(s, @"^[\w-]+\s*[\[\(\{""']+(.*?)[\]\)\}""']+$");
        return m.Success ? m.Groups[1].Value.Trim() : s;
    }

    private static Border MakeMermaidNodeBox(string label) => new()
    {
        CornerRadius = new CornerRadius(5),
        BorderBrush = GetBrush("AccentFillColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        Background = GetBrush("CardBackgroundFillColorDefaultBrush"),
        Padding = new Thickness(8, 3, 8, 3),
        Child = new TextBlock
        {
            Text = label,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        }
    };

    private static UIElement RenderSafeHtmlBlock(string rawHtml, Func<string, byte[]?>? attachmentLoader)
    {
        // Never execute script/style/iframe blocks — display safely as literal text.
        if (Regex.IsMatch(rawHtml, @"<\s*(script|style|iframe|object|embed)\b", RegexOptions.IgnoreCase))
        {
            return RenderCodeBlock(rawHtml, "html (inert)");
        }

        if (Regex.IsMatch(rawHtml, @"^\s*<hr\s*/?>\s*$", RegexOptions.IgnoreCase))
        {
            return new Border
            {
                Height = 1,
                Margin = new Thickness(0, 6, 0, 6),
                Background = GetBrush("DividerStrokeColorDefaultBrush")
            };
        }

        // Convert common safe HTML block tags to Markdown equivalents and parse natively.
        string h = rawHtml;
        var imgMatch = Regex.Match(h, @"<img\b[^>]*src=[""']([^""']+)[""'][^>]*>", RegexOptions.IgnoreCase);
        if (imgMatch.Success)
        {
            var altMatch = Regex.Match(h, @"alt=[""']([^""']*)[""']", RegexOptions.IgnoreCase);
            return RenderImageCard(altMatch.Success ? altMatch.Groups[1].Value : "Image", imgMatch.Groups[1].Value, attachmentLoader);
        }

        h = Regex.Replace(h, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        h = Regex.Replace(h, @"</?(p|div|section|article|header|footer|center)[^>]*>", "\n", RegexOptions.IgnoreCase);
        h = Regex.Replace(h, @"<h([1-6])[^>]*>(.*?)</h\1>", m => new string('#', int.Parse(m.Groups[1].Value)) + " " + m.Groups[2].Value + "\n", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        var rtb = CreateRichTextBlock(13.5);
        var para = new Paragraph();
        var state = new InlineFormatState();

        // Tokenize safe inline HTML tags and text
        var tokens = Regex.Split(h, @"(<[^>]+>)");
        foreach (var tok in tokens)
        {
            if (string.IsNullOrEmpty(tok)) continue;
            if (tok.StartsWith('<') && tok.EndsWith('>'))
                ApplyInlineHtmlTag(tok, para.Inlines, ref state);
            else
                para.Inlines.Add(MakeStyledInline(WebUtility.HtmlDecode(tok), state));
        }

        rtb.Blocks.Add(para);
        return rtb;
    }

    private static UIElement RenderCodeBlock(string code, string? lang)
    {
        var inner = new StackPanel { Spacing = 4 };
        if (!string.IsNullOrWhiteSpace(lang))
        {
            inner.Children.Add(new TextBlock
            {
                Text = lang,
                FontSize = 10.5,
                Opacity = 0.6,
                FontFamily = new FontFamily("Consolas")
            });
        }
        inner.Children.Add(new TextBlock
        {
            Text = code,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        });
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = GetBrush("SubtleFillColorSecondaryBrush"),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Child = inner
        };
    }

    private static UIElement RenderQuote(
        QuoteBlock qb,
        Action<int, bool>? onTaskToggled,
        Func<string, byte[]?>? attachmentLoader,
        ref int nextTaskIndex)
    {
        var inner = new StackPanel { Spacing = 4 };
        foreach (var child in qb)
        {
            var el = RenderBlock(child, onTaskToggled, attachmentLoader, ref nextTaskIndex);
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

    private static UIElement RenderList(
        ListBlock lb,
        Action<int, bool>? onTaskToggled,
        Func<string, byte[]?>? attachmentLoader,
        ref int nextTaskIndex)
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
                var el = RenderBlock(sub, onTaskToggled, attachmentLoader, ref nextTaskIndex);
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

    private static UIElement RenderTable(
        Table table,
        Action<int, bool>? onTaskToggled,
        Func<string, byte[]?>? attachmentLoader,
        ref int nextTaskIndex)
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
                        cellStack.Children.Add(RenderParagraph(p.Inline, 12.5, isBold: row.IsHeader, attachmentLoader));
                    else if (RenderBlock(b, onTaskToggled, attachmentLoader, ref nextTaskIndex) is UIElement el)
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
            if (inl is LiteralInline lit) parts.Add(WebUtility.HtmlDecode(lit.Content.ToString()));
            else if (inl is ContainerInline nested) parts.Add(ExtractInlineText(nested));
        }
        return string.Concat(parts);
    }

    private static Color ParseHexColor(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6 &&
            byte.TryParse(hex[0..2], System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(hex[2..4], System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(hex[4..6], System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            return Color.FromArgb(255, r, g, b);
        }
        return Color.FromArgb(255, 255, 230, 0);
    }

    /// <summary>
    /// Moves leading/trailing whitespace outside emphasis delimiters so inputs like
    /// "**bold text **" or "*italic *" or "~~strike ~~" still render as formatted text.
    /// Skips fenced code blocks and inline code spans.
    /// </summary>
    private static string NormalizeEmphasisWhitespace(string markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return markdown;
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        bool inFence = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))
            {
                inFence = !inFence;
                continue;
            }
            if (inFence) continue;

            // Protect inline code spans
            var codeSpans = new List<string>();
            string line = Regex.Replace(lines[i], @"`[^`]+`", m =>
            {
                codeSpans.Add(m.Value);
                return $"\u0001CODE{codeSpans.Count - 1}\u0002";
            });

            // ***bold italic***
            line = Regex.Replace(line, @"\*\*\*([^\*\n]+?)\*\*\*", m =>
            {
                string raw = m.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(raw)) return m.Value;
                string core = raw.Trim();
                int lead = raw.IndexOf(core, StringComparison.Ordinal);
                string pre = raw[..lead];
                string post = raw[(lead + core.Length)..];
                return $"{pre}***{core}***{post}";
            });

            // **bold**
            line = Regex.Replace(line, @"(?<!\*)\*\*([^\*\n]+?)\*\*(?!\*)", m =>
            {
                string raw = m.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(raw)) return m.Value;
                string core = raw.Trim();
                int lead = raw.IndexOf(core, StringComparison.Ordinal);
                string pre = raw[..lead];
                string post = raw[(lead + core.Length)..];
                return $"{pre}**{core}**{post}";
            });

            // *italic*
            line = Regex.Replace(line, @"(?<!\*)\*(?!\*)([^\*\n]+?)(?<!\*)\*(?!\*)", m =>
            {
                string raw = m.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(raw)) return m.Value;
                string core = raw.Trim();
                int lead = raw.IndexOf(core, StringComparison.Ordinal);
                string pre = raw[..lead];
                string post = raw[(lead + core.Length)..];
                return $"{pre}*{core}*{post}";
            });

            // ~~strikethrough~~
            line = Regex.Replace(line, @"~~([^~\n]+?)~~", m =>
            {
                string raw = m.Groups[1].Value;
                if (string.IsNullOrWhiteSpace(raw)) return m.Value;
                string core = raw.Trim();
                int lead = raw.IndexOf(core, StringComparison.Ordinal);
                string pre = raw[..lead];
                string post = raw[(lead + core.Length)..];
                return $"{pre}~~{core}~~{post}";
            });

            // Restore inline code spans
            line = Regex.Replace(line, @"\u0001CODE(\d+)\u0002", m => codeSpans[int.Parse(m.Groups[1].Value)]);
            lines[i] = line;
        }
        return string.Join("\n", lines);
    }

    private static Brush? GetBrush(string key)
    {
        if (Application.Current?.Resources?.TryGetValue(key, out var val) == true && val is Brush b)
            return b;
        return null;
    }
}
