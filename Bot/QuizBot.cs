using System.Collections.Concurrent;
using System.Net;
using System.Text;
using DotaQuizBot.Quiz;
using DotaQuizBot.Render;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace DotaQuizBot.Bot;

// Telegram layer: one question card at a time. After an answer the old card is deleted
// and the next one is sent, so the chat keeps only the final result card of each game.
public class QuizBot(TelegramBotClient bot, QuestionGenerator generator)
{
    const int CaptionLimit = 1024;
    const int LongOption = 26; // longer options go into the caption, buttons show only letters

    readonly ConcurrentDictionary<long, QuizSession> _sessions = new();
    // The question each chat answered last, with the player's answer: what "🚩" reports.
    readonly ConcurrentDictionary<long, (Question Question, string Given)> _lastAnswered = new();

    public TelegramBotClient Client => bot;

    // Replaced by Program when fresh patch data arrives.
    public QuestionGenerator Generator { get; set; } = generator;

    // Public HTTPS address of the Mini App; null = chat mode only.
    public string? MiniAppUrl { get; init; }

    // Chat that receives "🚩" reports (ADMIN_CHAT_ID); null = reports go only to logs/.
    public long? AdminChatId { get; init; }

    public async Task NotifyAdmin(string html)
    {
        if (AdminChatId is { } id) await bot.SendMessage(id, html, parseMode: ParseMode.Html);
    }

    // Polling: the library asks Telegram for updates itself (local run). Subscribing to these events starts it.
    public void StartPolling()
    {
        bot.OnMessage += OnMessage;
        bot.OnUpdate += OnUpdate;
        bot.OnError += (ex, _) =>
        {
            Console.WriteLine($"Ошибка: {ex}");
            return Task.CompletedTask;
        };
    }

    // Webhook: Telegram POSTs each update to our server (hosting), Program passes it here.
    public Task HandleUpdate(Update update) =>
        update.Message is { } msg ? OnMessage(msg, UpdateType.Message) : OnUpdate(update);

    async Task OnMessage(Message msg, UpdateType type)
    {
        if (msg.Text is not { } text) return;
        var chatId = msg.Chat.Id;

        if (text.StartsWith("/id"))
        {
            await bot.SendMessage(chatId, $"Твой chat id: <code>{chatId}</code>", parseMode: ParseMode.Html);
            return;
        }

        if (text.StartsWith("/start"))
        {
            var keyboard = MiniAppUrl is null
                ? StartButton("🎯 Начать тест в чате")
                : new InlineKeyboardMarkup([
                    [InlineKeyboardButton.WithWebApp("🎮 Открыть игру", new WebAppInfo { Url = MiniAppUrl })],
                    [InlineKeyboardButton.WithCallbackData("💬 Играть прямо в чате", "start")],
                ]);
            await bot.SendMessage(chatId,
                $"🎮 <b>Dota 2 Квиз</b> · патч {Generator.Patch}\n\n" +
                "Проверь, насколько хорошо ты знаешь Доту:\n" +
                "🗺 ситуации на карте — куда идти и что делать\n" +
                "🛡 предметы, сборки и контрпики\n" +
                "💥 механики и урон: «убьёт ли ульта?»\n\n" +
                "<b>10 вопросов</b> от лёгких к сложным. В конце — твой уровень от 🐣 Нубика до 🧠 Гения.\n" +
                "<i>Подсказка спасает, но даёт только половину очков.</i>",
                parseMode: ParseMode.Html,
                replyMarkup: keyboard);
            return;
        }

        // Typed answer to a Number question.
        if (_sessions.TryGetValue(chatId, out var s) && !s.IsFinished && s.Current.Type == QuestionType.Number)
        {
            await TryDelete(chatId, msg.MessageId);
            if (!int.TryParse(text.Trim().Replace(" ", ""), out var value))
            {
                await bot.SendMessage(chatId, "Нужно просто число, например 4050.");
                return;
            }
            var ok = s.CheckNumber(value);
            AnswerLog.Answer("chat", chatId, msg.From?.FirstName, s.Current, value.ToString(), ok, s.HintUsed);
            _lastAnswered[chatId] = (s.Current, value.ToString());
            s.Answer(ok);
            await Advance(chatId, s);
        }
    }

