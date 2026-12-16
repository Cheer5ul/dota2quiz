using System.Text.Json;
using System.Text.Json.Serialization;
using DotaQuizBot.Data;
using DotaQuizBot.Render;

namespace DotaQuizBot.Quiz;

// Hand-written game situations (data/situations.json): a scene on the map with arrows,
// or a lineup/items with a decision. Heroes and items are referenced by key and checked against live data,
// so an item removed in a new patch is reported instead of showing a broken question.
public static class Situations
{
    record Entry(
        string Id,
        Difficulty Difficulty,
        string Category,
        string Text,
        MapScene? Map,
        List<string>? Heroes,
        List<string>? Items,
        List<string>? Options,
        int Answer,
        string Explanation);

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static List<Question> Load(string path, DotaData data, List<string> errors)
    {
        if (!File.Exists(path)) return [];
        var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path), Json) ?? [];
        var result = new List<Question>();
        var ids = new HashSet<string>();
        foreach (var e in entries)
        {
            var problems = Validate(e, data);
            if (!ids.Add(e.Id)) problems.Add("повторяется id");
            if (problems.Count > 0)
            {
                errors.Add($"{e.Id}: {string.Join("; ", problems)}");
                continue;
            }
            result.Add(ToQuestion(e, data));
        }
        return result;
    }

    static List<string> Validate(Entry e, DotaData data)
    {
        var p = new List<string>();
        foreach (var h in e.Heroes ?? []) if (!data.HeroByKey.ContainsKey(h)) p.Add($"нет героя {h}");
        foreach (var i in e.Items ?? []) if (!data.ItemByKey.ContainsKey(i)) p.Add($"нет предмета {i}");
        var optionCount = e.Map?.Arrows.Count ?? e.Options?.Count ?? 0;
        if (optionCount is < 2 or > 4) p.Add($"вариантов {optionCount}, нужно 2–4");
        if (e.Answer < 0 || e.Answer >= optionCount) p.Add($"answer {e.Answer} вне вариантов");
        if (e.Map is { } m)
        {
            var points = new[] { m.You }.Concat(m.Allies ?? []).Concat(m.Enemies ?? []).Concat(m.Wards ?? [])
                .Concat(m.Arrows.Select(a => a.To)).Concat(m.Destroyed ?? []);
            foreach (var pt in points) if (!MapAnchors.TryResolve(pt, out _)) p.Add($"нет точки {pt}");
        }
        return p;
    }

    static Question ToQuestion(Entry e, DotaData data)
    {
        Visual visual;
        List<string> options;
        if (e.Map is { } map)
        {
            visual = new Visual(VisualKind.Map, Map: map);
            options = map.Arrows.Select((a, i) => $"{(char)('A' + i)} — {a.Text}").ToList();
        }
        else
        {
            var heroes = (e.Heroes ?? []).Select(k => data.HeroByKey[k]).ToList();
            var items = (e.Items ?? []).Select(k => data.ItemByKey[k]).ToList();
            var urls = heroes.Select(h => h.ImgUrl).Concat(items.Select(i => i.ImgUrl)).ToList();
            var labels = heroes.Select(h => h.LocalizedName).Concat(items.Select(i => i.Dname!)).ToList();
            visual = urls.Count switch
            {
                0 => Visual.None,
                1 => new Visual(VisualKind.Single, urls, labels),
                _ => new Visual(VisualKind.Grid, urls, labels),
            };
            options = e.Options!;
        }

        return new Question
        {
            Id = e.Id,
            Text = e.Text,
            Visual = visual,
            Type = QuestionType.Choice,
            Difficulty = e.Difficulty,
            Category = e.Category,
            Patch = data.Patch,
            Options = options.Select((o, i) => new AnswerOption(o, i == e.Answer)).ToList(),
            Explanation = e.Explanation,
        };
    }
}
