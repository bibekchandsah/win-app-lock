using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using AppLock.Models;

namespace AppLock.WindowIsland.Modules;

public enum CommandItemKind
{
    Calculator,
    SystemCommand,
    Application,
    FileOrFolder,
    LauncherShortcut,
    WebSearch
}

/// <summary>One result item displayed in the Command Bar.</summary>
public sealed class CommandBarItem
{
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string IconGlyph { get; set; } = "\uE721";
    public string AccentHex { get; set; } = "#60CDFF";
    public CommandItemKind Kind { get; set; }
    public string ActionData { get; set; } = string.Empty;
    public bool IsSelected { get; set; }
}

/// <summary>
/// Evaluates queries for the Command Bar: math calculations, built-in system commands,
/// indexed files & apps, launcher shortcuts, and web search fallback (island.md Section 8).
/// </summary>
public sealed class WindowIslandCommandService
{
    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();

    [DllImport("PowrProf.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    private static readonly Regex BareDomainRegex = new(
        @"^(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,24}$",
        RegexOptions.Compiled);

    private static readonly Regex IPv4Regex = new(
        @"^(?:\d{1,3}\.){3}\d{1,3}$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> NonUrlFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "dll", "msi", "bat", "cmd", "ps1", "vbs",
        "txt", "md", "log", "pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "csv",
        "png", "jpg", "jpeg", "gif", "bmp", "webp", "svg", "ico",
        "mp4", "mkv", "avi", "mov", "wmv", "mp3", "wav", "flac", "ogg", "m4a",
        "zip", "rar", "7z", "tar", "gz",
        "json", "xml", "yaml", "yml", "ini", "cfg", "toml",
        "cs", "xaml", "csproj", "sln", "py", "js", "ts", "tsx", "jsx", "css", "html", "cpp", "h", "java", "go", "rs"
    };

    private static bool TryNormalizeDirectUrl(string input, out string url)
    {
        url = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;

        string trimmed = input.Trim();
        if (trimmed.Any(char.IsWhiteSpace)) return false;
        if (trimmed.StartsWith('@') || trimmed.StartsWith('>') || trimmed.StartsWith('/') || trimmed.StartsWith('-') || trimmed.StartsWith('\\'))
            return false;
        // Skip Windows drive paths like C:\foo or C:/foo
        if (trimmed.Length >= 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'))
            return false;

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var explicitUri) &&
                !string.IsNullOrWhiteSpace(explicitUri.Host))
            {
                url = explicitUri.ToString();
                return true;
            }
            return false;
        }

        // Isolate authority (host[:port]) from optional /path, ?query, #fragment
        int sepIdx = trimmed.IndexOfAny(new[] { '/', '?', '#' });
        string authority = sepIdx >= 0 ? trimmed[..sepIdx] : trimmed;
        bool hasPathOrQuery = sepIdx >= 0;

        string host = authority;
        int colonIdx = authority.LastIndexOf(':');
        if (colonIdx > 0)
        {
            string portPart = authority[(colonIdx + 1)..];
            if (!int.TryParse(portPart, out int port) || port < 1 || port > 65535)
                return false;
            host = authority[..colonIdx];
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            url = $"http://{trimmed}";
            return true;
        }

        if (IPv4Regex.IsMatch(host))
        {
            if (host.Split('.').All(p => int.TryParse(p, out int n) && n >= 0 && n <= 255))
            {
                url = $"http://{trimmed}";
                return true;
            }
            return false;
        }

        if (!BareDomainRegex.IsMatch(host)) return false;

        // Avoid treating single-dot filenames (e.g. notes.txt, setup.exe) as URLs unless a path/port is given.
        if (!hasPathOrQuery && colonIdx < 0)
        {
            int dotCount = host.Count(c => c == '.');
            if (dotCount == 1)
            {
                string tld = host[(host.LastIndexOf('.') + 1)..];
                if (NonUrlFileExtensions.Contains(tld)) return false;
            }
        }

