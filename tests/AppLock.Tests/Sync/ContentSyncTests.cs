using System;
using System.Collections.Generic;
using AppLock.Sync.Content;
using Xunit;

namespace AppLock.Tests.Sync;

public sealed class ContentSyncTests
{
    private const string Device = "aaaa1111bbbb2222cccc3333dddd4444";
    private const string OtherDevice = "99998888777766665555444433332222";
    private static readonly long Now = 1_790_000_000_000;

    private static LocalContentState Local(long updatedAt, int rev = 1, bool deleted = false, string hash = "h") =>
        new("note-1", updatedAt, rev, Device, deleted, hash);

    private static ContentEntry Remote(long updatedAt, string device = OtherDevice, int rev = 1, bool deleted = false) =>
        new("note-1", updatedAt, rev, device, deleted, "{\"title\":\"a\",\"content\":\"b\"}");

    [Fact]
    public void A_new_local_item_is_pushed_and_a_new_remote_item_is_pulled()
    {
        Assert.Equal(ContentDecision.Push, ContentMerge.Decide(Local(Now), null, Device, Now));
        Assert.Equal(ContentDecision.Pull, ContentMerge.Decide(null, Remote(Now), Device, Now));
        Assert.Equal(ContentDecision.Ignore, ContentMerge.Decide(null, null, Device, Now));
    }

    [Fact]
    public void The_newer_stamp_wins_in_both_directions()
    {
        var later = Now + ContentMerge.ConflictWindowMs + 60_000;

        Assert.Equal(ContentDecision.Pull, ContentMerge.Decide(Local(Now), Remote(later), Device, later));
        Assert.Equal(ContentDecision.Push, ContentMerge.Decide(Local(later), Remote(Now), Device, later));
    }

    [Fact]
    public void An_echo_of_this_devices_own_write_is_ignored()
    {
        var local = Local(Now);

        Assert.Equal(ContentDecision.Ignore, ContentMerge.Decide(local, Remote(Now, Device), Device, Now));
    }

    [Fact]
    public void Two_live_edits_within_a_minute_keep_both()
    {
        var decision = ContentMerge.Decide(Local(Now), Remote(Now + 30_000), Device, Now);
        Assert.Equal(ContentDecision.PullAndKeepConflict, decision);
    }

    [Fact]
    public void An_older_edit_outside_the_window_is_simply_overwritten()
    {
        var local = Local(Now);
        var remote = Remote(Now + ContentMerge.ConflictWindowMs + 1);

        Assert.Equal(ContentDecision.Pull, ContentMerge.Decide(local, remote, Device, Now));
    }

    [Fact]
    public void A_delete_never_produces_a_conflict_copy()
    {
        Assert.Equal(ContentDecision.Pull, ContentMerge.Decide(Local(Now), Remote(Now + 1_000, deleted: true), Device, Now));
        Assert.Equal(ContentDecision.Push, ContentMerge.Decide(Local(Now + 1_000, deleted: true), Remote(Now), Device, Now));
    }

    [Fact]
    public void Equal_stamps_are_settled_by_revision_then_device()
    {
        Assert.Equal(ContentDecision.Pull, ContentMerge.Decide(Local(Now, rev: 1), Remote(Now, rev: 2), Device, Now));
        Assert.Equal(ContentDecision.Push, ContentMerge.Decide(Local(Now, rev: 2), Remote(Now, rev: 1), Device, Now));
        Assert.Equal(ContentDecision.Ignore, ContentMerge.Decide(Local(Now), Remote(Now, Device), Device, Now));
    }

    [Fact]
    public void A_tombstone_is_dropped_after_thirty_days()
    {
        var old = Now - (long)ContentLimits.TombstoneLifetime.TotalMilliseconds - 1;

        Assert.Equal(ContentDecision.Ignore, ContentMerge.Decide(Local(old, deleted: true), null, Device, Now));
        Assert.Equal(ContentDecision.Ignore, ContentMerge.Decide(null, Remote(old, deleted: true), Device, Now));
    }

    [Fact]
    public void A_conflict_title_names_the_losing_device_and_time()
    {
        var title = ContentMerge.ConflictTitle("Shopping", OtherDevice, Now);

        Assert.StartsWith("Shopping (conflict 999988, ", title);
        Assert.EndsWith(")", title);
        Assert.Contains("(conflict", ContentMerge.ConflictTitle(string.Empty, OtherDevice, Now));
    }

    [Fact]
    public void Hashing_is_stable_and_changes_with_content()
    {
        Assert.Equal(ContentMerge.Hash("{\"a\":1}"), ContentMerge.Hash("{\"a\":1}"));
        Assert.NotEqual(ContentMerge.Hash("{\"a\":1}"), ContentMerge.Hash("{\"a\":2}"));
        Assert.Equal(32, ContentMerge.Hash(null).Length);
    }

    [Fact]
    public void Clipboard_selection_respects_pause_sensitivity_exclusions_and_ttl()
    {
        var now = Now;
        var options = new ClipboardSyncOptions(false, 2, 7, true, new[] { @"C:\Tools\KeePass.exe" });

        var candidates = new List<ClipboardCandidate>
        {
            new("1", "fresh", "chrome.exe", false, false, now - 1_000, null),
            new("2", "secret", "KeePass.exe", false, false, now - 2_000, null),
            new("3", "flagged", "chrome.exe", true, false, now - 3_000, null),
            new("4", "old", "chrome.exe", false, false, now - (long)TimeSpan.FromDays(8).TotalMilliseconds, null),
            new("5", "also fresh", "notepad.exe", false, false, now - 4_000, null),
            new("6", "third", "code.exe", false, false, now - 5_000, null),
        };

        var selected = ClipboardSyncPolicy.Select(candidates, options, now);

        Assert.Equal(new[] { "1", "5" }, new[] { selected[0].Id, selected[1].Id });
        Assert.Empty(ClipboardSyncPolicy.Select(candidates, options with { Paused = true }, now));
    }

    [Fact]
    public void Clipboard_rows_with_no_text_or_past_expiry_are_skipped()
    {
        var options = ClipboardSyncOptions.Default;
        var now = Now;

        Assert.False(ClipboardSyncPolicy.ShouldSync(new("1", null, "a.exe", false, false, now, null), options, now));
        Assert.False(ClipboardSyncPolicy.ShouldSync(new("2", "", "a.exe", false, false, now, null), options, now));
        Assert.False(ClipboardSyncPolicy.ShouldSync(new("3", "x", "a.exe", false, false, now, now - 1), options, now));
        Assert.True(ClipboardSyncPolicy.ShouldSync(new("4", "x", "a.exe", false, false, now, null), options, now));
    }

    [Fact]
    public void Remote_clipboard_items_past_the_ttl_are_named_for_deletion()
    {
        var remote = new List<(string Id, long CreatedAtMs)>
        {
            ("1", Now - 1_000),
            ("2", Now - (long)TimeSpan.FromDays(9).TotalMilliseconds),
        };

        var expired = ClipboardSyncPolicy.ExpiredRemoteIds(remote, ClipboardSyncOptions.Default, Now);

        Assert.Equal(new[] { "2" }, expired);
    }
}
