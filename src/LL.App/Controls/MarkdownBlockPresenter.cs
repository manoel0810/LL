using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LL.Core.Updates;

namespace LL.App.Controls;

/// <summary>
/// Attached property rendering <see cref="MarkdownBlock"/> spans cleanly inside Avalonia <see cref="TextBlock"/> controls
/// using Design System resources instead of displaying raw Markdown syntax.
/// </summary>
/// <remarks>
/// Brushes are bound through resource observables (not resolved once) so Dark/Light switching repaints
/// already-rendered changelogs, and every visual property is reset per block because item containers are recycled.
/// </remarks>
public static class MarkdownInlines
{
    public static readonly AttachedProperty<MarkdownBlock?> BlockProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, MarkdownBlock?>("Block", typeof(MarkdownInlines));

    static MarkdownInlines()
    {
        BlockProperty.Changed.AddClassHandler<TextBlock>(OnBlockChanged);
    }

    public static MarkdownBlock? GetBlock(TextBlock element) => element.GetValue(BlockProperty);

    public static void SetBlock(TextBlock element, MarkdownBlock? value) => element.SetValue(BlockProperty, value);

    private static void OnBlockChanged(TextBlock target, AvaloniaPropertyChangedEventArgs args)
    {
        target.Inlines ??= [];
        target.Inlines.Clear();
        if (args.NewValue is not MarkdownBlock block)
        {
            return;
        }

        ApplyBlockTypography(target, block.Kind);

        if (block.Kind == MarkdownBlockKind.Bullet)
        {
            Run bullet = new("•  ") { FontWeight = FontWeight.Bold };
            BindResource(bullet, TextElement.ForegroundProperty, target, "LlAccentVioletBrush");
            target.Inlines.Add(bullet);
        }

        foreach (MarkdownSpan span in block.Spans)
        {
            target.Inlines.Add(CreateRun(target, span));
        }
    }

    private static void ApplyBlockTypography(TextBlock target, MarkdownBlockKind kind)
    {
        target.FontStyle = FontStyle.Normal;
        target.FontWeight = FontWeight.Normal;
        target.FontSize = 13;
        target.LineHeight = 20;
        target.Margin = new Thickness(0, 2, 0, 4);

        switch (kind)
        {
            case MarkdownBlockKind.Heading1:
            case MarkdownBlockKind.Heading2:
                target.FontSize = 15.5;
                target.LineHeight = 22;
                target.FontWeight = FontWeight.Bold;
                target.Margin = new Thickness(0, 10, 0, 4);
                break;
            case MarkdownBlockKind.Heading3:
                target.FontSize = 14;
                target.FontWeight = FontWeight.SemiBold;
                target.Margin = new Thickness(0, 8, 0, 2);
                break;
            case MarkdownBlockKind.Bullet:
                target.Margin = new Thickness(6, 2, 0, 2);
                break;
            case MarkdownBlockKind.Quote:
                target.FontSize = 12.5;
                target.FontStyle = FontStyle.Italic;
                target.Margin = new Thickness(12, 4, 0, 4);
                break;
        }
    }

    private static Run CreateRun(TextBlock target, MarkdownSpan span)
    {
        Run run = new(span.Text);
        switch (span.Kind)
        {
            case MarkdownSpanKind.Bold:
                run.FontWeight = FontWeight.SemiBold;
                BindResource(run, TextElement.ForegroundProperty, target, "LlInkBrush");
                break;
            case MarkdownSpanKind.Italic:
                run.FontStyle = FontStyle.Italic;
                break;
            case MarkdownSpanKind.Code:
                // Thin spaces give the inline code background a little breathing room like a chip.
                run.Text = $" {span.Text} ";
                run.FontSize = target.FontSize - 1;
                BindResource(run, TextElement.FontFamilyProperty, target, "LlFontMono");
                BindResource(run, TextElement.ForegroundProperty, target, "LlInfoFgBrush");
                BindResource(run, TextElement.BackgroundProperty, target, "LlInfoBgBrush");
                break;
        }

        return run;
    }

    private static void BindResource(Run run, AvaloniaProperty property, Control host, string key) =>
        run.Bind(property, host.GetResourceObservable(key));
}
