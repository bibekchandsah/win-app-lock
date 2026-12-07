using System;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Services.Firewall;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AppLock.Views;

/// <summary>
/// The Details button on a Port Watch alert: a read-only summary of the port the alert was about.
/// It is built here (rather than on the Internet Access page) so the alert can explain itself even
/// when the page has not been opened yet.
/// </summary>
public static class PortWatchDetailsDialog
{
    public static async Task ShowAsync(CandidatePortInfo port, XamlRoot? xamlRoot)
    {
        if (port is null || xamlRoot is null)
            return;

        var panel = new StackPanel { Spacing = 12, MaxWidth = 460 };

        panel.Children.Add(CreateCard("PROCESS", new[]
        {
            ("Application", string.IsNullOrWhiteSpace(port.AppName) ? "Unknown" : port.AppName),
            ("Executable path", string.IsNullOrWhiteSpace(port.AppPath) ? "Not available / System protected" : port.AppPath)
        }));

        panel.Children.Add(CreateCard("SOCKET", new[]
        {
            ("Protocol & port", $"{port.Protocol} · Port {port.Port}"),
            ("Reach scope", port.Scope switch
            {
                PortScope.AllInterfaces => "All interfaces — reachable from your network",
                PortScope.LocalNetwork => "Local network — reachable from devices on your network",
                _ => "Localhost only — not reachable from the network"
            })
        }));

        panel.Children.Add(CreateCard("PORT WATCH", new[]
        {
            ("First seen", port.FirstSeen.ToLocalTime().ToString("g")),
            ("Status", "Not in your Known & Allowed Ports, so alerts stay on for it")
        }));

        var advice = new TextBlock
        {
            Text = "Block stops incoming traffic to this port with an AppLock rule. Allow adds it to the known ports list so it never alerts again. If you do nothing, Port Watch alerts again the next time this port opens.",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = GetBrush("TextFillColorSecondaryBrush")
        };
        panel.Children.Add(advice);

        var dialog = new ContentDialog
        {
            Title = $"Port {port.Port} ({port.Protocol}) details",
            Content = new ScrollViewer { Content = panel, MaxHeight = 460 },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot
        };

        await dialog.ShowAsync();
    }

    private static Border CreateCard(string header, (string Label, string Value)[] rows)
    {
        var card = new Border
        {
            Background = GetBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12)
        };

        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock
        {
            Text = header,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetBrush("AccentTextFillColorPrimaryBrush")
        });

        foreach (var (label, value) in rows)
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var labelBlock = new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = GetBrush("TextFillColorSecondaryBrush")
            };
            Grid.SetColumn(labelBlock, 0);
            grid.Children.Add(labelBlock);

            var valueBlock = new TextBlock
            {
                Text = value,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(valueBlock, 1);
            grid.Children.Add(valueBlock);

            stack.Children.Add(grid);
        }

        card.Child = stack;
        return card;
    }

    /// <summary>Looks a theme brush up by key; a missing key leaves the element on its default.</summary>
    private static Brush? GetBrush(string key)
    {
        try
        {
            if (Application.Current?.Resources is { } resources && resources.TryGetValue(key, out var value))
                return value as Brush;
        }
        catch
        {
            // Fall through to the default brush.
        }

        return null;
    }
}
