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
        if (target.Inlines is null)
        {
            return;
        }

        target.Inlines.Clear();
        if (args.NewValue is not MarkdownBlock block)
        {
            return;
        }

        switch (block.Kind)
        {
            case MarkdownBlockKind.Heading1:
            case MarkdownBlockKind.Heading2:
                target.FontSize = 15.5;
                target.FontWeight = FontWeight.Bold;
                target.Margin = new Thickness(0, 10, 0, 4);
                break;
            case MarkdownBlockKind.Heading3:
                target.FontSize = 14;
                target.FontWeight = FontWeight.SemiBold;
                target.Margin = new Thickness(0, 8, 0, 2);
                break;
            case MarkdownBlockKind.Bullet:
                target.FontSize = 13;
                target.FontWeight = FontWeight.Normal;
                target.Margin = new Thickness(10, 2, 0, 2);
                target.Inlines.Add(new Run("•  ") { FontWeight = FontWeight.Bold });
                break;
            case MarkdownBlockKind.Quote:
                target.FontSize = 12.5;
                target.FontStyle = FontStyle.Italic;
                target.Margin = new Thickness(12, 4, 0, 4);
                break;
            default:
                target.FontSize = 13;
                target.FontWeight = FontWeight.Normal;
                target.Margin = new Thickness(0, 2, 0, 4);
                break;
        }

        IBrush? monoBrush = ResolveBrush(target, "LlInfoFgBrush");
        FontFamily? monoFont = ResolveFont(target, "LlFontMono");

        foreach (MarkdownSpan span in block.Spans)
        {
            Run run = new(span.Text);
            switch (span.Kind)
            {
                case MarkdownSpanKind.Bold:
                    run.FontWeight = FontWeight.Bold;
                    break;
                case MarkdownSpanKind.Code:
                    if (monoFont is not null)
                    {
                        run.FontFamily = monoFont;
                    }
                    if (monoBrush is not null)
                    {
                        run.Foreground = monoBrush;
                    }
                    break;
            }

            target.Inlines.Add(run);
        }
    }

    private static IBrush? ResolveBrush(Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out object? res) ? res as IBrush : null;

    private static FontFamily? ResolveFont(Control control, string key) =>
        control.TryFindResource(key, control.ActualThemeVariant, out object? res) ? res as FontFamily : null;
}
