using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Atlas.Core.Data;

namespace Atlas.App.Overlays;

/// <summary>
/// Factory for the three orbital overlay windows (Currency / Kill / Timer),
/// mirroring the documented POAG layout with sample content in v1.
/// </summary>
public static class OverlayWindows
{
    public static Window CreateCurrency(string title = "Atlas Currency", IReadOnlyList<CurrencyEntry>? entries = null) =>
        CreateShell(title, BuildCurrencyPanel(title, entries));

    /// <summary>Currency panel content (rebuilt on refresh while the run ticks).</summary>
    public static StackPanel BuildCurrencyPanel(string title, IReadOnlyList<CurrencyEntry>? entries)
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(12) };
        panel.Children.Add(Header(title));
        if (entries is { Count: > 0 })
        {
            foreach (CurrencyEntry e in entries)
                panel.Children.Add(new TextBlock { Text = $"{e.Name} ×{e.Count}" });
        }
        else
        {
            panel.Children.Add(new TextBlock { Text = "Exalted Orb ×3" });
            panel.Children.Add(new TextBlock { Text = "Divine Orb ×1" });
            panel.Children.Add(new TextBlock { Text = "Mirror Shard ×2" });
        }
        return panel;
    }

    public static Window CreateKill(string title = "Atlas Kill")
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(12) };
        panel.Children.Add(Header(title));
        panel.Children.Add(new TextBlock { Text = "Rare — Bramblefang  +12s" });
        panel.Children.Add(new TextBlock { Text = "Unique — The Hollow King  +48s" });
        return CreateShell(title, panel);
    }

    public static Window CreateTimer(string title = "Atlas Timer")
    {
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(12) };
        panel.Children.Add(Header(title));
        panel.Children.Add(new TextBlock { Text = "Map run   04:12" });
        panel.Children.Add(new TextBlock { Text = "Boss      02:47" });
        return CreateShell(title, panel);
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.SemiBold,
        FontSize = 15,
    };

    private static Window CreateShell(string title, Control content) => new()
    {
        Title = title,
        Width = 280,
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        Topmost = true,
        Background = new SolidColorBrush(Color.FromArgb(220, 24, 24, 28)),
        Content = content,
    };
}
