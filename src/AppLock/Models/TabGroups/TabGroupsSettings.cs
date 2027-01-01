using System.Collections.Generic;

namespace AppLock.Models.TabGroups;

public enum TabVisibility { AlwaysVisible, ShowOnActive, HideWhenMaximized, AlwaysHide }
public enum TaskbarButtonMode { ShowAll, ShowActiveOnly, ShowCombined }
public enum CloseBehavior { ClosesGroup, ClosesWindowOnly }
public enum DragGroupMode { Always, ModifierKey, Off }
public enum DragDelay { Instant, ThirdSecond, OneSecond }
public enum MiddleClickTabAction { None, CloseTab }
public enum DockSide { Left, Right }
public enum NativeTabHandling { Replace, KeepBoth }
public enum CloseButtonMode { AlwaysShow, ActiveTabOnly, NeverShow, OnHover }

public sealed class TabGroupRule
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<string> AppIds { get; set; } = new();
    public bool AlwaysGroupTogether { get; set; }
    public bool NeverGroup { get; set; }
}

public sealed class SavedGroupMember
{
    public string ProcessPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public string TargetPath { get; set; } = string.Empty;
    public List<string> TargetUrls { get; set; } = new();
    public string CustomTitle { get; set; } = string.Empty;
    public string AccentColorId { get; set; } = string.Empty;
    public int TabOrder { get; set; }
}

public sealed class SavedGroup
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<SavedGroupMember> Members { get; set; } = new();
    public TabOrientation Orientation { get; set; } = TabOrientation.Horizontal;
}

public sealed class NamedTabColor
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Hex { get; set; } = "#0078D4";
}

/// <summary>
/// Persisted settings model for Tab Groups (Beta), matching tabgroups.md §9.
/// </summary>
public sealed class TabGroupsSettings
{
    public bool Enabled { get; set; }
    public bool FirstRunSeen { get; set; }
    public TabPlacement DefaultPlacement { get; set; } = TabPlacement.Above;
    public NativeTabHandling NativeTabs { get; set; } = NativeTabHandling.KeepBoth;
    public bool NativeTabsBlockListMigrated { get; set; }
    public bool UwpBlockListMigrated { get; set; }
    public bool DefaultBlockListInitialized { get; set; }
    public TabOrientation DefaultOrientation { get; set; } = TabOrientation.Horizontal;
    public TabVisibility Visibility { get; set; } = TabVisibility.AlwaysVisible;
    public bool BackgroundBar { get; set; } = true;
    public bool TallerTabs { get; set; }

    // Advanced tab settings
    public CloseButtonMode TabCloseButtons { get; set; } = CloseButtonMode.ActiveTabOnly;
    public bool HideSingleTab { get; set; }
    public bool ShowTabIcons { get; set; } = true;
    public bool VariableTabWidth { get; set; }
    public bool HideCaptionText { get; set; }
    public bool ShowPreviewOnHover { get; set; } = true;
    public bool ShowHoverBar { get; set; } = true;
    public bool ShowCloseAllButton { get; set; } = true;
    public bool HideMenuButton { get; set; }
    public bool SquareTabs { get; set; }
    public bool HideNewTabArrow { get; set; }
    public bool DisableTabAnimations { get; set; }
    public bool HideIntegratedUnderline { get; set; }
    public TaskbarButtonMode TaskbarButtons { get; set; } = TaskbarButtonMode.ShowAll;
    public int VerticalSidebarWidth { get; set; } = 240;
    public DockSide VerticalDockSide { get; set; } = DockSide.Left;
    public bool VerticalPinned { get; set; } = true;

    public CloseBehavior CloseBehavior { get; set; } = CloseBehavior.ClosesGroup;
    public DragGroupMode DragGroupMode { get; set; } = DragGroupMode.Always;
    public DragDelay DragDelayThreshold { get; set; } = DragDelay.ThirdSecond;
    public bool UseWholeWindowAsDropTarget { get; set; }
    public bool DragCancelWithModifier { get; set; } = true;
    public bool SameAppOnlyUnlessShift { get; set; }
    public bool ShiftOrRightMouseToMoveTabs { get; set; }
    public MiddleClickTabAction MiddleClickTab { get; set; } = MiddleClickTabAction.None;

    public string CycleHotkey { get; set; } = "Ctrl+Tab";
    public bool CycleHotkeyDefaultMigrated { get; set; }
    public string RenameTabHotkey { get; set; } = "Ctrl+Shift+F1";
    public bool CtrlTabSwitchesTabs { get; set; } = true;
    public List<string> CtrlNtOptInAppIds { get; set; } = new();

    public bool AutoGroupIdenticalWindows { get; set; }
    public bool GroupNewWindowsOnModifierKey { get; set; } = true;
    public List<string> BlockedAppIds { get; set; } = new();
    public List<string> AllowedAppIdsOnly { get; set; } = new();
    public bool AllowListModeEnabled { get; set; }
    public bool AllowBlankCatchAllRules { get; set; }
    public List<TabGroupRule> CustomRules { get; set; } = new();
    public List<SavedGroup> SavedGroups { get; set; } = new();
    public string? SelectedAccentColorId { get; set; }
    public List<NamedTabColor> AccentColors { get; set; } = new();
}