        url = $"https://{trimmed}";
        return true;
    }

    private readonly WindowIslandFileIndex _fileIndex;
    private readonly WindowIslandLauncher _launcher;
    private WindowIslandSettings _settings;
    private static readonly DataTable _mathTable = new();

    public event Action<CustomSearchCommand>? SearchCommandAdded;

    public WindowIslandCommandService(WindowIslandFileIndex fileIndex, WindowIslandLauncher launcher, WindowIslandSettings? settings = null)
    {
        _fileIndex = fileIndex;
        _launcher  = launcher;
        _settings  = settings ?? new WindowIslandSettings();
    }

    public void UpdateSettings(WindowIslandSettings settings)
    {
        _settings = settings ?? new WindowIslandSettings();
    }

    public List<CommandBarItem> Query(string rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery)) return new List<CommandBarItem>();
        string query = rawQuery.Trim();
        var results = new List<CommandBarItem>();

        // 0. Check @ Search Commands & Quick Add
        if (query.StartsWith("@"))
        {
            if (query.StartsWith("@add ", StringComparison.OrdinalIgnoreCase))
            {
                var parts = query[5..].Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2)
                {
                    string tag = CustomSearchCommand.NormalizeCommand(parts[0]);
                    string url = parts[1].Trim();
                    results.Add(new CommandBarItem
                    {
                        Title = $"Add Search Command: {tag}",
                        Subtitle = $"Save query URL: {url} (Enter to save)",
                        IconGlyph = "\uE710",
                        AccentHex = "#60CDFF",
                        Kind = CommandItemKind.SystemCommand,
                        ActionData = $"addsearch:{tag}|{url}"
                    });
                    if (results.Count > 0) results[0].IsSelected = true;
                    return results;
                }
            }

            var searches = _settings.GetCustomSearches();
            if (TryBuildMultiAtCommandResults(query, searches, results))
            {
                if (results.Count > 0) results[0].IsSelected = true;
                return results;
            }

            int spaceIndex = query.IndexOf(' ');
            string cmdTag = (spaceIndex > 0 ? query[..spaceIndex] : query).Trim();
            string searchTerm = (spaceIndex > 0 ? query[(spaceIndex + 1)..].Trim() : string.Empty);

            if (TryBuildWindowControlResults(cmdTag, searchTerm, results))
            {
                if (results.Count > 0) results[0].IsSelected = true;
                return results;
            }

            var exactMatch = searches.FirstOrDefault(s => MatchesCommand(s, cmdTag));

            if (exactMatch != null)
            {
                if (!string.IsNullOrEmpty(searchTerm))
                {
                    string targetUrl = exactMatch.BuildUrl(searchTerm);
                    results.Add(new CommandBarItem
                    {
                        Title = $"Search {exactMatch.Name}: \"{searchTerm}\"",
                        Subtitle = $"{targetUrl} (Enter to search)",
                        IconGlyph = exactMatch.IconGlyph,
                        AccentHex = exactMatch.AccentHex,
                        Kind = CommandItemKind.WebSearch,
                        ActionData = exactMatch.IsIncognito ? $"incognito:{targetUrl}" : targetUrl
                    });

                    var (defName, _, defAccent) = _settings.ResolveDefaultSearchEngine();
                    if (!exactMatch.Command.Equals("@google", StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(defName, "Google", StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(new CommandBarItem
                        {
                            Title = $"Search {defName}: \"{searchTerm}\"",
                            Subtitle = $"Search with default browser on {defName}",
                            IconGlyph = "\uE721",
                            AccentHex = defAccent,
                            Kind = CommandItemKind.WebSearch,
                            ActionData = _settings.BuildDefaultSearchUrl(searchTerm)
                        });
                    }

                    if (exactMatch.Command.Equals("@weather", StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(new CommandBarItem
                        {
                            Title = "Open Island Weather Tab",
                            Subtitle = "View local weather forecast in Island",
                            IconGlyph = "\uE9CA",
                            AccentHex = "#FFB900",
                            Kind = CommandItemKind.SystemCommand,
                            ActionData = "tab:weather"
                        });
                    }
                }
                else
                {
                    results.Add(new CommandBarItem
                    {
                        Title = $"{exactMatch.Command}  ·  Search {exactMatch.Name}",
                        Subtitle = $"Type query (e.g. \"{exactMatch.Command} something\") or Enter to open {exactMatch.BaseUrl}",
                        IconGlyph = exactMatch.IconGlyph,
                        AccentHex = exactMatch.AccentHex,
                        Kind = CommandItemKind.WebSearch,
                        ActionData = exactMatch.IsIncognito ? $"incognito:{exactMatch.BaseUrl}" : exactMatch.BaseUrl
                    });
                }

                if (results.Count > 0) results[0].IsSelected = true;
                return results;
            }

            // No exact match — list matching window commands + search commands
            string filter = cmdTag.TrimStart('@');
            if (string.IsNullOrEmpty(searchTerm))
            {
                AddMatchingWindowCommandSuggestions(filter, results);
            }

            var matchingEngines = searches.Where(s =>
                string.IsNullOrEmpty(filter) ||
                s.Command.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (var eng in matchingEngines)
            {
                if (!string.IsNullOrEmpty(searchTerm))
                {
                    string u = eng.BuildUrl(searchTerm);
                    results.Add(new CommandBarItem
                    {
                        Title = $"Search {eng.Name}: \"{searchTerm}\"",
                        Subtitle = $"{eng.Command}  ·  {u}",
                        IconGlyph = eng.IconGlyph,
                        AccentHex = eng.AccentHex,
                        Kind = CommandItemKind.WebSearch,
                        ActionData = eng.IsIncognito ? $"incognito:{u}" : u
                    });
                }
                else
                {
                    results.Add(new CommandBarItem
                    {
                        Title = $"{eng.Command}  ·  Search {eng.Name}",
                        Subtitle = $"Type \"{eng.Command} <query>\" to search {eng.Name} ({eng.BaseUrl})",
                        IconGlyph = eng.IconGlyph,
                        AccentHex = eng.AccentHex,
                        Kind = CommandItemKind.WebSearch,
                        ActionData = eng.IsIncognito ? $"incognito:{eng.BaseUrl}" : eng.BaseUrl
                    });
                }
            }

            if (results.Count > 0) results[0].IsSelected = true;
            return results;
        }

        // 1. Check Calculator
        if (TryEvaluateMath(query, out string calcResult))
        {
            results.Add(new CommandBarItem
            {
                Title = $"= {calcResult}",
                Subtitle = $"Math calculation for \"{query}\" (Enter to copy)",
                IconGlyph = "\uE1D2",
                AccentHex = "#60CDFF",
                Kind = CommandItemKind.Calculator,
                ActionData = calcResult
            });
        }

        // 2. Check Built-in Commands
        string qLower = query.ToLowerInvariant();
        if (qLower == "lock" || qLower.StartsWith("lock "))
        {
            results.Add(new CommandBarItem
            {
                Title = "Lock Workstation",
                Subtitle = "Lock current Windows session immediately",
                IconGlyph = "\uE72E",
                AccentHex = "#FFB900",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "lock"
            });
        }
        else if (qLower == "sleep")
        {
            results.Add(new CommandBarItem
            {
                Title = "Sleep PC",
                Subtitle = "Put computer to sleep",
                IconGlyph = "\uE708",
                AccentHex = "#FFB900",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "sleep"
            });
        }
        else if (qLower == "restart")
        {
            results.Add(new CommandBarItem
            {
                Title = "Restart PC",
                Subtitle = "Reboot computer",
                IconGlyph = "\uE777",
                AccentHex = "#FF4343",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "restart"
            });
        }
        else if (qLower == "shutdown" || qLower == "shut down")
        {
            results.Add(new CommandBarItem
            {
                Title = "Shut Down PC",
                Subtitle = "Power off computer",
                IconGlyph = "\uE7E8",
                AccentHex = "#FF4343",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "shutdown"
            });
        }
        else if (qLower.StartsWith("note ") || qLower == "note")
        {
            string noteText = query.Length > 5 ? query[5..].Trim() : string.Empty;
            results.Add(new CommandBarItem
            {
                Title = string.IsNullOrEmpty(noteText) ? "New Note" : $"Note: {noteText}",
                Subtitle = "Save note in Island Note tab",
                IconGlyph = "\uE70B",
                AccentHex = "#FFD700",
                Kind = CommandItemKind.SystemCommand,
                ActionData = $"note:{noteText}"
            });
        }
        else if (qLower.StartsWith("remind ") || qLower == "remind")
        {
            string remindText = query.Length > 7 ? query[7..].Trim() : string.Empty;
            results.Add(new CommandBarItem
            {
                Title = string.IsNullOrEmpty(remindText) ? "New Reminder" : $"Remind: {remindText}",
                Subtitle = "Set a reminder",
                IconGlyph = "\uEA8F",
                AccentHex = "#FF8C00",
                Kind = CommandItemKind.SystemCommand,
                ActionData = $"remind:{remindText}"
            });
        }
        else if (qLower.StartsWith("timer ") || qLower == "timer")
        {
            string timerText = query.Length > 6 ? query[6..].Trim() : string.Empty;
            results.Add(new CommandBarItem
            {
                Title = string.IsNullOrEmpty(timerText) ? "Start Timer" : $"Timer: {timerText}",
                Subtitle = "Start a countdown timer",
                IconGlyph = "\uE916",
                AccentHex = "#60CDFF",
                Kind = CommandItemKind.SystemCommand,
                ActionData = $"timer:{timerText}"
            });
        }
        else if (qLower == "weather")
        {
            results.Add(new CommandBarItem
            {
                Title = "Weather",
                Subtitle = "Open Island Weather tab",
                IconGlyph = "\uE9CA",
                AccentHex = "#60CDFF",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "tab:weather"
            });
        }
        else if (qLower == "clipboard")
        {
            results.Add(new CommandBarItem
            {
                Title = "Clipboard History",
                Subtitle = "Open Island Clipboard tab",
                IconGlyph = "\uF0E3",
                AccentHex = "#60CDFF",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "tab:clipboard"
            });
        }
        else if (qLower == "shelf")
        {
            results.Add(new CommandBarItem
            {
                Title = "Shelf",
                Subtitle = "Open Island Shelf tab",
                IconGlyph = "\uE8F1",
                AccentHex = "#60CDFF",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "tab:shelf"
            });
        }
        else if (qLower == "settings")
        {
            results.Add(new CommandBarItem
            {
                Title = "Island Settings",
                Subtitle = "Open Island configuration",
                IconGlyph = "\uE713",
                AccentHex = "#60CDFF",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "settings"
            });
        }
        else if (qLower == "-through" || qLower == "-th" || qLower == "through" || qLower == "through mode")
        {
            bool isOn = _settings.ThroughMode;
            results.Add(new CommandBarItem
            {
                Title = isOn ? "Through Mode: Turn Off" : "Through Mode: Turn On",
                Subtitle = isOn
                    ? "Currently ON — folded island ignores clicks & hover (Enter to disable)"
                    : "Currently OFF — folded island lets clicks through & ignores hover (Enter to enable)",
                IconGlyph = "\uE7C1",
                AccentHex = isOn ? "#FFB900" : "#60CDFF",
                Kind = CommandItemKind.SystemCommand,
                ActionData = "through"
            });
            if (qLower.StartsWith("-"))
            {
                results[0].IsSelected = true;
                return results;
            }
        }

        // 3. Check Launcher shortcuts
        foreach (var sc in _launcher.Items)
        {
            if (sc.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                sc.Target.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new CommandBarItem
                {
                    Title = sc.Name,
                    Subtitle = $"Shortcut: {sc.Target}",
                    IconGlyph = "\uE714",
                    AccentHex = "#60CDFF",
                    Kind = CommandItemKind.LauncherShortcut,
                    ActionData = sc.Target
                });
            }
        }

        // 4. Check File & App Index
        var fileResults = _fileIndex.Search(query, maxResults: 8);
        foreach (var f in fileResults)
        {
            results.Add(new CommandBarItem
            {
                Title = f.Name,
                Subtitle = f.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ? "Windows App" : f.Path,
                IconGlyph = f.IsApp ? "\uE71D" : (f.IsDirectory ? "\uE8B7" : "\uE756"),
                AccentHex = f.IsApp ? "#60CDFF" : (f.IsDirectory ? "#FFD700" : "#C0FFFFFF"),
                Kind = f.IsApp ? CommandItemKind.Application : CommandItemKind.FileOrFolder,
                ActionData = f.Path
            });
        }

        // 5. Direct URL detection (e.g. google.com, example.com.np, claude.ai, https://...)
        if (TryNormalizeDirectUrl(query, out string directUrl))
        {
            results.Insert(0, new CommandBarItem
            {
                Title = $"Open URL: {directUrl}",
                Subtitle = "Open directly in default browser",
                IconGlyph = "\uE774",
                AccentHex = "#60CDFF",
                Kind = CommandItemKind.WebSearch,
                ActionData = directUrl
            });
        }

        // 6. Fallback: Search across configured default web engine
        var (engineName, _, engineAccent) = _settings.ResolveDefaultSearchEngine();
        results.Add(new CommandBarItem
        {
            Title = $"Search {engineName}: \"{query}\"",
            Subtitle = $"Search with default browser on {engineName}",
            IconGlyph = "\uE774",
            AccentHex = engineAccent,
            Kind = CommandItemKind.WebSearch,
            ActionData = _settings.BuildDefaultSearchUrl(query)
        });

        results.Add(new CommandBarItem
        {
            Title = $"Search YouTube: \"{query}\"",
            Subtitle = "Search videos on YouTube (@youtube)",
            IconGlyph = "\uE714",
            AccentHex = "#FF0000",
            Kind = CommandItemKind.WebSearch,
            ActionData = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}"
        });

        results.Add(new CommandBarItem
        {
            Title = "More searches with @command (e.g. @youtube, @google, @github…)",
            Subtitle = "Type @ in command bar to search 25+ services or add custom URLs",
            IconGlyph = "\uE721",
            AccentHex = "#60CDFF",
            Kind = CommandItemKind.SystemCommand,
            ActionData = "settings"
        });

        if (results.Count > 0)
        {
            results[0].IsSelected = true;
        }

        return results;
    }

    public async Task ExecuteAsync(CommandBarItem item, Action<int>? switchTabAction = null, Action? openSettingsAction = null, Action? toggleThroughAction = null)
    {
        try
        {
            switch (item.Kind)
            {
                case CommandItemKind.Calculator:
                    SetClipboard(item.ActionData);
                    break;

                case CommandItemKind.SystemCommand:
                    HandleSystemCommand(item.ActionData, switchTabAction, openSettingsAction, toggleThroughAction);
                    break;

                case CommandItemKind.Application:
                case CommandItemKind.FileOrFolder:
                case CommandItemKind.LauncherShortcut:
                    if (item.ActionData.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                        Process.Start(new ProcessStartInfo("explorer.exe", item.ActionData) { UseShellExecute = true });
                    else
                        Process.Start(new ProcessStartInfo(item.ActionData) { UseShellExecute = true });
                    break;

                case CommandItemKind.WebSearch:
                    ExecuteWebSearch(item.ActionData);
                    break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[WindowIslandCommandService] Execute error: {ex.Message}");
        }
        await Task.CompletedTask;
    }

    public void ShowInFolder(CommandBarItem item)
    {
        try
        {
            string path = item.ActionData;
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
        }
        catch { }
    }

    public void CopyPathOrData(CommandBarItem item)
    {
        SetClipboard(item.ActionData);
    }

    private void HandleSystemCommand(string cmd, Action<int>? switchTabAction, Action? openSettingsAction, Action? toggleThroughAction)
    {
        if (cmd == "lock")
        {
            LockWorkStation();
        }
        else if (cmd == "through")
        {
            toggleThroughAction?.Invoke();
        }
        else if (cmd == "sleep")
        {
            SetSuspendState(false, false, false);
        }
        else if (cmd == "restart")
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = true });
        }
        else if (cmd == "shutdown")
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { UseShellExecute = true });
        }
        else if (cmd == "settings" || cmd == "command_help")
        {
            openSettingsAction?.Invoke();
        }
        else if (cmd.StartsWith("addsearch:"))
        {
            var payload = cmd[10..];
            var parts = payload.Split('|');
            if (parts.Length >= 2)
            {
                string tag = CustomSearchCommand.NormalizeCommand(parts[0]);
                string url = parts[1].Trim();
                string name = tag.TrimStart('@');
                if (name.Length > 0) name = char.ToUpper(name[0]) + name[1..];
                var search = new CustomSearchCommand(tag, name, url);
                _settings.GetCustomSearches().Add(search);
                SearchCommandAdded?.Invoke(search);
            }
        }
        else if (cmd.StartsWith("win:"))
        {
            var parts = cmd.Split(':');
            if (parts.Length == 3 && nint.TryParse(parts[2], out nint hwnd))
            {
                AppLock.Services.WindowControlAction? action = parts[1] switch
                {
                    "focus"    => AppLock.Services.WindowControlAction.Focus,
                    "maximize" => AppLock.Services.WindowControlAction.Maximize,
                    "minimize" => AppLock.Services.WindowControlAction.Minimize,
                    "close"    => AppLock.Services.WindowControlAction.Close,
                    _          => null
                };
                if (action.HasValue)
                {
                    AppLock.Services.WindowEnumerator.PerformWindowAction(hwnd, action.Value);
                }
            }
        }
        else if (cmd.StartsWith("tab:"))
        {
            string tab = cmd[4..];
            int idx = tab switch
            {
                "clipboard" => 1,
                "shelf"     => 2,
                "text"      => 3,
                "chat"      => 4,
                "note"      => 5,
                "calendar"  => 6,
                "date"      => 6,
                "weather"   => 7,
                "controls"  => 8,
                _           => 0
            };
            switchTabAction?.Invoke(idx);
        }
    }

    private static readonly (string Command, string Verb, string Key, string Glyph, string Accent)[] WindowControlCommands =
    {
        ("@focus",    "Focus",    "focus",    "\uE8A7", "#60CDFF"),
        ("@maximize", "Maximize", "maximize", "\uE922", "#6CCB5F"),
        ("@minimize", "Minimize", "minimize", "\uE921", "#FFB900"),
        ("@close",    "Close",    "close",    "\uE711", "#FF6B6B")
    };

    private static void AddMatchingWindowCommandSuggestions(string filter, List<CommandBarItem> results)
    {
        foreach (var wc in WindowControlCommands)
        {
            if (!string.IsNullOrEmpty(filter) &&
                !wc.Command.TrimStart('@').Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            results.Add(new CommandBarItem
            {
                Title = $"{wc.Command}  ·  {wc.Verb} window",
                Subtitle = $"Type \"{wc.Command} <app or title>\" (e.g. {wc.Command} chrome)",
                IconGlyph = wc.Glyph,
                AccentHex = wc.Accent,
                Kind = CommandItemKind.SystemCommand,
                ActionData = string.Empty
            });
        }
    }

    private static bool TryBuildWindowControlResults(string cmdTag, string searchTerm, List<CommandBarItem> results)
    {
        var match = Array.Find(WindowControlCommands,
            c => c.Command.Equals(cmdTag, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(match.Command)) return false;

        var windows = AppLock.Services.ServiceContainer.WindowEnumerator
            .EnumerateWindows(includeSelf: true, loadIcons: false);

        string compactQuery = searchTerm.Replace(" ", string.Empty);

        var filtered = windows
            .Where(w =>
            {
                if (string.IsNullOrEmpty(searchTerm)) return true;
                if (w.WindowTitle.Contains(searchTerm, StringComparison.OrdinalIgnoreCase) ||
                    w.ProcessName.Contains(searchTerm, StringComparison.OrdinalIgnoreCase))
                    return true;

                if (!string.IsNullOrEmpty(compactQuery))
                {
                    if (w.WindowTitle.Replace(" ", string.Empty).Contains(compactQuery, StringComparison.OrdinalIgnoreCase) ||
                        w.ProcessName.Replace(" ", string.Empty).Contains(compactQuery, StringComparison.OrdinalIgnoreCase))
                        return true;
                }

                return false;
            })
            .OrderByDescending(w => !string.IsNullOrEmpty(searchTerm) && w.ProcessName.Equals(searchTerm, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(w => !string.IsNullOrEmpty(searchTerm) && w.ProcessName.StartsWith(searchTerm, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(w => !string.IsNullOrEmpty(searchTerm) && w.WindowTitle.StartsWith(searchTerm, StringComparison.OrdinalIgnoreCase))
            .Take(10)
            .ToList();

        if (filtered.Count == 0)
        {
            results.Add(new CommandBarItem
            {
                Title = string.IsNullOrEmpty(searchTerm)
                    ? "No open windows found"
                    : $"No open window matching \"{searchTerm}\"",
                Subtitle = $"Try a window title or app name (e.g. {match.Command} chrome)",
                IconGlyph = match.Glyph,
                AccentHex = match.Accent,
                Kind = CommandItemKind.SystemCommand,
                ActionData = string.Empty
            });
            return true;
        }

        foreach (var w in filtered)
        {
            results.Add(new CommandBarItem
            {
                Title = $"{match.Verb}: {w.WindowTitle}",
                Subtitle = $"{w.ProcessName}  ·  Enter to {match.Verb.ToLowerInvariant()}",
                IconGlyph = match.Glyph,
                AccentHex = match.Accent,
                Kind = CommandItemKind.SystemCommand,
                ActionData = $"win:{match.Key}:{w.Handle}"
            });
        }

        return true;
    }

    public static void ExecuteWebSearch(string actionData)
    {
        if (string.IsNullOrWhiteSpace(actionData)) return;

        if (actionData.StartsWith("multi:", StringComparison.OrdinalIgnoreCase))
        {
            var entries = actionData[6..].Split("|||", StringSplitOptions.RemoveEmptyEntries);
            foreach (var entry in entries)
                ExecuteWebSearch(entry);
            return;
        }

        if (actionData.StartsWith("incognito:", StringComparison.OrdinalIgnoreCase))
        {
            string url = actionData[10..];
            LaunchIncognitoBrowser(url);
        }
        else
        {
            try
            {
                Process.Start(new ProcessStartInfo(actionData) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WindowIslandCommandService] Failed to launch web search: {ex.Message}");
            }
        }
    }

    public static void LaunchIncognitoBrowser(string url)
    {
        string[] browsers = ["msedge.exe", "chrome.exe", "brave.exe", "firefox.exe"];
        foreach (var b in browsers)
        {
            try
            {
                string flag = b.Contains("firefox") ? "-private-window" : (b.Contains("msedge") ? "-inprivate" : "-incognito");
                var psi = new ProcessStartInfo(b, $"{flag} \"{url}\"") { UseShellExecute = true };
                var p = Process.Start(psi);
                if (p != null) return;
            }
            catch { }
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private static bool IsIncognitoCommand(CustomSearchCommand c) =>
        c.IsIncognito || c.Command.Equals("@incognito", StringComparison.OrdinalIgnoreCase);

    private static bool IsBareIncognitoCommand(CustomSearchCommand c) =>
        c.Command.Equals("@incognito", StringComparison.OrdinalIgnoreCase);

    private static bool TryBuildMultiAtCommandResults(
        string query,
        IReadOnlyList<CustomSearchCommand> searches,
        List<CommandBarItem> results)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var leadingTags = new List<string>();
        int idx = 0;
        while (idx < tokens.Length && tokens[idx].StartsWith('@'))
        {
            leadingTags.Add(tokens[idx]);
            idx++;
        }

        if (leadingTags.Count < 2) return false;

        string searchTerm = idx < tokens.Length
            ? string.Join(" ", tokens.Skip(idx)).Trim()
            : string.Empty;

        // If user is still typing the last @tag (no search term yet and no exact match on last tag), show autocomplete suggestions
        string lastTag = leadingTags[^1];
        var lastExact = searches.FirstOrDefault(s => MatchesCommand(s, lastTag));
        if (lastExact == null && string.IsNullOrEmpty(searchTerm))
        {
            var prefixMatched = leadingTags
                .Take(leadingTags.Count - 1)
                .Select(t => searches.FirstOrDefault(s => MatchesCommand(s, t)))
                .Where(c => c != null)
                .Cast<CustomSearchCommand>()
                .Distinct()
                .ToList();

            if (prefixMatched.Count == 0) return false;

            string filter = lastTag.TrimStart('@');
            var candidates = searches.Where(s =>
                !prefixMatched.Contains(s) &&
                (string.IsNullOrEmpty(filter) ||
                 s.Command.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                 s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();

            foreach (var eng in candidates)
            {
                var combined = prefixMatched.Concat(new[] { eng }).ToList();
                results.Add(BuildCombinedCommandItem(combined, searchTerm));
            }
            return results.Count > 0;
        }

        var matched = leadingTags
            .Select(t => searches.FirstOrDefault(s => MatchesCommand(s, t)))
            .Where(c => c != null)
            .Cast<CustomSearchCommand>()
            .Distinct()
            .ToList();

        if (matched.Count < 2) return false;

        results.Add(BuildCombinedCommandItem(matched, searchTerm));
        return true;
    }

    private static CommandBarItem BuildCombinedCommandItem(IReadOnlyList<CustomSearchCommand> commands, string searchTerm)
    {
        bool isIncognito = commands.Any(IsIncognitoCommand);
        var targets = commands.Where(c => !IsBareIncognitoCommand(c)).ToList();
        if (targets.Count == 0) targets = commands.ToList();

        string cmdTags = string.Join(" ", commands.Select(c => c.Command));
        string incLabel = isIncognito ? " (Incognito)" : string.Empty;
        var primary = targets[0];

        if (targets.Count == 1)
        {
            string url = !string.IsNullOrEmpty(searchTerm) ? primary.BuildUrl(searchTerm) : primary.BaseUrl;
            return new CommandBarItem
            {
                Title = !string.IsNullOrEmpty(searchTerm)
                    ? $"Search {primary.Name}{incLabel}: \"{searchTerm}\""
                    : $"{cmdTags}  ·  Search {primary.Name}{incLabel}",
                Subtitle = !string.IsNullOrEmpty(searchTerm)
                    ? $"{url} (Enter to {(isIncognito ? "open in incognito" : "search")})"
                    : $"Type \"{cmdTags} <query>\" to search {primary.Name}",
                IconGlyph = primary.IconGlyph,
                AccentHex = primary.AccentHex,
                Kind = CommandItemKind.WebSearch,
                ActionData = isIncognito ? $"incognito:{url}" : url
            };
        }

        var urls = targets.Select(t =>
        {
            string u = !string.IsNullOrEmpty(searchTerm) ? t.BuildUrl(searchTerm) : t.BaseUrl;
            return (isIncognito || t.IsIncognito) ? $"incognito:{u}" : u;
        });

        string names = string.Join(" + ", targets.Select(t => t.Name));
        return new CommandBarItem
        {
            Title = !string.IsNullOrEmpty(searchTerm)
                ? $"Search {names}{incLabel}: \"{searchTerm}\""
                : $"{cmdTags}  ·  Search {names}{incLabel}",
            Subtitle = $"{targets.Count} commands: {string.Join(", ", targets.Select(t => t.Command))} (Enter to open all)",
            IconGlyph = primary.IconGlyph,
            AccentHex = primary.AccentHex,
            Kind = CommandItemKind.WebSearch,
            ActionData = "multi:" + string.Join("|||", urls)
        };
    }

    private static bool MatchesCommand(CustomSearchCommand c, string cmd)
    {
        string norm = CustomSearchCommand.NormalizeCommand(cmd);
        return string.Equals(c.Command, norm, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.Command.TrimStart('@'), norm.TrimStart('@'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryEvaluateMath(string expr, out string result)
    {
        result = string.Empty;
        if (string.IsNullOrWhiteSpace(expr)) return false;

        // Expression must contain at least one math operator or digit
        if (!Regex.IsMatch(expr, @"[0-9]") || !Regex.IsMatch(expr, @"[\+\-\*\/\%]|sqrt|abs", RegexOptions.IgnoreCase))
            return false;

        try
        {
            string clean = expr.Replace("x", "*").Replace("X", "*");
            // Handle square root e.g. sqrt(144)
            var sqrtMatch = Regex.Match(clean, @"sqrt\(([^)]+)\)", RegexOptions.IgnoreCase);
            if (sqrtMatch.Success && double.TryParse(sqrtMatch.Groups[1].Value, out double val))
            {
                clean = clean.Replace(sqrtMatch.Value, Math.Sqrt(val).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            object computed = _mathTable.Compute(clean, null);
            if (computed != null && double.TryParse(computed.ToString(), out double num) && !double.IsInfinity(num) && !double.IsNaN(num))
            {
                result = num % 1 == 0 ? num.ToString("F0") : num.ToString("G6");
                return true;
            }
        }
        catch { }

        return false;
    }

    private static void SetClipboard(string text)
    {
        try
        {
            var dp = new DataPackage();
            dp.SetText(text);
            Clipboard.SetContent(dp);
        }
        catch { }
    }
}
