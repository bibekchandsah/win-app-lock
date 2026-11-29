using System;
using System.Collections.Generic;
using System.Linq;

namespace AppLock.Models.PcChecker;

/// <summary>One entry of the PC Checker category rail.</summary>
public sealed class PcCategory
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;

    /// <summary>Segoe Fluent Icons glyph.</summary>
    public string Glyph { get; init; } = "\uE946";

    /// <summary>Provider ids that fill this category. Empty until the category's milestone lands.</summary>
    public string[] ProviderIds { get; init; } = Array.Empty<string>();

    /// <summary>True when part of this category can only be read with administrator rights.</summary>
    public bool RequiresAdmin { get; init; }

    public bool HasProviders => ProviderIds.Length > 0;
}

/// <summary>The category rail, in the order required by the spec (section 3.1).</summary>
public static class PcCategories
{
    public const string OverviewId = "overview";

    /// <summary>Rail entry that launches the interactive hardware tests instead of loading a section.</summary>
    public const string HardwareTestsId = "tests";

    public static IReadOnlyList<PcCategory> All { get; } = new List<PcCategory>
    {
        new() { Id = OverviewId, Title = "Overview", Glyph = "\uE8A9", ProviderIds = new[] { "os", "cpu", "memory", "gpu", "storage" } }, // ViewAll
        new() { Id = "os", Title = "Operating system", Glyph = "\uE770", ProviderIds = new[] { "os" } }, // System
        new() { Id = "firmware", Title = "Motherboard & firmware", Glyph = "\uE950", ProviderIds = new[] { "firmware" }, RequiresAdmin = true }, // Chip
        new() { Id = "cpu", Title = "Processor", Glyph = "\uEEA1", ProviderIds = new[] { "cpu" } }, // CPU
        new() { Id = "memory", Title = "Memory", Glyph = "\uEEA0", ProviderIds = new[] { "memory" } }, // RAM
        new() { Id = "storage", Title = "Storage", Glyph = "\uEDA2", ProviderIds = new[] { "storage", "storage.health" }, RequiresAdmin = true }, // HardDrive
        new() { Id = "graphics", Title = "Graphics", Glyph = "\uE964", ProviderIds = new[] { "gpu" } }, // Expansion card
        new() { Id = "displays", Title = "Displays", Glyph = "\uEE4D", ProviderIds = new[] { "display" } }, // DualScreen
        new() { Id = "audio", Title = "Audio", Glyph = "\uE767", ProviderIds = new[] { "audio" } }, // Volume
        new() { Id = "network", Title = "Network", Glyph = "\uE701", ProviderIds = new[] { "network" } }, // Wifi
        new() { Id = "battery", Title = "Battery & power", Glyph = "\uE83F", ProviderIds = new[] { "battery" } }, // Battery10
        new() { Id = "devices", Title = "Devices & peripherals", Glyph = "\uE772", ProviderIds = new[] { "devices" } }, // Devices
        new() { Id = "sensors", Title = "Sensors", Glyph = "\uE957", ProviderIds = new[] { "sensors" }, RequiresAdmin = true }, // Sensor
        new() { Id = "software", Title = "Software", Glyph = "\uECAA", ProviderIds = new[] { "software" } }, // AppIconDefault
        new() { Id = "security", Title = "Security", Glyph = "\uEA18", ProviderIds = new[] { "security" }, RequiresAdmin = true }, // Shield
        new() { Id = "performance", Title = "Performance (live)", Glyph = "\uEC4A", ProviderIds = new[] { "performance" } }, // SpeedHigh
        new() { Id = "stability", Title = "Stability & events", Glyph = "\uE7BA", ProviderIds = new[] { "stability" }, RequiresAdmin = true }, // Warning
        new() { Id = "health", Title = "Health check", Glyph = "\uE95E" }, // Health
        new() { Id = "tools", Title = "Tools", Glyph = "\uE90F" }, // Repair
        new() { Id = "compatibility", Title = "Compatibility", Glyph = "\uEA86" }, // Puzzle
        new() { Id = "reports", Title = "Reports & history", Glyph = "\uE9F9" }, // ReportDocument

        // Not a data category: selecting it opens the hardware tests page. Kept last in the rail.
        new() { Id = HardwareTestsId, Title = "Performance Test", Glyph = "\uE9D9" } // Diagnostic
    };

    public static PcCategory? ById(string id)
        => All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
}
