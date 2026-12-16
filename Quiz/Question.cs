using DotaQuizBot.Render;

namespace DotaQuizBot.Quiz;

public enum QuestionType { Choice, TrueFalse, Number }

public enum Difficulty { Easy, Medium, Hard }

public record AnswerOption(string Text, bool IsCorrect);

// What the question card shows above the text.
public enum VisualKind { None, Single, Versus, Grid, Quote, Map }

public record Visual(VisualKind Kind, List<string>? Images = null, List<string>? Labels = null,
    string? Quote = null, MapScene? Map = null)
{
    public static readonly Visual None = new(VisualKind.None);
    public static Visual Single(string url) => new(VisualKind.Single, [url]);
}

// One class for all types (approach A): the type set is small and fixed,
// and Telegram code needs the same fields (text, picture, buttons) for every type.
public class Question
{
    // Situation id ("m12") or "Template:answer" for generated ones; used in logs and map URLs.
    public string Id { get; set; } = "";
    public required string Text { get; init; }
    public Visual Visual { get; init; } = Visual.None;
    public required QuestionType Type { get; init; }
    public required Difficulty Difficulty { get; init; }
    public required string Category { get; init; }
    public required string Patch { get; init; }

    // Choice/TrueFalse: the answers. Number: the hint options shown after "I don't know".
    public required List<AnswerOption> Options { get; init; }

    // Only for Number questions.
    public int? CorrectNumber { get; init; }

    // Optional text hint (Choice/TrueFalse). Number questions use Options as the hint.
    public string? Hint { get; init; }

    // Shown after the answer: why this answer is right.
    public string? Explanation { get; init; }

    public bool HasHint => Type == QuestionType.Number || Hint is not null;

    public string CorrectText => Type == QuestionType.Number
        ? CorrectNumber!.Value.ToString()
        : Options.First(o => o.IsCorrect).Text;
}
