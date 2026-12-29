using Pimmer.Core.Storage;

namespace Pimmer.Core.Services;

/// <summary>Decides which justification the activation dialog prefills and which ones it offers.</summary>
public static class MessageResolver
{
    /// <summary>Strictest justification length we enforce in the UI.</summary>
    public const int MaxLength = 500;

    /// <summary>
    /// Group activation: the group's default, else its last message.
    /// Single item: the item's default, else its last message. Never a message of another item.
    /// Ad-hoc multi-select: empty.
    /// </summary>
    public static string Resolve(IReadOnlyList<PimItem> items, PimGroup? group, StoreData data)
    {
        if (group is not null) return Pick(group.DefaultJustification, group.LastJustification) ?? "";
        var m = ForSingle(items, data);
        return Pick(m?.Default, m?.Last) ?? "";
    }

    /// <summary>The messages to choose from, most recently used first: those of the group or the single item only.</summary>
    public static IReadOnlyList<string> Saved(IReadOnlyList<PimItem> items, PimGroup? group, StoreData data) =>
        [.. (group is not null ? group.Messages : ForSingle(items, data)?.Messages) ?? []];

    /// <summary>The default message of the group or the single item, if it has one.</summary>
    public static string? Default(IReadOnlyList<PimItem> items, PimGroup? group, StoreData data) =>
        group is not null ? group.DefaultJustification : ForSingle(items, data)?.Default;

    private static ItemMessages? ForSingle(IReadOnlyList<PimItem> items, StoreData data) =>
        items.Count == 1 ? data.ItemMessages.GetValueOrDefault(items[0].Key) : null;

    private static string? Pick(params string?[] candidates) => candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
}
