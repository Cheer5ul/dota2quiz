using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotaQuizBot.Quiz;

// Hand-written questions for facts that are not in the game data (gold, item interactions).
// Only entries with "verified": true reach players.
public static class ManualQuestions
{
    record Entry(bool Verified, string? Source, Question Question);

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static List<Question> Load(string path, bool includeUnverified = false)
    {
        if (!File.Exists(path)) return [];
        var entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path), Json) ?? [];
        return entries.Select((e, n) => { e.Question.Id = $"manual{n + 1}"; return e; })
            .Where(e => e.Verified || includeUnverified).Select(e => e.Question).ToList();
    }
}
