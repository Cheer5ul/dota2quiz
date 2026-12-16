namespace DotaQuizBot.Quiz;

// One running test of one player. Lives in memory only (v1 has no database).
public class QuizSession(List<Question> questions)
{
    public List<Question> Questions { get; } = questions;
    public int Index { get; private set; }
    public int Score { get; private set; }
    public List<bool> History { get; } = [];
    public int CorrectCount => History.Count(x => x);
    public bool HintUsed { get; set; }

    // Telegram message that shows the current question; answers to any other message are stale.
    public int MessageId { get; set; }

    // Result of the previous answer, shown on top of the next question.
    public bool? LastCorrect { get; private set; }
    public int LastPoints { get; private set; }
    public Question? LastQuestion { get; private set; }

    public Question Current => Questions[Index];
    public bool IsFinished => Index >= Questions.Count;
    public int MaxScore => Questions.Sum(q => Scoring.Points(q.Difficulty, hintUsed: false));

    public void Answer(bool correct)
    {
        LastPoints = correct ? Scoring.Points(Current.Difficulty, HintUsed) : 0;
        Score += LastPoints;
        History.Add(correct);
        LastCorrect = correct;
        LastQuestion = Current;
        Index++;
        HintUsed = false;
    }

    public bool CheckOption(int optionIndex) =>
        optionIndex >= 0 && optionIndex < Current.Options.Count && Current.Options[optionIndex].IsCorrect;

    public bool CheckNumber(int value) => Current.CorrectNumber == value;
}

public static class Scoring
{
    public static int Points(Difficulty d, bool hintUsed)
    {
        var points = d switch { Difficulty.Easy => 100, Difficulty.Medium => 200, _ => 300 };
        return hintUsed ? points / 2 : points;
    }

    public static string Level(int score, int max)
    {
        var percent = max == 0 ? 0 : score * 100 / max;
        return percent switch
        {
            < 20 => "Нубик",
            < 40 => "Новичок",
            < 60 => "Средний",
            < 80 => "Про",
            _ => "Гений",
        };
    }

    public static string LevelEmoji(string level) => level switch
    {
        "Нубик" => "🐣", "Новичок" => "🙂", "Средний" => "⚔️", "Про" => "🔥", _ => "🧠",
    };
}
