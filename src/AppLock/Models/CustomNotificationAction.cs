namespace AppLock.Models;

using System;

/// <summary>
/// One button on a custom notification (for example Block / Allow / Details). The callback runs on
/// the UI thread when the button is clicked; the banner closes afterwards.
/// </summary>
public sealed class CustomNotificationAction
{
    public CustomNotificationAction(string text, Action? invoke = null, string? glyph = null)
    {
        Text = text;
        Invoke = invoke;
        Glyph = glyph;
    }

    public string Text { get; }

    public Action? Invoke { get; }

    /// <summary>Optional Segoe Fluent glyph shown in front of the text (for example a check).</summary>
    public string? Glyph { get; }
}
