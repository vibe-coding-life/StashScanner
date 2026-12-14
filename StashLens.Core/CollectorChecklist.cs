using System.Text.Json;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public enum CollectorStatus { Unconfirmed, Ready, TurnedIn }

public sealed record CollectorItem(string ItemId, string Name, int Count, bool FoundInRaid, string? FindTip = null);

public sealed record KappaTask(string Id, string Name, string? Trader = null);

public sealed record KappaTasks(DateOnly CheckedOn, KappaTask[] Requirements, KappaTask[] Tasks)
{
    internal static bool IsProgressId(string? id)
        => id is not null && Regex.IsMatch(id, @"\A(?:[a-f0-9]{24}|collector-level-[1-9][0-9]{0,2})\z");

    public static KappaTasks Load(string path)
    {
        using var stream = File.OpenRead(path);
        var list = JsonSerializer.Deserialize<KappaTasks>(stream);
        if (list is not { Requirements.Length: > 0 and <= 50, Tasks.Length: > 0 and <= 1000 } || list.CheckedOn == default
            || list.Requirements.Any(requirement => !IsProgressId(requirement?.Id) || string.IsNullOrWhiteSpace(requirement!.Name))
            || list.Tasks.Any(task => task?.Id is null || !Regex.IsMatch(task.Id, "^[a-f0-9]{24}$")
                || string.IsNullOrWhiteSpace(task.Name) || string.IsNullOrWhiteSpace(task.Trader))
            || list.Tasks.Concat(list.Requirements).Select(task => task.Id).Distinct(StringComparer.Ordinal).Count()
                != list.Tasks.Length + list.Requirements.Length
            || !list.Tasks.Any(task => task.Id == CollectorChecklist.CollectorQuestId))
            throw new InvalidDataException("The bundled Kappa task list is invalid.");
        return list;
    }
}

public sealed record CollectorChecklist(DateOnly CheckedOn, string QuestId, CollectorItem[] Items)
{
    public const string CollectorQuestId = "5c51aac186f77432ea65c552";

    public static CollectorChecklist Load(string path)
    {
        using var stream = File.OpenRead(path);
        var list = JsonSerializer.Deserialize<CollectorChecklist>(stream);
        if (list is not { QuestId: CollectorQuestId, Items.Length: > 0 and <= 100 } || list.CheckedOn == default
            || list.Items.Any(item => item?.ItemId is null || !Regex.IsMatch(item.ItemId, "^[a-f0-9]{24}$")
                || string.IsNullOrWhiteSpace(item.Name) || item.Count < 1)
            || list.Items.Select(item => item.ItemId).Distinct(StringComparer.Ordinal).Count() != list.Items.Length)
            throw new InvalidDataException("The bundled Collector item list is invalid.");
        return list;
    }
}

// Keep the saved fields and mark values compatible with the earlier checklist.
// A confirmed identity counts as found. Quest eligibility remains a game check.
public sealed record CollectorProgress(string[] Seen, Dictionary<string, CollectorStatus> Marked)
{
    public string[] Possible { get; init; } = [];
    public string[] CompletedSteps { get; init; } = [];
    public static CollectorProgress Empty => new([], new(StringComparer.Ordinal));

    public bool IsFound(string itemId)
        => Marked.GetValueOrDefault(itemId) is CollectorStatus.Ready or CollectorStatus.TurnedIn
            || Seen.Contains(itemId);

    public bool NeedsCheck(string itemId) => Possible.Contains(itemId) && !IsFound(itemId);
    public bool HasScanMarks() => Seen.Length > 0 || Possible.Length > 0;

    public bool NeedsItem(string itemId, IReadOnlySet<string> required)
        => required.Contains(itemId) && !IsFound(itemId);

    public CollectorProgress RecordScan(IEnumerable<string> found, IEnumerable<string> possible, IReadOnlySet<string> required)
    {
        var seen = Seen.Union(found.Where(required.Contains)).Order(StringComparer.Ordinal).ToArray();
        var toCheck = Possible.Union(possible.Where(required.Contains)).Except(seen)
            .Where(id => !Marked.ContainsKey(id)).Order(StringComparer.Ordinal).ToArray();
        return this with { Seen = seen, Possible = toCheck };
    }

    public CollectorProgress SetFound(string itemId, bool found)
    {
        var marked = new Dictionary<string, CollectorStatus>(Marked, StringComparer.Ordinal);
        if (found) marked[itemId] = CollectorStatus.Ready;
        else marked.Remove(itemId);
        return this with
        {
            Marked = marked,
            Seen = found ? Seen : Seen.Where(id => id != itemId).ToArray(),
            Possible = Possible.Where(id => id != itemId).ToArray()
        };
    }

    public CollectorProgress ClearScans() => this with { Seen = [], Possible = [] };

    public CollectorProgress MarkStep(string id, bool completed)
    {
        var steps = CompletedSteps.ToHashSet(StringComparer.Ordinal);
        if (completed) steps.Add(id);
        else steps.Remove(id);
        return this with { CompletedSteps = steps.Order(StringComparer.Ordinal).ToArray() };
    }

    public static CollectorProgress Load(string path, IReadOnlySet<string> required)
    {
        if (!File.Exists(path)) return Empty;
        using var stream = File.OpenRead(path);
        if (stream.Length > 64 * 1024) throw new InvalidDataException("Collector progress is too large.");
        var saved = JsonSerializer.Deserialize<CollectorProgress>(stream);
        if (saved is not { Seen: not null, Marked: not null }) throw new InvalidDataException("Collector progress is incomplete.");
        var seen = saved.Seen.Where(id => id is not null && required.Contains(id)).Distinct(StringComparer.Ordinal).ToArray();
        var marked = saved.Marked.Where(entry => required.Contains(entry.Key) && entry.Value is CollectorStatus.Ready or CollectorStatus.TurnedIn)
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        return new CollectorProgress(seen, marked)
        {
            Possible = (saved.Possible ?? []).Where(id => id is not null && required.Contains(id) && !marked.ContainsKey(id))
                .Except(seen).ToArray(),
            CompletedSteps = (saved.CompletedSteps ?? []).Where(KappaTasks.IsProgressId)
                .Distinct(StringComparer.Ordinal).ToArray()
        };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
