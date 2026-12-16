using DotaQuizBot.Data;
using DotaQuizBot.Quiz;
using DotaQuizBot.Render;

namespace DotaQuizBot;

// Builds many quizzes from live data, checks every question is answerable and renders preview cards
// to the preview/ folder. Exit code 1 on any problem.
public static class SelfCheck
{
    public static async Task<int> Run(DotaData data, QuestionGenerator generator, string manualPath, List<string> situationErrors)
    {
        var errors = new List<string>(situationErrors.Select(e => "Ситуация: " + e));

        var missingNukes = QuestionGenerator.Nukes.Where(k => data.Abilities.All(a => a.Key != k || a.Damage is null)).ToList();
        if (missingNukes.Count > 0) Console.WriteLine($"Нюки без данных урона (просто не используются): {string.Join(", ", missingNukes)}");

        var all = ManualQuestions.Load(manualPath, includeUnverified: true);
        var questions = all.Concat(Enumerable.Range(0, 300).SelectMany(_ =>
        {
            var quiz = generator.BuildQuiz();
            if (quiz.Count != 10) errors.Add($"В тесте {quiz.Count} вопросов вместо 10");
            return quiz;
        })).ToList();

        foreach (var q in questions)
        {
            var correct = q.Options.Count(o => o.IsCorrect);
            var distinct = q.Options.Select(o => o.Text).Distinct().Count() == q.Options.Count;
            var ok = q.Type switch
            {
                QuestionType.Number => q.CorrectNumber is not null && correct == 1
                                       && q.Options.Single(o => o.IsCorrect).Text == q.CorrectNumber.ToString(),
                QuestionType.TrueFalse => q.Options.Count == 2 && correct == 1,
                _ => q.Options.Count is >= 2 and <= 4 && correct == 1,
            };
            if (!ok || !distinct) errors.Add($"Битый вопрос: {q.Text}");
        }

        // One preview card of each visual kind, plus a few random questions.
        var dir = Path.Combine(Directory.GetCurrentDirectory(), "preview");
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(dir, "*.png")) File.Delete(f);
        var samples = questions.GroupBy(q => (q.Visual.Kind, q.Category)).Select(g => g.First()).ToList();
        for (var i = 0; i < samples.Count; i++)
        {
            var q = samples[i];
            var png = await CardRenderer.QuestionCard(q, i % 10, 10, Enumerable.Range(0, i % 10).Select(n => n % 3 != 0).ToList());
            await File.WriteAllBytesAsync(Path.Combine(dir, $"{i:00}-{q.Visual.Kind}-{q.Category}.png"), png);
            Console.WriteLine($"\n{i:00}. [{q.Difficulty}, {q.Category}] {q.Text}");
            Console.WriteLine($"   варианты: {string.Join(" | ", q.Options.Select(o => o.Text))}");
            Console.WriteLine($"   ответ: {q.CorrectText}{(q.Explanation is null ? "" : "  // " + q.Explanation)}");
        }
        await File.WriteAllBytesAsync(Path.Combine(dir, "zz-result.png"),
            CardRenderer.ResultCard(1250, 1800, 7, 10, Scoring.Level(1250, 1800), [true, true, false, true, true, false, true, true, false, true], data.Patch));

        Console.WriteLine($"\nКарточки: {dir}");
        Console.WriteLine($"Проверено вопросов: {questions.Count}, ошибок: {errors.Count}");
        foreach (var e in errors.Distinct().Take(30)) Console.WriteLine("  " + e);
        return errors.Count == 0 ? 0 : 1;
    }
}