    async Task OnUpdate(Update update)
    {
        if (update.CallbackQuery is not { Message: { } m, Data: { } data } q) return;
        var chatId = m.Chat.Id;

        if (data == "start")
        {
            await bot.AnswerCallbackQuery(q.Id);
            await StartQuiz(chatId);
            return;
        }

        if (data == "report")
        {
            if (!_lastAnswered.TryRemove(chatId, out var last))
            {
                await bot.AnswerCallbackQuery(q.Id, "Уже отправлено, спасибо!");
                return;
            }
            if (!Reports.Accept(q.From.Id))
            {
                _lastAnswered.TryAdd(chatId, last);
                await bot.AnswerCallbackQuery(q.Id, "Слишком часто, попробуй через пару секунд");
                return;
            }
            await bot.AnswerCallbackQuery(q.Id, "🚩 Спасибо! Вопрос отправлен на проверку.", showAlert: true);
            await Reports.Save(new Reports.Report("chat", q.From.Id, q.From.FirstName, last.Question.Id, last.Question.Text,
                last.Question.CorrectText, last.Given, last.Question.Explanation, null), this);
            return;
        }

        if (!_sessions.TryGetValue(chatId, out var s) || s.IsFinished || s.MessageId != m.MessageId)
        {
            await bot.AnswerCallbackQuery(q.Id, "Этот вопрос уже неактуален");
            return;
        }

        if (data == "hint")
        {
            s.HintUsed = true;
            if (s.Current.Hint is { } hint)
                await bot.AnswerCallbackQuery(q.Id, "💡 " + hint, showAlert: true);
            else
                await bot.AnswerCallbackQuery(q.Id);
            await bot.EditMessageReplyMarkup(chatId, m.MessageId, Keyboard(s, hintUsed: true));
            return;
        }

        if (data.StartsWith("a:") && int.TryParse(data[2..], out var option))
        {
            var correct = s.CheckOption(option);
            await bot.AnswerCallbackQuery(q.Id, correct ? "✅ Верно!" : "❌ Мимо");
            var given = option < s.Current.Options.Count ? s.Current.Options[option].Text : option.ToString();
            AnswerLog.Answer("chat", chatId, q.From.FirstName, s.Current, given, correct, s.HintUsed);
            _lastAnswered[chatId] = (s.Current, given);
            s.Answer(correct);
            await Advance(chatId, s);
        }
    }

    async Task StartQuiz(long chatId)
    {
        if (_sessions.TryRemove(chatId, out var old) && !old.IsFinished)
            await TryDelete(chatId, old.MessageId);

        var session = new QuizSession(Generator.BuildQuiz());
        _sessions[chatId] = session;
        await bot.SendChatAction(chatId, ChatAction.UploadPhoto);
        await SendQuestion(chatId, session);
    }

    async Task Advance(long chatId, QuizSession s)
    {
        await TryDelete(chatId, s.MessageId);
        if (!s.IsFinished)
        {
            await SendQuestion(chatId, s);
            return;
        }

        _sessions.TryRemove(chatId, out _);
        var level = Scoring.Level(s.Score, s.MaxScore);
        AnswerLog.Result("chat", chatId, null, s.Score, s.MaxScore, s.CorrectCount, s.Questions.Count, level);
        var card = CardRenderer.ResultCard(s.Score, s.MaxScore, s.CorrectCount, s.Questions.Count, level, s.History, Generator.Patch);
        var caption = Caption(s,
                      $"🏁 <b>Тест завершён</b>\n\n" +
                      $"{Scoring.LevelEmoji(level)} Твой уровень: <b>{level}</b>\n" +
                      $"✔️ Верно: <b>{s.CorrectCount}</b> из {s.Questions.Count}\n" +
                      $"⭐ Очки: <b>{s.Score}</b> из {s.MaxScore}");
        await SendCard(chatId, card, caption, new InlineKeyboardMarkup([
            [InlineKeyboardButton.WithCallbackData("🔁 Сыграть ещё", "start")],
            [ReportButton],
        ]));
    }

    // Mini App finished: put the result card into the player's chat, like in chat mode.
    public async Task SendMiniAppResult(long userId, int score, int max, int correct, int total, IReadOnlyList<bool> history)
    {
        var level = Scoring.Level(score, max);
        var card = CardRenderer.ResultCard(score, max, correct, total, level, history, Generator.Patch);
        var keyboard = MiniAppUrl is null
            ? StartButton("🔁 Сыграть ещё")
            : new InlineKeyboardMarkup(InlineKeyboardButton.WithWebApp("🔁 Сыграть ещё", new WebAppInfo { Url = MiniAppUrl }));
        await SendCard(userId, card,
            $"🏁 <b>Игра в приложении завершена</b>\n\n" +
            $"{Scoring.LevelEmoji(level)} Уровень: <b>{level}</b>\n" +
            $"✔️ Верно: <b>{correct}</b> из {total}\n" +
            $"⭐ Очки: <b>{score}</b> из {max}", keyboard);
    }

