using System.Collections.Generic;
using AppLock.Models.TabGroups;
using AppLock.Services.TabGroups;
using Xunit;

namespace AppLock.Tests.TabGroups;

public sealed class TabGroupsTests
{
    [Fact]
    public void RulesEngine_PrefillsDefaultBlockList_AllowsExplorerAndNotepad_AndBlocksUwp()
    {
        var settings = new TabGroupsSettings();
        TabGroupRulesEngine.EnsureDefaultBlockList(settings);

        Assert.Contains("AppLock", settings.BlockedAppIds);
        Assert.DoesNotContain("explorer", settings.BlockedAppIds);
        Assert.DoesNotContain("notepad", settings.BlockedAppIds);

        Assert.True(TabGroupRulesEngine.CanGroupWindow(settings, "explorer", "CabinetWClass", out _));
        Assert.True(TabGroupRulesEngine.CanGroupWindow(settings, "notepad", "Notepad", out _));
        Assert.False(TabGroupRulesEngine.CanGroupWindow(settings, "CalculatorApp", "ApplicationFrameWindow", out _));
        Assert.True(TabGroupRulesEngine.CanGroupWindow(settings, "mspaint", "MSPaintApp", out _));
    }

    [Fact]
    public void RulesEngine_AllowListMode_OnlyPermitsListedApps()
    {
        var settings = new TabGroupsSettings
        {
            AllowListModeEnabled = true,
            AllowedAppIdsOnly = new List<string> { "mspaint", "wordpad" }
        };

        Assert.True(TabGroupRulesEngine.CanGroupWindow(settings, "mspaint", "MSPaintApp", out _));
        Assert.False(TabGroupRulesEngine.CanGroupWindow(settings, "WINWORD", "OpusApp", out _));
    }

    [Fact]
    public void RulesEngine_BlankCatchAllRule_IgnoredUnlessExplicitlyEnabled()
    {
        var settings = new TabGroupsSettings();
        settings.CustomRules.Add(new TabGroupRule
        {
            Id = "blank",
            Name = "Catch all",
            AppIds = new List<string>(),
            AlwaysGroupTogether = true
        });

        Assert.False(TabGroupRulesEngine.ShouldGroupTogether(settings, "appA", "appB"));

        settings.AllowBlankCatchAllRules = true;
        Assert.True(TabGroupRulesEngine.ShouldGroupTogether(settings, "appA", "appB"));
    }

    [Fact]
    public void RulesEngine_NeverGroupRule_BlocksMatchingProcess()
    {
        var settings = new TabGroupsSettings();
        settings.CustomRules.Add(new TabGroupRule
        {
            Id = "never-game",
            Name = "No games",
            AppIds = new List<string> { "mygame" },
            NeverGroup = true
        });

        Assert.False(TabGroupRulesEngine.CanGroupWindow(settings, "mygame", "GameWnd", out string reason));
        Assert.Contains("No games", reason);
    }

    [Theory]
    [InlineData("Win+`", true, 0x0008u, 0xC0u)]
    [InlineData("Ctrl+Shift+F1", true, 0x0006u, 0x70u)]
    [InlineData("Alt+Tab", true, 0x0001u, 0x09u)]
    [InlineData("", false, 0u, 0u)]
    [InlineData("Ctrl+Shift", false, 0u, 0u)]
    public void HotkeyService_ParsesChordsCorrectly(string chord, bool expectedOk, uint expectedMods, uint expectedVk)
    {
        bool ok = TabGroupsHotkeyService.TryParseHotkey(chord, out uint mods, out uint vk, out _);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(expectedMods, mods);
            Assert.Equal(expectedVk, vk);
        }
    }
}
