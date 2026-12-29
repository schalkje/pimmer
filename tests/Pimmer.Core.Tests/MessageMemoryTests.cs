using System.Text.Json;
using Pimmer.Core;
using Pimmer.Core.Services;
using Pimmer.Core.Storage;

namespace Pimmer.Core.Tests;

/// <summary>Justifications are remembered per item and per group, and never offered anywhere else.</summary>
public sealed class MessageMemoryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pimmer-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string DataFile => Path.Combine(_dir, "pimmer.json");

    private LocalStore Open() => new(_dir);

    private static PimItem Item(string key) => new()
    {
        Key = key, AccountId = "home-1", PrincipalId = "oid-1", Kind = PimKind.EntraRole, DisplayName = "Global Reader",
        ScopeId = "/", ScopeDisplay = "Directory", RoleDefinitionId = "r1", State = PimState.Eligible
    };

    private static HistoryEntry Entry(string key, string? justification, string action = "Activate", string result = "Succeeded") =>
        new(key, "home-1", "n", "s", PimKind.EntraRole, action, 60, justification, null, result, DateTimeOffset.UnixEpoch);

    private static string Prefill(LocalStore store, PimGroup? group, params string[] keys) =>
        MessageResolver.Resolve([.. keys.Select(Item)], group, store.Data);

    private static IReadOnlyList<string> Saved(LocalStore store, PimGroup? group, params string[] keys) =>
        MessageResolver.Saved([.. keys.Select(Item)], group, store.Data);

    [Fact]
    public void New_item_has_no_memory_while_others_have()
    {
        var store = Open();
        var group = store.AddGroup("g");
        store.RememberMessage("for a", "a", null, setAsDefault: true);
        store.RememberMessage("for group", null, group.Id, setAsDefault: false);

        Assert.Equal("", Prefill(store, null, "new"));
        Assert.Empty(Saved(store, null, "new"));
    }

    [Fact]
    public void Used_message_goes_to_the_top_of_its_own_item_only()
    {
        var store = Open();
        store.RememberMessage("other item", "b", null, setAsDefault: false);
        store.RememberMessage("first", "a", null, setAsDefault: false);
        store.RememberMessage("second", "a", null, setAsDefault: false);
        store.RememberMessage(" first ", "a", null, setAsDefault: false);

        var reloaded = Open();
        Assert.Equal(["first", "second"], Saved(reloaded, null, "a"));
        Assert.Equal(["other item"], Saved(reloaded, null, "b"));
    }

    [Fact]
    public void Prefill_is_the_default_else_the_last_message()
    {
        var store = Open();
        store.RememberMessage("default", "a", null, setAsDefault: true);
        store.RememberMessage("last", "a", null, setAsDefault: false);
        Assert.Equal("default", Prefill(store, null, "a"));
        Assert.Equal("default", MessageResolver.Default([Item("a")], null, store.Data));

        store.ClearItemDefault("a");
        Assert.Equal("last", Prefill(store, null, "a"));
        Assert.Equal(["last", "default"], Saved(store, null, "a"));
    }

    [Fact]
    public void Changed_message_is_saved_beside_the_original()
    {
        var store = Open();
        store.RememberMessage("work", "a", null, setAsDefault: false);
        store.RememberMessage("work, changed", "a", null, setAsDefault: false);

        Assert.Equal(["work, changed", "work"], Saved(store, null, "a"));
    }

    [Fact]
    public void Group_has_its_own_memory()
    {
        var store = Open();
        var group = store.AddGroup("g");
        store.AddToGroup(group.Id, ["a", "b"]);
        store.RememberMessage("for a", "a", null, setAsDefault: false);
        Assert.Equal("", Prefill(store, group, "a", "b"));
        Assert.Empty(Saved(store, group, "a", "b"));

        // A group with one eligible item is still a group activation.
        store.RememberMessage("for group", "a", group.Id, setAsDefault: false);

        Assert.Equal("for group", Prefill(store, group, "a", "b"));
        Assert.Equal(["for group"], Saved(store, group, "a", "b"));
        Assert.Equal(["for a"], Saved(store, null, "a"));
        Assert.Empty(Saved(store, null, "b"));

        store.SetGroupDefaults(group.Id, " group default ", 30);
        Assert.Equal("group default", Prefill(store, group, "a", "b"));
        Assert.Equal(["for group", "group default"], Saved(store, group, "a", "b"));
        Assert.Equal(30, group.DefaultDurationMinutes);

        store.SetGroupDefaults(group.Id, " ", null);
        Assert.Equal("for group", Prefill(store, group, "a", "b"));
    }

    [Fact]
    public void Multi_select_is_not_remembered()
    {
        var store = Open();
        store.RememberMessage("for a", "a", null, setAsDefault: true);
        store.RememberMessage("for both", null, null, setAsDefault: false);
        store.RecordActivation([Entry("a", "for both"), Entry("b", "for both")], 60);

        Assert.Equal("", Prefill(store, null, "a", "b"));
        Assert.Empty(Saved(store, null, "a", "b"));
        var reloaded = Open();
        Assert.Equal(["for a"], Saved(reloaded, null, "a"));
        Assert.Empty(Saved(reloaded, null, "b"));
        Assert.Empty(reloaded.Data.RecentJustifications);
        Assert.Equal(2, reloaded.Data.History.Count);
    }

    [Fact]
    public void Removed_message_is_gone_for_that_item_only()
    {
        var store = Open();
        var group = store.AddGroup("g");
        store.RememberMessage("older", "a", null, setAsDefault: false);
        store.RememberMessage("same", "a", null, setAsDefault: true);
        store.RememberMessage("same", "b", null, setAsDefault: true);
        store.RememberMessage("same", null, group.Id, setAsDefault: false);

        store.RemoveSavedMessage("same", "a", null);

        Assert.Equal("older", Prefill(store, null, "a"));
        Assert.Equal(["older"], Saved(store, null, "a"));
        Assert.Equal("same", Prefill(store, null, "b"));
        Assert.Equal("same", Prefill(store, group, "a", "b"));

        store.RemoveSavedMessage("older", "a", null);
        Assert.Equal("", Prefill(store, null, "a"));
    }

    [Fact]
    public void Removed_message_is_gone_for_that_group_only()
    {
        var store = Open();
        var group = store.AddGroup("g");
        store.RememberMessage("older", null, group.Id, setAsDefault: false);
        store.RememberMessage("same", null, group.Id, setAsDefault: false);
        store.SetGroupDefaults(group.Id, "same", null);
        store.RememberMessage("same", "a", null, setAsDefault: false);

        // The key of a group's only eligible item must not matter.
        store.RemoveSavedMessage("same", "a", group.Id);

        Assert.Equal("older", Prefill(store, group, "a"));
        Assert.Equal(["older"], Saved(store, group, "a"));
        Assert.Equal(["same"], Saved(store, null, "a"));
    }

    [Fact]
    public void Limit_drops_the_oldest_but_never_the_default()
    {
        var store = Open();
        store.RememberMessage("default", "a", null, setAsDefault: true);
        for (var i = 1; i <= LocalStore.MaxJustifications; i++) store.RememberMessage($"m{i}", "a", null, setAsDefault: false);

        var saved = Saved(store, null, "a");
        Assert.Equal(LocalStore.MaxJustifications, saved.Count);
        Assert.Equal($"m{LocalStore.MaxJustifications}", saved[0]);
        Assert.Equal("default", saved[^1]);
        Assert.DoesNotContain("m1", saved);
    }

    // As an earlier version wrote it: no Version and no Messages.
    private const string OldData = """
        {
          "Settings": { "TenantId": "contoso.com", "DefaultDurationMinutes": 90 },
          "Favorites": ["a"],
          "Groups": [
            { "Id": "g1", "Name": "Daily", "ItemKeys": ["a", "b"], "DefaultJustification": "group default", "LastJustification": "group last" },
            { "Id": "g2", "Name": "Empty", "ItemKeys": [] }
          ],
          "History": [
            { "ItemKey": "a", "AccountId": "h", "DisplayName": "n", "ScopeDisplay": "s", "Kind": "EntraRole", "Action": "Activate", "DurationMinutes": 60, "Justification": "newest", "Ticket": null, "Result": "Succeeded", "At": "2026-12-03T10:00:00+00:00" },
            { "ItemKey": "b", "AccountId": "h", "DisplayName": "n", "ScopeDisplay": "s", "Kind": "EntraRole", "Action": "Extend", "DurationMinutes": 60, "Justification": "only in history", "Ticket": null, "Result": "Succeeded", "At": "2026-12-02T11:00:00+00:00" },
            { "ItemKey": "a", "AccountId": "h", "DisplayName": "n", "ScopeDisplay": "s", "Kind": "EntraRole", "Action": "Deactivate", "DurationMinutes": 0, "Justification": null, "Ticket": null, "Result": "Succeeded", "At": "2026-12-02T10:00:00+00:00" },
            { "ItemKey": "a", "AccountId": "h", "DisplayName": "n", "ScopeDisplay": "s", "Kind": "EntraRole", "Action": "Activate", "DurationMinutes": 60, "Justification": "last", "Ticket": null, "Result": "Succeeded", "At": "2026-12-01T10:00:00+00:00" },
            { "ItemKey": "a", "AccountId": "h", "DisplayName": "n", "ScopeDisplay": "s", "Kind": "EntraRole", "Action": "Activate", "DurationMinutes": 60, "Justification": "newest", "Ticket": null, "Result": "Failed", "At": "2026-11-30T10:00:00+00:00" }
          ],
          "RecentJustifications": ["only app-wide", "last"],
          "ItemMessages": {
            "a": { "Last": "last", "Default": "default", "LastDurationMinutes": 120 },
            "c": { "Last": null, "Default": null, "LastDurationMinutes": 30 }
          },
          "LastDurationMinutes": 45
        }
        """;

    [Fact]
    public void Old_data_fills_the_list_of_each_item_and_group()
    {
        File.WriteAllText(DataFile, OldData);
        var store = Open();

        Assert.Equal(["last", "newest", "default"], Saved(store, null, "a"));
        Assert.Equal("default", Prefill(store, null, "a"));
        Assert.Equal(["only in history"], Saved(store, null, "b"));
        Assert.Equal("only in history", Prefill(store, null, "b"));
        Assert.Empty(Saved(store, null, "c"));
        Assert.Equal("", Prefill(store, null, "new"));
        Assert.Equal(["group last", "group default"], Saved(store, store.Data.Groups[0]));
        Assert.Empty(Saved(store, store.Data.Groups[1]));
        // Opening alone writes nothing.
        Assert.Equal(OldData, File.ReadAllText(DataFile));
    }

    [Fact]
    public void Old_data_is_converted_once_and_nothing_else_changes()
    {
        File.WriteAllText(DataFile, OldData);
        var before = JsonDocument.Parse(OldData).RootElement;
        Open().RemoveSavedMessage("newest", "a", null);

        var reloaded = Open();
        Assert.Equal(["last", "default"], Saved(reloaded, null, "a"));

        var after = JsonDocument.Parse(File.ReadAllText(DataFile)).RootElement;
        Assert.Equal(StoreData.CurrentVersion, after.GetProperty("Version").GetInt32());
        foreach (var name in new[] { "Favorites", "History", "RecentJustifications", "LastDurationMinutes" })
            Assert.True(JsonElement.DeepEquals(before.GetProperty(name), after.GetProperty(name)), name);
        Assert.Equal("contoso.com", reloaded.Data.Settings.TenantId);
        Assert.Equal(90, reloaded.Data.Settings.DefaultDurationMinutes);
        var group = reloaded.Data.Groups[0];
        Assert.Equal(("g1", "Daily", "group default", "group last"), (group.Id, group.Name, group.DefaultJustification, group.LastJustification));
        Assert.Equal(["a", "b"], group.ItemKeys);
        Assert.Equal(("last", "default", 120), (reloaded.Data.ItemMessages["a"].Last, reloaded.Data.ItemMessages["a"].Default, reloaded.Data.ItemMessages["a"].LastDurationMinutes));
        Assert.Equal(30, reloaded.Data.ItemMessages["c"].LastDurationMinutes);
    }
}
