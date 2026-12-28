using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppLock.Models;

namespace AppLock.Sync.Commands;

/// <summary>The three proof levels from spec 5.4. The number is what crosses the wire.</summary>
public enum SyncCommandTier
{
    SignedIn = 1,
    Proof = 2,
    StepUp = 3,
}

/// <summary>Result statuses the Realtime Database rules accept for <c>results</c> and <c>audit</c>.</summary>
public static class SyncCommandStatus
{
    public const string Ok = "ok";
    public const string Failed = "failed";
    public const string Rejected = "rejected";
    public const string Expired = "expired";
    public const string NeedsElevation = "needs_elevation";
    public const string NeedsLocalApproval = "needs_local_approval";
    public const string Cancelled = "cancelled";

    public static bool IsKnown(string? status) => status is
        Ok or Failed or Rejected or Expired or NeedsElevation or NeedsLocalApproval or Cancelled;
}

/// <summary>One group the PC owner can switch off or raise, shown as a row in the settings table.</summary>
public sealed record SyncCommandClass(
    string Id,
    string Label,
    string Description,
    SyncCommandTier ShippedTier);

/// <summary>
/// One accepted command type and the payload it insists on. <paramref name="PayloadTier"/> exists for the
/// two commands whose risky direction must cost more than their safe direction (unmute, unlock): it never
/// lowers the shipped tier, it only raises it for that payload.
/// </summary>
public sealed record SyncCommandDefinition(
    string Type,
    string ClassId,
    SyncCommandTier ShippedTier,
    string Label,
    Func<JsonElement, string?> ValidatePayload,
    Func<JsonElement, SyncCommandTier>? PayloadTier = null);

/// <summary>
/// The shipped catalogue (spec 9 and 10). Unknown types are rejected; the payload of every known type
/// is checked field by field here, never by building a shell command out of cloud data.
/// </summary>
public static class SyncCommandCatalog
{
    public const string PowerClass = "power";
    public const string DisplayClass = "display";
    public const string AudioClass = "audio";
    public const string RadiosClass = "radios";
    public const string ScheduleClass = "schedule";
    public const string KeyboardClass = "keyboard";
    public const string MicrophoneClass = "microphone";
    public const string CameraClass = "camera";
    public const string MixerClass = "mixer";
    public const string MediaClass = "media";
    public const string ClipboardClass = "clipboard";
    public const string ProtectedClass = "protected";
    public const string WebFilterClass = "webfilter";
    public const string BitLockerClass = "bitlocker";
    public const string WifiPasswordClass = "wifipasswords";
    public const string WindowsClass = "windows";
    public const string NotificationsClass = "notifications";

