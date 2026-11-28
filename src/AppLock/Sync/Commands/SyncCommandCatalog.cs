using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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

/// <summary>One accepted command type and the payload it insists on.</summary>
public sealed record SyncCommandDefinition(
    string Type,
    string ClassId,
    SyncCommandTier ShippedTier,
    string Label,
    Func<JsonElement, string?> ValidatePayload);

/// <summary>
/// The shipped catalogue (spec 9 and 10). Unknown types are rejected; the payload of every known type
/// is checked field by field here, never by building a shell command out of cloud data.
/// </summary>
public static class SyncCommandCatalog
{
    public const string PowerClass = "power";
    public const string DisplayClass = "display";
    public const string AudioClass = "audio";

    public static readonly IReadOnlyList<SyncCommandClass> Classes = new[]
    {
        new SyncCommandClass(
            PowerClass, "Power", "Lock the Windows session or put this PC to sleep.", SyncCommandTier.SignedIn),
        new SyncCommandClass(
            DisplayClass, "Display", "Change the brightness of the monitor this PC is using.", SyncCommandTier.SignedIn),
        new SyncCommandClass(
            AudioClass, "Speaker volume", "Change the volume of the default speakers.", SyncCommandTier.SignedIn),
    };

    public static readonly IReadOnlyList<SyncCommandDefinition> Commands = new[]
    {
        new SyncCommandDefinition("power.lock", PowerClass, SyncCommandTier.SignedIn, "Lock", NoPayload),
        new SyncCommandDefinition("power.sleep", PowerClass, SyncCommandTier.SignedIn, "Sleep", NoPayload),
        new SyncCommandDefinition("display.brightness.set", DisplayClass, SyncCommandTier.SignedIn, "Brightness", Percent),
        new SyncCommandDefinition("audio.render.setVolume", AudioClass, SyncCommandTier.SignedIn, "Volume", Percent),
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
    public static bool IsClassEnabled(SyncSettings settings, string classId)
        => !settings.Classes.TryGetValue(classId, out var policy) || policy.Enabled;

    /// <summary>
    /// The tier this PC actually requires. The owner may raise it; a stale or hand-edited settings
    /// file can never lower it below the shipped minimum.
    /// </summary>
    public static int EffectiveTier(SyncSettings settings, SyncCommandDefinition definition)
    {
        var shipped = Math.Clamp((int)definition.ShippedTier, 1, 3);
        if (!settings.Classes.TryGetValue(definition.ClassId, out var policy)) return shipped;

        return Math.Clamp(Math.Max(shipped, policy.MinTier), shipped, 3);
    }

    // ---------------------------------------------------------------- payload schemas

    private static string? NoPayload(JsonElement payload)
    {
        if (payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (payload.ValueKind != JsonValueKind.Object) return "This command takes no payload.";

        return payload.EnumerateObject().Any() ? "This command takes no payload." : null;
    }

    /// <summary>A whole percentage 0–100 and nothing else.</summary>
    private static string? Percent(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return "The payload must be an object with a value.";

        var properties = payload.EnumerateObject().ToList();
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
}
