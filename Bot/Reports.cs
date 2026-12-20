using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace DotaQuizBot.Bot;

// "🚩 Ошибка в вопросе" from players. Kept in two places:
// logs/reports-YYYY-MM-DD.jsonl on disk, and a message to the admin chat (survives hosting where the disk is wiped).
public static class Reports
{
    public record Report(string Source, long UserId, string? Name, string QuestionId, string Text,
        string CorrectAnswer, string? Given, string? Explanation, string? Comment);

    static readonly ConcurrentDictionary<long, DateTime> LastByUser = new();

    // Returns false when the same player reports too often (spam guard).
    public static bool Accept(long userId)
    {
        var now = DateTime.UtcNow;
        if (LastByUser.TryGetValue(userId, out var last) && now - last < TimeSpan.FromSeconds(5)) return false;
        LastByUser[userId] = now;
        return true;
    }

    public static async Task Save(Report r, QuizBot? bot)
    {
        AnswerLog.Raw("reports", new
        {
            time = DateTime.UtcNow, source = r.Source, userId = r.UserId, name = r.Name,
            id = r.QuestionId, text = r.Text, correctAnswer = r.CorrectAnswer, given = r.Given,
            explanation = r.Explanation, comment = r.Comment,
        });
        if (bot is null) return;
        try
        {
            await bot.NotifyAdmin(
                $"🚩 <b>Жалоба на вопрос</b> · {H(r.Source)} · {H(r.Name ?? "аноним")}\n" +
                $"<code>{H(r.QuestionId)}</code>\n\n" +
                $"❓ {H(r.Text)}\n" +
                $"✅ Ответ бота: <b>{H(r.CorrectAnswer)}</b>\n" +
                (r.Given is null ? "" : $"👤 Ответил игрок: {H(r.Given)}\n") +
                (string.IsNullOrWhiteSpace(r.Comment) ? "" : $"\n💬 {H(r.Comment)}"));
        }
        catch (Exception ex) { Console.WriteLine($"Жалоба не отправлена админу: {ex.Message}"); }
    }

    // dotnet run -- --reports : all reports grouped by question, most reported first.
    public static void Print(string logsDir)
    {
        var rows = Directory.Exists(logsDir)
            ? Directory.GetFiles(logsDir, "reports-*.jsonl").SelectMany(File.ReadLines)
                .Where(l => l.Length > 0).Select(l => JsonDocument.Parse(l).RootElement).ToList()
            : [];
        if (rows.Count == 0) { Console.WriteLine("Жалоб нет."); return; }

        static string S(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        foreach (var g in rows.GroupBy(r => (S(r, "id"), S(r, "text"))).OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"\n[{g.Count()}] {g.Key.Item1}\n    {g.Key.Item2}\n    ответ бота: {S(g.First(), "correctAnswer")}");
            foreach (var c in g.Select(r => S(r, "comment")).Where(c => c.Length > 0))
                Console.WriteLine($"    💬 {c}");
        }
        Console.WriteLine($"\nВсего жалоб: {rows.Count}");
    }

    static string H(string text) => WebUtility.HtmlEncode(text);
}