    private static readonly Regex s_clockPattern = new(
        "^([01][0-9]|2[0-3]):[0-5][0-9]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static readonly IReadOnlyList<SyncCommandClass> Classes = new[]
    {
        new SyncCommandClass(
            PowerClass, "Power",
            "Lock or unlock this PC, sleep it, restart or shut it down after a delay you can cancel, and switch battery saver. Remote unlock uses Face Unlock's saved sign-in and needs a step-up proof.",
            SyncCommandTier.SignedIn),
        new SyncCommandClass(
            DisplayClass, "Display", "Change the brightness of the monitor this PC is using.",
            SyncCommandTier.SignedIn),
        new SyncCommandClass(
            AudioClass, "Speaker volume", "Change the volume or the default speakers of this PC, or ring it on the internal speaker.",
            SyncCommandTier.SignedIn),
        new SyncCommandClass(
            RadiosClass, "Wi-Fi and Bluetooth",
            "Turn a radio on or off. Remote Wi-Fi off always comes back after a time limit.",
            SyncCommandTier.Proof),
        new SyncCommandClass(
            ScheduleClass, "Wi-Fi schedule",
            "Turn Wi-Fi off inside windows you set here. Evaluated on this PC, so it also runs offline.",
            SyncCommandTier.Proof),
        new SyncCommandClass(
            KeyboardClass, "Keyboard",
            "Disable the keyboard. The mouse, the on-screen keyboard and the recovery chord still work.",
            SyncCommandTier.Proof),
        new SyncCommandClass(
            MicrophoneClass, "Microphone",
            "Mute, lock or choose the default microphone. A locked microphone is muted again whenever it is unmuted.",
            SyncCommandTier.SignedIn),
        new SyncCommandClass(
            CameraClass, "Camera",
            "Change the image brightness of a camera that exposes it, or take one photo on request.",
            SyncCommandTier.SignedIn),
        new SyncCommandClass(
            MixerClass, "App volumes",
            "Change the volume or mute of one app in the volume mixer. App names are never uploaded in clear.",
            SyncCommandTier.SignedIn),
        new SyncCommandClass(
            MediaClass, "Media",
            "Play, pause, skip or go back in an app that is already playing. Track titles stay encrypted.",
            SyncCommandTier.SignedIn),
        new SyncCommandClass(
            ClipboardClass, "Clipboard",
            "Put text from the dashboard on this PC's clipboard. It replaces what was copied there.",
            SyncCommandTier.Proof),
        new SyncCommandClass(
            ProtectedClass, "Protected apps",
            "Protect another app or lock one again. Removing protection weakens this PC, so it costs a step-up proof.",
            SyncCommandTier.Proof),
        new SyncCommandClass(
            WebFilterClass, "Website lists",
            "Add a domain to the block list, or to the allow list. Removing a block weakens filtering, so it is a step-up.",
            SyncCommandTier.Proof),
        new SyncCommandClass(
            BitLockerClass, "BitLocker drives",
            "Lock a drive, or unlock one with its own password. Unlocking needs a step-up proof and administrator rights.",
            SyncCommandTier.Proof),
        new SyncCommandClass(
            WifiPasswordClass, "Saved Wi-Fi passwords",
            "Read one saved Wi-Fi password on request. It is only readable when enabled on the PC and is deleted after a minute.",
            SyncCommandTier.StepUp),
        new SyncCommandClass(
            WindowsClass, "App windows",
            "Bring an open app window to the front, maximize, minimize or close it. Window titles are never read.",
            SyncCommandTier.SignedIn),
        new SyncCommandClass(
            NotificationsClass, "Remote notifications DND",
            "Silence or allow Window Island notification cards triggered by remote commands.",
            SyncCommandTier.SignedIn),
    };

    public static readonly IReadOnlyList<SyncCommandDefinition> Commands = new[]
    {
        new SyncCommandDefinition("power.lock", PowerClass, SyncCommandTier.SignedIn, "Lock", NoPayload),
        new SyncCommandDefinition("power.unlock", PowerClass, SyncCommandTier.StepUp, "Unlock PC", NoPayload),
        new SyncCommandDefinition("power.sleep", PowerClass, SyncCommandTier.SignedIn, "Sleep", NoPayload),
        new SyncCommandDefinition("power.restart", PowerClass, SyncCommandTier.StepUp, "Restart", NoPayload),
        new SyncCommandDefinition("power.shutdown", PowerClass, SyncCommandTier.StepUp, "Shut down", NoPayload),
        new SyncCommandDefinition("power.cancel", PowerClass, SyncCommandTier.SignedIn, "Cancel restart",
            NoPayload),
        new SyncCommandDefinition("power.batterySaver.set", PowerClass, SyncCommandTier.SignedIn,
            "Battery saver", SwitchPayload("on")),
        new SyncCommandDefinition("display.brightness.set", DisplayClass, SyncCommandTier.SignedIn, "Brightness",
            Percent),
        new SyncCommandDefinition("display.blur.set", DisplayClass, SyncCommandTier.SignedIn, "Blur overlay",
            SwitchPayload("on")),
        new SyncCommandDefinition("audio.render.setVolume", AudioClass, SyncCommandTier.SignedIn, "Volume",
            Percent),
        new SyncCommandDefinition("audio.render.mute", AudioClass, SyncCommandTier.SignedIn,
            "Speaker mute", SwitchPayload("muted"), UnmuteTier("muted")),
        new SyncCommandDefinition("audio.render.setDefault", AudioClass, SyncCommandTier.Proof,
            "Default speakers", IdPayload("deviceId")),
        new SyncCommandDefinition("audio.ring", AudioClass, SyncCommandTier.Proof, "Ring PC", NoPayload),
        new SyncCommandDefinition("radio.wifi.set", RadiosClass, SyncCommandTier.Proof, "Wi-Fi",
            WifiSwitchPayload),
        new SyncCommandDefinition("radio.bluetooth.set", RadiosClass, SyncCommandTier.Proof, "Bluetooth",
            SwitchPayload("on")),
        new SyncCommandDefinition("schedule.wifi.set", ScheduleClass, SyncCommandTier.Proof, "Wi-Fi schedule",
            WifiSchedulePayload),
        new SyncCommandDefinition("input.keyboard.set", KeyboardClass, SyncCommandTier.Proof, "Keyboard",
            KeyboardPayload),
        new SyncCommandDefinition("audio.capture.mute", MicrophoneClass, SyncCommandTier.SignedIn,
            "Microphone mute", SwitchPayload("muted"), UnmuteTier("muted")),
        new SyncCommandDefinition("audio.capture.lock", MicrophoneClass, SyncCommandTier.SignedIn,
            "Microphone lock", SwitchPayload("locked"), UnmuteTier("locked")),
        new SyncCommandDefinition("audio.capture.setVolume", MicrophoneClass, SyncCommandTier.SignedIn,
            "Microphone volume", Percent),
        new SyncCommandDefinition("audio.capture.setDefault", MicrophoneClass, SyncCommandTier.Proof,
            "Default microphone", IdPayload("deviceId")),
        new SyncCommandDefinition("camera.brightness.set", CameraClass, SyncCommandTier.SignedIn,
            "Camera brightness", Percent),
        new SyncCommandDefinition("camera.capture", CameraClass, SyncCommandTier.StepUp, "Capture photo",
            NoPayload),
        new SyncCommandDefinition("audio.app.setVolume", MixerClass, SyncCommandTier.SignedIn,
            "App volume", MixerVolumePayload),
        new SyncCommandDefinition("audio.app.mute", MixerClass, SyncCommandTier.SignedIn, "App mute",
            MixerMutePayload, UnmuteTier("muted")),
        new SyncCommandDefinition("media.play", MediaClass, SyncCommandTier.SignedIn, "Play",
            SessionIdPayload("media.play")),
        new SyncCommandDefinition("media.pause", MediaClass, SyncCommandTier.SignedIn, "Pause",
            SessionIdPayload("media.pause")),
        new SyncCommandDefinition("media.next", MediaClass, SyncCommandTier.SignedIn, "Next track",
            SessionIdPayload("media.next")),
        new SyncCommandDefinition("media.prev", MediaClass, SyncCommandTier.SignedIn, "Previous track",
            SessionIdPayload("media.prev")),
        new SyncCommandDefinition("clipboard.set", ClipboardClass, SyncCommandTier.Proof, "Send text",
            ClipboardTextPayload),
        new SyncCommandDefinition("clipboard.items.set", ClipboardClass, SyncCommandTier.Proof,
            "Clipboard history size", ClipboardItemsPayload),
        new SyncCommandDefinition("protected.lock", ProtectedClass, SyncCommandTier.Proof, "Protect app",
            ProtectedIdPayload),
        new SyncCommandDefinition("protected.add", ProtectedClass, SyncCommandTier.Proof, "Add protected app",
            ProtectedAddPayload),
        new SyncCommandDefinition("protected.remove", ProtectedClass, SyncCommandTier.StepUp, "Unprotect app",
            ProtectedIdPayload),
        new SyncCommandDefinition("web.block.add", WebFilterClass, SyncCommandTier.Proof, "Block website",
            DomainPayload),
        new SyncCommandDefinition("web.block.remove", WebFilterClass, SyncCommandTier.StepUp, "Unblock website",
            DomainPayload),
        new SyncCommandDefinition("web.allow.add", WebFilterClass, SyncCommandTier.StepUp, "Always allow website",
            DomainPayload),
        new SyncCommandDefinition("web.allow.remove", WebFilterClass, SyncCommandTier.Proof, "Stop allowing website",
            DomainPayload),
        new SyncCommandDefinition("web.category.set", WebFilterClass, SyncCommandTier.StepUp,
            "Website category", WebCategoryPayload),
        new SyncCommandDefinition("bitlocker.lock", BitLockerClass, SyncCommandTier.Proof, "Lock drive",
            DriveLetterPayload),
        new SyncCommandDefinition("bitlocker.unlock", BitLockerClass, SyncCommandTier.StepUp, "Unlock drive",
            DriveUnlockPayload),
        new SyncCommandDefinition("wifi.password.get", WifiPasswordClass, SyncCommandTier.StepUp,
            "Read Wi-Fi password", WifiSsidPayload),
        new SyncCommandDefinition("window.focus", WindowsClass, SyncCommandTier.SignedIn, "Focus window",
            ProcessPayload),
        new SyncCommandDefinition("window.maximize", WindowsClass, SyncCommandTier.SignedIn, "Maximize window",
            ProcessPayload),
        new SyncCommandDefinition("window.minimize", WindowsClass, SyncCommandTier.SignedIn, "Minimize window",
            ProcessPayload),
        new SyncCommandDefinition("window.close", WindowsClass, SyncCommandTier.Proof, "Close window",
            ProcessPayload),
        new SyncCommandDefinition("remote.dnd.set", NotificationsClass, SyncCommandTier.SignedIn,
            "Remote notifications DND", SwitchPayload("enabled")),
    };

    private static readonly Dictionary<string, SyncCommandDefinition> s_byType =
        Commands.ToDictionary(command => command.Type, StringComparer.Ordinal);

    private static readonly Dictionary<string, SyncCommandClass> s_byClass =
        Classes.ToDictionary(item => item.Id, StringComparer.Ordinal);

    public static bool TryGet(string type, out SyncCommandDefinition? definition)
        => s_byType.TryGetValue(type, out definition);

    public static SyncCommandClass? GetClass(string classId)
        => s_byClass.TryGetValue(classId, out var item) ? item : null;

    public static string ClassLabel(string classId)
        => GetClass(classId)?.Label ?? classId;

    public static string Label(string type)
        => TryGet(type, out var definition) && definition is not null ? definition.Label : type;

    /// <summary>Fills in the shipped policy for any class a settings file does not mention yet.</summary>
    public static void EnsureDefaults(SyncSettings settings)
    {
        foreach (var item in Classes)
        {
            if (settings.Classes.ContainsKey(item.Id)) continue;

            settings.Classes[item.Id] = new CommandClassPolicy
            {
                Enabled = true,
                MinTier = (int)item.ShippedTier,
            };
        }
    }

    /// <summary>A class is allowed unless the owner turned it off.</summary>
    /// <summary>A protected-app id, which is the rule's Guid in "N" form.</summary>
    private static string? ProtectedIdPayload(JsonElement payload)
    {
        if (!payload.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
        {
            return "The app id is missing.";
        }

        var value = id.GetString() ?? string.Empty;

        return value.Length == 32 && Guid.TryParseExact(value, "N", out _)
            ? null
            : "The app id is not a protected-app id.";
    }

    /// <summary>A new protected app: a name, and optionally the process name to match.</summary>
    private static string? ProtectedAddPayload(JsonElement payload)
    {
        if (!payload.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
        {
            return "The app name is missing.";
        }

        var value = (name.GetString() ?? string.Empty).Trim();

        if (value.Length == 0) return "The app name is empty.";
        if (value.Length > 120) return "The app name is longer than 120 characters.";

        if (payload.TryGetProperty("process", out var process) && process.ValueKind == JsonValueKind.String)
        {
            var exe = (process.GetString() ?? string.Empty).Trim();

            if (exe.Length > 400) return "The process name is longer than 400 characters.";
        }

        return null;
    }

    /// <summary>A drive letter such as "D:" or "D".</summary>
    private static string? DriveLetterPayload(JsonElement payload)
    {
        if (!payload.TryGetProperty("letter", out var letter) || letter.ValueKind != JsonValueKind.String)
        {
            return "The drive letter is missing.";
        }

        var value = (letter.GetString() ?? string.Empty).Trim().TrimEnd(':').ToUpperInvariant();

        return value.Length == 1 && value[0] is >= 'A' and <= 'Z'
            ? null
            : "That is not a drive letter.";
    }

    /// <summary>A drive letter plus the drive password sealed under the data key.</summary>
    private static string? DriveUnlockPayload(JsonElement payload)
    {
        var letterError = DriveLetterPayload(payload);
        if (letterError is not null) return letterError;

        if (!payload.TryGetProperty("passwordEnc", out var node) || node.ValueKind != JsonValueKind.Object)
        {
            return "The drive password is missing.";
        }

        if (!node.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var v) || v != 1)
        {
            return "The drive password envelope has an unknown version.";
        }

        if (!node.TryGetProperty("n", out var nonce) || nonce.ValueKind != JsonValueKind.String ||
            (nonce.GetString() ?? string.Empty).Length != 16)
        {
            return "The drive password envelope has no nonce.";
        }

        if (!node.TryGetProperty("c", out var cipher) || cipher.ValueKind != JsonValueKind.String ||
            (cipher.GetString() ?? string.Empty).Length is 0 or > 8192)
        {
            return "The drive password envelope has no payload.";
        }

        return null;
    }

    /// <summary>A saved Wi-Fi profile name.</summary>
    private static string? WifiSsidPayload(JsonElement payload)
    {
        if (!payload.TryGetProperty("ssid", out var ssid) || ssid.ValueKind != JsonValueKind.String)
        {
            return "The network name is missing.";
        }

        var value = (ssid.GetString() ?? string.Empty).Trim();

        return value.Length is > 0 and <= 32 ? null : "The network name length is not valid.";
    }

    /// <summary>A web filter category and the switch state to store.</summary>
    private static string? WebCategoryPayload(JsonElement payload)
    {
        if (!payload.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
        {
            return "The category id is missing.";
        }

        var value = (id.GetString() ?? string.Empty).Trim();

        if (value.Length is < 2 or > 40) return "The category id length is not valid.";
        if (!value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_' || ch == '-'))
        {
            return "The category id has characters this PC does not accept.";
        }

        if (!payload.TryGetProperty("on", out var on) ||
            on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return "The category switch is missing.";
        }

        return null;
    }

    /// <summary>A single domain for the allow or block list.</summary>
    private static string? DomainPayload(JsonElement payload)
    {
        if (!payload.TryGetProperty("domain", out var domain) || domain.ValueKind != JsonValueKind.String)
        {
            return "The domain is missing.";
        }

        var value = (domain.GetString() ?? string.Empty).Trim().ToLowerInvariant();

        if (value.Length is < 3 or > 253) return "The domain length is not valid.";
        if (value.Contains(' ') || value.Contains('/') || value.Contains(':')) return "The domain is not a host name.";
        if (!value.Contains('.')) return "The domain needs a dot, for example example.com.";

        return null;
    }

    /// <summary>A process name from the running-apps mirror, never a window title.</summary>
    private static string? ProcessPayload(JsonElement payload)
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, "process") is { } unknown) return unknown;

        if (!payload.TryGetProperty("process", out var value) || value.ValueKind != JsonValueKind.String)
        {
            return "The process name is missing.";
        }

        var process = (value.GetString() ?? string.Empty).Trim();

        if (process.Length is 0 or > 120) return "The process name must be 1 to 120 characters.";

        return process.IndexOfAny(new[] { '/', '\\', ':', '*' }) >= 0
            ? "The process name has characters this PC does not accept."
            : null;
    }

    /// <summary>The clipboard history size kept on this PC and on the web.</summary>
    private static string? ClipboardItemsPayload(JsonElement payload)
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, "count") is { } unknown) return unknown;

        if (!payload.TryGetProperty("count", out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var count))
        {
            return "The item count is missing or not a whole number.";
        }

        return count is < 1 or > 200 ? "The item count must be between 1 and 200." : null;
    }

    /// <summary>Clipboard text: non-empty and inside the 64 KB cap from spec feature 21.</summary>
    private static string? ClipboardTextPayload(JsonElement payload)
    {
        if (!payload.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
        {
            return "The text to copy is missing.";
        }

        var value = text.GetString() ?? string.Empty;

        if (value.Trim().Length == 0) return "The text to copy is empty.";

        if (System.Text.Encoding.UTF8.GetByteCount(value) > 65_536)
        {
            return "The text is larger than 64 KB.";
        }

        return null;
    }

    public static bool IsClassEnabled(SyncSettings settings, string classId)
        => !settings.Classes.TryGetValue(classId, out var policy) || policy.Enabled;

    /// <summary>
    /// The tier this PC actually requires. The owner may raise it; a stale or hand-edited settings
    /// file can never lower it below the shipped minimum, and a command's risky direction can raise it
    /// further for that one payload.
    /// </summary>
    public static int EffectiveTier(
        SyncSettings settings,
        SyncCommandDefinition definition,
        JsonElement? payload = null)
    {
        var shipped = Math.Clamp((int)definition.ShippedTier, 1, 3);

        if (payload is { } body && definition.PayloadTier is { } payloadTier)
        {
            shipped = Math.Clamp(Math.Max(shipped, (int)payloadTier(body)), shipped, 3);
        }

        if (!settings.Classes.TryGetValue(definition.ClassId, out var policy)) return shipped;

        return Math.Clamp(Math.Max(shipped, policy.MinTier), shipped, 3);
    }

    // ---------------------------------------------------------------- payload schemas

    private static bool TryObject(JsonElement payload, out List<JsonProperty> properties)
    {
        properties = new List<JsonProperty>();

        if (payload.ValueKind != JsonValueKind.Object) return false;

        properties.AddRange(payload.EnumerateObject());
        return true;
    }

    private static string? CheckUnknown(IEnumerable<JsonProperty> properties, params string[] allowed)
        => properties.Any(property => !allowed.Contains(property.Name, StringComparer.Ordinal))
            ? "The payload has a field this command does not take."
            : null;

    /// <summary>
    /// Looks a field up without touching a default <c>JsonProperty</c>: reading <c>Name</c> from one throws,
    /// which is exactly what an optional field that is absent would produce.
    /// </summary>
    private static bool TryFind(List<JsonProperty> properties, string name, out JsonElement value)
    {
        foreach (var property in properties)
        {
            if (!string.Equals(property.Name, name, StringComparison.Ordinal)) continue;

            value = property.Value;
            return true;
        }

        value = default;
        return false;
    }

    private static string? BoolField(List<JsonProperty> properties, string name)
    {
        if (!TryFind(properties, name, out var value)) return $"The payload must have {name}.";

        return value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? null
            : $"{name} must be true or false.";
    }

    private static string? WholeField(List<JsonProperty> properties, string name, int min, int max)
    {
        // Optional: absent is always fine.
        if (!TryFind(properties, name, out var value)) return null;

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            return $"{name} must be a whole number.";
        }

        return number < min || number > max ? $"{name} must be between {min} and {max}." : null;
    }

    private static string? NoPayload(JsonElement payload)
    {
        if (payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (payload.ValueKind != JsonValueKind.Object) return "This command takes no payload.";

        return payload.EnumerateObject().Any() ? "This command takes no payload." : null;
    }

    /// <summary>A whole percentage 0–100 and nothing else.</summary>
    private static string? Percent(JsonElement payload)
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object with a value.";

        if (properties.Count != 1 || !string.Equals(properties[0].Name, "value", StringComparison.Ordinal))
        {
            return "The payload must have exactly one field: value.";
        }

        var value = properties[0].Value;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number is < 0 or > 100)
        {
            return "value must be a whole number from 0 to 100.";
        }

        return null;
    }

    /// <summary>Exactly one boolean field, e.g. <c>{ "on": true }</c>.</summary>
    private static Func<JsonElement, string?> SwitchPayload(string field) => payload =>
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, field) is { } unknown) return unknown;

        return BoolField(properties, field);
    };

    /// <summary><c>{ "on": bool, "restoreMinutes": 1–720 optional }</c>.</summary>
    private static string? WifiSwitchPayload(JsonElement payload)
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, "on", "restoreMinutes") is { } unknown) return unknown;

        return BoolField(properties, "on") ?? WholeField(properties, "restoreMinutes", 1, 720);
    }

    /// <summary><c>{ "enabled": bool, "autoEnableMinutes": 1–1440 optional }</c>.</summary>
    private static string? KeyboardPayload(JsonElement payload)
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, "enabled", "autoEnableMinutes") is { } unknown) return unknown;

        return BoolField(properties, "enabled") ?? WholeField(properties, "autoEnableMinutes", 1, 1440);
    }

    /// <summary><c>{ "deviceId": "…" }</c>; the PC matches the endpoint id or its friendly name.</summary>
    private static Func<JsonElement, string?> IdPayload(string field) => payload =>
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, field) is { } unknown) return unknown;

        if (!payload.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return $"The payload must have a {field}.";
        }

        var id = value.GetString() ?? string.Empty;
        return id.Length is 0 or > 200 ? $"{field} must be 1 to 200 characters." : null;
    };

    /// <summary><c>{ "sessionId": "…" }</c> for one open media session.</summary>
    private static Func<JsonElement, string?> SessionIdPayload(string type) => payload =>
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, "sessionId") is { } unknown) return unknown;

        if (!payload.TryGetProperty("sessionId", out var value) || value.ValueKind != JsonValueKind.String)
        {
            return $"{type} needs the id of a media session.";
        }

        var id = value.GetString() ?? string.Empty;
        return id.Length is 0 or > 200 ? "sessionId must be 1 to 200 characters." : null;
    };

    /// <summary><c>{ "id": app session id, "value": 0–100 }</c>.</summary>
    private static string? MixerVolumePayload(JsonElement payload)
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, "id", "value") is { } unknown) return unknown;

        return SessionId(properties) ?? (TryFind(properties, "value", out _)
            ? WholeField(properties, "value", 0, 100)
            : "The payload must have value.");
    }

    /// <summary><c>{ "id": app session id, "muted": bool }</c>.</summary>
    private static string? MixerMutePayload(JsonElement payload)
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, "id", "muted") is { } unknown) return unknown;

        return SessionId(properties) ?? BoolField(properties, "muted");
    }

    private static string? SessionId(List<JsonProperty> properties)
    {
        if (!TryFind(properties, "id", out var value) || value.ValueKind != JsonValueKind.String)
        {
            return "The payload must have the app's session id.";
        }

        var id = value.GetString() ?? string.Empty;
        return id.Length is 0 or > 400 ? "The app session id is not valid." : null;
    }

    /// <summary><c>{ "blocks": [ { days: [7 bools], offTime: "23:00", onTime: "07:00" } ] }</c>.</summary>
    private static string? WifiSchedulePayload(JsonElement payload)
    {
        if (!TryObject(payload, out var properties)) return "The payload must be an object.";

        if (CheckUnknown(properties, "blocks") is { } unknown) return unknown;

        if (!payload.TryGetProperty("blocks", out var blocks) || blocks.ValueKind != JsonValueKind.Array)
        {
            return "The payload must have a blocks array.";
        }

        if (blocks.GetArrayLength() > 12) return "A schedule may hold at most twelve windows.";

        foreach (var block in blocks.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object) return "Each window must be an object.";

            if (!block.TryGetProperty("days", out var days) || days.ValueKind != JsonValueKind.Array ||
                days.GetArrayLength() != 7)
            {
                return "Each window needs seven day flags, Monday first.";
            }

            foreach (var day in days.EnumerateArray())
            {
                if (day.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return "Day flags must be true or false.";
                }
            }

            if (!IsClock(block, "offTime")) return "offTime must be a local time like 23:00.";
            if (!IsClock(block, "onTime")) return "onTime must be a local time like 07:00.";
        }

        return null;
    }

    private static bool IsClock(JsonElement block, string name)
        => block.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
           s_clockPattern.IsMatch(value.GetString() ?? string.Empty);

    /// <summary>
    /// Unmuting or unlocking is the risky direction: the containing class may require a proof, and this
    /// raises that one payload to tier 2 even when the class itself is tier 1.
    /// </summary>
    private static Func<JsonElement, SyncCommandTier> UnmuteTier(string field) => payload =>
    {
        if (payload.ValueKind != JsonValueKind.Object) return SyncCommandTier.SignedIn;
        if (!payload.TryGetProperty(field, out var value)) return SyncCommandTier.SignedIn;

        return value.ValueKind == JsonValueKind.False ? SyncCommandTier.Proof : SyncCommandTier.SignedIn;
    };
}