    async Task SendQuestion(long chatId, QuizSession s)
    {
        var q = s.Current;
        var card = await CardRenderer.QuestionCard(q, s.Index, s.Questions.Count, s.History);
        var sent = await SendCard(chatId, card, Caption(s, QuestionText(s)), Keyboard(s, hintUsed: false));
        s.MessageId = sent.MessageId;
    }

    static string QuestionText(QuizSession s)
    {
        var q = s.Current;
        var dot = q.Difficulty switch { Difficulty.Easy => "🟢", Difficulty.Medium => "🟡", _ => "🔴" };
        var sb = new StringBuilder();
        sb.Append($"<b>Вопрос {s.Index + 1}/{s.Questions.Count}</b> · {dot} {CardRenderer.DifficultyName(q.Difficulty).ToLowerInvariant()} · {H(q.Category)}\n\n");
        sb.Append($"<b>{H(q.Text)}</b>");
        if (LettersOnly(q))
        {
            sb.Append('\n');
            for (var i = 0; i < q.Options.Count; i++)
            {
                var text = q.Options[i].Text;
                // Map options already start with their letter ("A — ...").
                sb.Append(text.Length > 2 && text[1] == ' ' && text[0] == (char)('A' + i)
                    ? $"\n<b>{text[0]}</b>{H(text[1..])}"
                    : $"\n<b>{(char)('A' + i)}</b> — {H(text)}");
            }
        }
        if (q.Type == QuestionType.Number) sb.Append("\n\n✍️ <i>Напиши ответ числом в чат</i>");
        return sb.ToString();
    }

    // Result of the previous answer + why, on top of the next card.
    static string Feedback(QuizSession s, int whyLimit)
    {
        if (s.LastQuestion is not { } last) return "";
        var sb = new StringBuilder();
        sb.Append(s.LastCorrect == true
            ? $"✅ <b>Верно! +{s.LastPoints}</b>"
            : $"❌ <b>Неверно.</b> Правильно: <b>{H(last.CorrectText)}</b>");
        if (last.Explanation is { } why && whyLimit > 40)
        {
            if (why.Length > whyLimit) why = why[..(whyLimit - 1)] + "…";
            sb.Append($"\n<blockquote expandable>{H(why)}</blockquote>");
        }
        sb.Append("\n\n");
        return sb.ToString();
    }

    static bool LettersOnly(Question q) => q.Type != QuestionType.Number && q.Options.Any(o => o.Text.Length > LongOption);

    // Reports the question answered just before: its answer and explanation are on the card above.
    static readonly InlineKeyboardButton ReportButton = InlineKeyboardButton.WithCallbackData("🚩 Ошибка в прошлом вопросе", "report");

    static InlineKeyboardMarkup Keyboard(QuizSession s, bool hintUsed)
    {
        var q = s.Current;
        var rows = new List<InlineKeyboardButton[]>();
        var letters = LettersOnly(q);
        // A Number question shows its options only as the hint.
        if (q.Type != QuestionType.Number || hintUsed)
        {
            var buttons = q.Options.Select((o, i) =>
                InlineKeyboardButton.WithCallbackData(letters ? ((char)('A' + i)).ToString() : o.Text, $"a:{i}"));
            rows.AddRange(letters ? [buttons.ToArray()] : buttons.Chunk(2));
        }
        if (q.HasHint && !hintUsed)
            rows.Add([InlineKeyboardButton.WithCallbackData(
                q.Type == QuestionType.Number ? "🤔 Не знаю — покажи варианты (½ очков)" : "💡 Подсказка (½ очков)", "hint")]);
        if (s.LastQuestion is not null) rows.Add([ReportButton]);
        return new InlineKeyboardMarkup(rows);
    }

    async Task<Message> SendCard(long chatId, byte[] png, string caption, InlineKeyboardMarkup keyboard)
    {
        using var stream = new MemoryStream(png);
        return await bot.SendPhoto(chatId, InputFile.FromStream(stream, "card.png"), caption: caption,
            parseMode: ParseMode.Html, replyMarkup: keyboard);
    }

    // Telegram rejects captions over 1024 characters: shorten the explanation, or drop the feedback.
    static string Caption(QuizSession s, string body)
    {
        var withFeedback = Feedback(s, whyLimit: CaptionLimit - body.Length - 150) + body;
        return withFeedback.Length <= CaptionLimit ? withFeedback : body;
    }

    static string H(string text) => WebUtility.HtmlEncode(text);

    static InlineKeyboardMarkup StartButton(string text) =>
        new(InlineKeyboardButton.WithCallbackData(text, "start"));

    async Task TryDelete(long chatId, int messageId)
    {
        try { await bot.DeleteMessage(chatId, messageId); }
        catch (ApiRequestException) { } // already deleted or older than 48 h: nothing to do
    }
}
