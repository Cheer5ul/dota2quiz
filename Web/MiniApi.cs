using DotaQuizBot.Bot;
using DotaQuizBot.Data;
using DotaQuizBot.Quiz;
using DotaQuizBot.Render;

namespace DotaQuizBot.Web;

// What the server currently plays with; swapped as a whole when a new patch arrives.
public record GameState(QuestionGenerator Generator, DotaData Data, IReadOnlyDictionary<string, Question> Situations);

// HTTP API for the Telegram Mini App (wwwroot/). Answers are checked in the browser for instant feedback:
// fine for a fun quiz; a future leaderboard must check them on the server.
public static class MiniApi
{
    public static void Map(WebApplication app, Func<GameState> state, Func<QuizBot?> bot, string? botToken)
    {
        app.MapGet("/api/info", () => Results.Ok(new { patch = state().Generator.Patch }));

        app.MapGet("/api/quiz", () =>
        {
            var s = state();
            var quiz = s.Generator.BuildQuiz();
            return Results.Ok(new
            {
                patch = s.Generator.Patch,
                questions = quiz.Select(ToDto),
            });
        });

        // Icons through our server: small ones come back upscaled and sharpened.
        app.MapGet("/api/icon", async (string u) =>
        {
            if (!u.StartsWith(DotaData.CdnBase + "/")) return Results.BadRequest(); // never fetch arbitrary URLs
            var png = await ImageCache.GetSharpPngAsync(u);
            return png is null ? Results.NotFound() : Results.File(png, "image/png");
        }).CacheOutput(p => p.Expire(TimeSpan.FromDays(1)));

        app.MapGet("/api/map/{id}.png", (string id) =>
        {
            if (!state().Situations.TryGetValue(id, out var q) || q.Visual.Map is not { } scene) return Results.NotFound();
            return Results.File(CardRenderer.MapImage(scene), "image/png");
        }).CacheOutput(p => p.Expire(TimeSpan.FromHours(1)));

        app.MapPost("/api/answer", (AnswerDto a) =>
        {
            var user = InitData.Validate(a.InitData, botToken, TimeSpan.FromDays(1));
            AnswerLog.Raw("answers", new
            {
                time = DateTime.UtcNow, source = "miniapp", userId = user?.Id ?? 0, name = user?.FirstName,
                id = a.Id, text = a.Text, difficulty = a.Difficulty, category = a.Category,
                given = a.Given, correctAnswer = a.CorrectAnswer, correct = a.Correct, hint = a.Hint,
            });
            return Results.Ok();
        });

        app.MapPost("/api/report", async (ReportDto r) =>
        {
            if (string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Text)) return Results.BadRequest();
            var user = InitData.Validate(r.InitData, botToken, TimeSpan.FromDays(1));
            if (!Reports.Accept(user?.Id ?? 0)) return Results.StatusCode(429);
            // Only a verified Telegram user may ping the admin; reports from a plain browser just go to the log.
            await Reports.Save(new Reports.Report("miniapp", user?.Id ?? 0, user?.FirstName, Cut(r.Id, 120)!, Cut(r.Text, 600)!,
                Cut(r.CorrectAnswer ?? "", 200)!, Cut(r.Given, 200), null, Cut(r.Comment, 500)), user is null ? null : bot());
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/result", async (ResultDto r) =>
        {
            if (r.Total is < 1 or > 50 || r.Max < 0 || r.Score < 0 || r.Score > r.Max || r.Correct > r.Total) return Results.BadRequest();
            var user = InitData.Validate(r.InitData, botToken, TimeSpan.FromDays(1));
            var level = Scoring.Level(r.Score, r.Max);
            AnswerLog.Result("miniapp", user?.Id ?? 0, user?.FirstName, r.Score, r.Max, r.Correct, r.Total, level);

            // Only a verified Telegram user gets the card in their chat.
            var sentToChat = false;
            if (user is not null && bot() is { } b)
            {
                try
                {
                    await b.SendMiniAppResult(user.Id, r.Score, r.Max, r.Correct, r.Total, r.History.Take(50).ToList());
                    sentToChat = true;
                }
                catch (Exception ex) { Console.WriteLine($"Карточка результата не отправлена: {ex.Message}"); }
            }
            return Results.Ok(new { level, sentToChat });
        });
    }

    static object ToDto(Question q) => new
    {
        id = q.Id,
        text = q.Text,
        type = q.Type.ToString(),
        difficulty = q.Difficulty.ToString(),
        category = q.Category,
        kind = q.Visual.Kind.ToString(),
        images = q.Visual.Images?.Select(u => "/api/icon?u=" + Uri.EscapeDataString(u)),
        labels = q.Visual.Labels,
        quote = q.Visual.Quote,
        map = q.Visual.Map is { } m
            ? new { url = $"/api/map/{Uri.EscapeDataString(q.Id)}.png", missing = m.Missing, wards = m.Wards?.Count > 0 }
            : null,
        options = q.Options.Select(o => o.Text),
        correct = q.Options.FindIndex(o => o.IsCorrect),
        correctNumber = q.CorrectNumber,
        hint = q.Hint,
        explanation = q.Explanation,
        points = Scoring.Points(q.Difficulty, hintUsed: false),
    };

    public record AnswerDto(string? InitData, string Id, string Text, string Difficulty, string Category,
        string Given, string CorrectAnswer, bool Correct, bool Hint);

    static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    public record ReportDto(string? InitData, string Id, string Text, string CorrectAnswer, string? Given, string? Comment);

    public record ResultDto(string? InitData, int Score, int Max, int Correct, int Total, List<bool> History);
}
