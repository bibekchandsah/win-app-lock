namespace AppLock.Models;

using System;

/// <summary>
/// One button on a custom notification (for example Block / Allow / Details). The callback runs on
/// the UI thread when the button is clicked; the banner closes afterwards.
/// </summary>
public sealed class CustomNotificationAction
{
    public CustomNotificationAction(string text, Action? invoke = null)
    {
        Text = text;
        Invoke = invoke;
    }

    public string Text { get; }

    public Action? Invoke { get; }
}
