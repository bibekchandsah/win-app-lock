using System;
using System.Collections.Generic;
using AppLock.Models.Vault;
using AppLock.Services.Vault;
using Xunit;

namespace AppLock.Tests.Vault.Notes;

public class NotesSearchServiceTests
{
    [Fact]
    public void Search_MatchesTitleBodyAndTags_CaseInsensitively()
    {
        var search = new NotesSearchService();
        var now = DateTime.UtcNow;

        var n1 = new NoteIndexEntry { Id = Guid.NewGuid(), Title = "Server Config", Tags = new() { "DevOps" }, UpdatedAtUtc = now };
        var n2 = new NoteIndexEntry { Id = Guid.NewGuid(), Title = "Grocery List", Tags = new() { "home" }, UpdatedAtUtc = now };
        var n3 = new NoteIndexEntry { Id = Guid.NewGuid(), Title = "Diary", Tags = new() { "personal" }, UpdatedAtUtc = now };

        search.SetCachedBody(n1.Id, "nginx reverse proxy");
        search.SetCachedBody(n2.Id, "milk, eggs, bread");
        search.SetCachedBody(n3.Id, "Remember to rotate API token");

        var all = new[] { n1, n2, n3 };

        Assert.Single(search.Search(all, "server"));
        Assert.Single(search.Search(all, "devops"));
        Assert.Single(search.Search(all, "api token"));
        Assert.Empty(search.Search(all, "nonexistent"));
    }

    [Fact]
    public void Search_CombinesWithTagAndArchivedFilters()
    {
        var search = new NotesSearchService();
        var now = DateTime.UtcNow;

        var active = new NoteIndexEntry { Id = Guid.NewGuid(), Title = "Work Note", Tags = new() { "work" }, UpdatedAtUtc = now };
        var archived = new NoteIndexEntry { Id = Guid.NewGuid(), Title = "Old Work Note", Tags = new() { "work" }, IsArchived = true, UpdatedAtUtc = now };
        var all = new[] { active, archived };

        var tagOnly = search.Search(all, "work", filter: "tag", selectedTag: "WORK");
        Assert.Single(tagOnly);
        Assert.Equal(active.Id, tagOnly[0].Id);

        var archivedOnly = search.Search(all, "work", filter: "archived");
        Assert.Single(archivedOnly);
        Assert.Equal(archived.Id, archivedOnly[0].Id);
    }

    [Fact]
    public void Clear_WipesAllCachedBodiesFromMemory()
    {
        var search = new NotesSearchService();
        var id = Guid.NewGuid();
        search.SetCachedBody(id, "top secret");

        Assert.True(search.TryGetCachedBody(id, out _));
        search.Clear();
        Assert.False(search.TryGetCachedBody(id, out _));
    }

    [Fact]
    public void Search_RecentFilterUses7DayWindow()
    {
        var search = new NotesSearchService();
        var now = new DateTime(2026, 12, 30, 0, 0, 0, DateTimeKind.Utc);
        var fresh = new NoteIndexEntry { Id = Guid.NewGuid(), Title = "Fresh", UpdatedAtUtc = now.AddDays(-2) };
        var stale = new NoteIndexEntry { Id = Guid.NewGuid(), Title = "Stale", UpdatedAtUtc = now.AddDays(-10) };

        var result = search.Search(new[] { fresh, stale }, null, filter: "recent", utcNow: now);
        Assert.Single(result);
        Assert.Equal(fresh.Id, result[0].Id);
    }
}
