using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WManage;

public sealed class Candidate
{
    public required string Name { get; init; }
    public string Region { get; init; } = "";
    public string Note { get; init; } = "";
    public bool Done { get; set; }
    [JsonIgnore] public AccessibleNode? Node { get; set; }
    [JsonIgnore] public string Status => Done ? "已处理" : "待处理";
    [JsonIgnore] public string Link => Node == null ? "未关联" : "已关联";

    public bool Matches(string keyword, string region, int status) =>
        (status == 0 || Done == (status == 2)) &&
        Region.Contains(region, StringComparison.OrdinalIgnoreCase) &&
        (Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
         Note.Contains(keyword, StringComparison.OrdinalIgnoreCase));
}

public sealed class Roster
{
    public required string Title { get; init; }
    public GroupTask? Plan { get; set; }
    // The first roster owns account-wide counters, saved atomically with all group cursors.
    public Dictionary<string,DailyQuota> Quotas { get; init; } = [];
    public List<Candidate> Members { get; init; } = [];

    public (int Added, int Skipped) Import(string input, bool skipDuplicates)
    {
        var seen = Members.Select(m => (m.Name, m.Region, m.Note)).ToHashSet();
        int added = 0, skipped = 0;
        foreach (var row in input.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = row.Split('\t', 3, StringSplitOptions.TrimEntries);
            var name = fields[0];
            var region = fields.ElementAtOrDefault(1) ?? "";
            var note = fields.ElementAtOrDefault(2) ?? "";
            if (name.Length == 0 || (skipDuplicates && !seen.Add((name, region, note))))
            {
                skipped++;
                continue;
            }
            Members.Add(new() { Name = name, Region = region, Note = note });
            added++;
        }
        return (added, skipped);
    }
}

public sealed class RosterStore(string path)
{
    private string? _original;

    public List<Roster> Load()
    {
        if (!File.Exists(path)) return [];
        var raw = File.ReadAllText(path);
        var groups = JsonSerializer.Deserialize<List<Roster>>(raw);
        if (groups == null || groups.Any(g => g == null || string.IsNullOrWhiteSpace(g.Title) ||
            g.Quotas == null || g.Quotas.Any(q=>string.IsNullOrWhiteSpace(q.Key) || q.Value == null ||
                q.Value.Limit < 0 || q.Value.Used < 0 || (q.Value.Used > 0 && q.Value.Day == default)) ||
            (g.Plan is { } plan && (string.IsNullOrWhiteSpace(plan.Chat) || string.IsNullOrWhiteSpace(plan.Account) ||
                plan.Order == null || plan.Order.Any(string.IsNullOrWhiteSpace) || plan.Next < 0 || plan.Next > plan.Order.Count ||
                (plan.Uncertain && (plan.Next == null || plan.Next == plan.Order.Count)))) ||
            g.Members == null || g.Members.Any(m => m == null || string.IsNullOrWhiteSpace(m.Name)
                || m.Region == null || m.Note == null)))
            throw new InvalidDataException("名单格式无效");
        _original = raw;
        return groups;
    }

    public void Save(List<Roster> groups)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var writerLock = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if ((File.Exists(path) ? File.ReadAllText(path) : null) != _original)
            throw new IOException("名单已被其他窗口更改，请重新打开助手");
        var raw = JsonSerializer.Serialize(groups);
        File.WriteAllText(path + ".tmp", raw);
        File.Move(path + ".tmp", path, true);
        _original = raw;
    }
}
