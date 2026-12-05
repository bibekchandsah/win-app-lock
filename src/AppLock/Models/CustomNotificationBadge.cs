namespace AppLock.Models;

/// <summary>
/// A small labelled chip under a custom notification's description (for example "Disk" or
/// "TCP 8080"), optionally with a Segoe Fluent glyph in front of the text.
/// </summary>
public sealed class CustomNotificationBadge
{
    public CustomNotificationBadge(string text, string? glyph = null)
    {
        Text = text;
        Glyph = glyph;
    }

    public string Text { get; }

    public string? Glyph { get; }
}
