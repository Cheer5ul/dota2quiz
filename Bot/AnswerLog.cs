using System.Text.Encodings.Web;
using System.Text.Json;
using DotaQuizBot.Quiz;

namespace DotaQuizBot.Bot;

// Append-only history: logs/answers-YYYY-MM-DD.jsonl and logs/results-YYYY-MM-DD.jsonl, one JSON per line.
// Lets us find questions that are too easy (almost everyone right) or broken (almost everyone wrong).
public static class AnswerLog
{
    static readonly object Lock = new();
    static readonly string Dir = Path.Combine(Directory.GetCurrentDirectory(), "logs");
    static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Answer(string source, long userId, string? name, Question q, string given, bool correct, bool hint) =>
        Write("answers", new
        {
            time = DateTime.UtcNow, source, userId, name,
            id = q.Id, text = q.Text, difficulty = q.Difficulty.ToString(), category = q.Category,
            given, correctAnswer = q.CorrectText, correct, hint,
        });

    public static void Result(string source, long userId, string? name, int score, int max, int correctCount, int total, string level) =>
        Write("results", new { time = DateTime.UtcNow, source, userId, name, score, max, correct = correctCount, total, level });

    public static void Raw(string kind, object record) => Write(kind, record);

    static void Write(string kind, object record)
    {
        try
        {
            var line = JsonSerializer.Serialize(record, Json) + "\n";
            lock (Lock)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Path.Combine(Dir, $"{kind}-{DateTime.UtcNow:yyyy-MM-dd}.jsonl"), line);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Лог не записан: {ex.Message}");
        }
    }
}
