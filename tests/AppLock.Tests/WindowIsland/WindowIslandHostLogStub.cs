namespace AppLock.WindowIsland.Host;

/// <summary>
/// Test-only stand-in for the WinUI Window Island host. The linked notification watcher only calls
/// <see cref="Log"/>; the real host needs the XAML application, which the test process does not start.
/// </summary>
public sealed class WindowIslandHost
{
    public static void Log(string message) { }
}
