using DotaQuizBot;
using DotaQuizBot.Bot;
using DotaQuizBot.Data;
using DotaQuizBot.Quiz;
using DotaQuizBot.Web;
using Telegram.Bot;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
var dataDir = Path.Combine(AppContext.BaseDirectory, "Data");
var manualPath = Path.Combine(dataDir, "manual-questions.json");
var situationsPath = Path.Combine(dataDir, "situations.json");

// dotnet run -- --reports : print players' "🚩" reports grouped by question, then exit.
if (args.Contains("--reports"))
{
    Reports.Print(Path.Combine(Directory.GetCurrentDirectory(), "logs"));
    return 0;
}

var manual = ManualQuestions.Load(manualPath);
var data = await DotaData.LoadAsync(http);
var situationErrors = new List<string>();
GameState MakeState(DotaData d, List<string> errors)
{
    var situations = Situations.Load(situationsPath, d, errors);
    return new GameState(new QuestionGenerator(d, manual, situations), d, situations.ToDictionary(q => q.Id));
}
var state = MakeState(data, situationErrors);
foreach (var e in situationErrors) Console.WriteLine($"Ситуация пропущена: {e}");
Console.WriteLine($"Патч {data.Patch}: героев {data.Heroes.Count}, предметов {data.ShopItems.Count}, " +
                  $"способностей {data.Abilities.Count}, ситуаций {state.Situations.Count}, проверенных ручных вопросов {manual.Count}");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// dotnet run -- --prefetch : download patch data and hero builds into cache/, then exit (Dockerfile bakes them into the image).
if (args.Contains("--prefetch"))
{
    await data.LoadBuildsAsync(http, cts.Token);
    Console.WriteLine($"Кэш готов: сборки {data.Builds.Count} героев");
    return 0;
}

// dotnet run -- --dry : build quizzes and preview cards without Telegram.
if (args.Contains("--dry"))
{
    await data.LoadBuildsAsync(http, cts.Token);
    if (!InitData.SelfTest()) { Console.WriteLine("Проверка подписи initData НЕ прошла"); return 1; }
    return await SelfCheck.Run(data, state.Generator, manualPath, situationErrors);
}

// Telegram bot (optional: without a token only the Mini App web server runs, handy for testing in a browser).
var token = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");
// Render sets RENDER_EXTERNAL_URL (https://<name>.onrender.com) by itself.
var renderUrl = Environment.GetEnvironmentVariable("RENDER_EXTERNAL_URL");
var miniAppUrl = (Environment.GetEnvironmentVariable("MINIAPP_URL") ?? renderUrl)?.TrimEnd('/');
// Webhook on hosting: Telegram's request wakes a sleeping free server. Polling locally: no public address needed.
var useWebhook = miniAppUrl is not null && (renderUrl is not null || Environment.GetEnvironmentVariable("WEBHOOK") == "1");
var webhookSecret = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
if (miniAppUrl is not null && !miniAppUrl.StartsWith("https://"))
{
    Console.WriteLine("MINIAPP_URL должен начинаться с https:// — Telegram открывает Mini App только по HTTPS.");
    return 1;
}

QuizBot? quizBot = null;
if (string.IsNullOrWhiteSpace(token))
    Console.WriteLine("TELEGRAM_BOT_TOKEN не задан: запускаю только веб-приложение.");
else
{
    var bot = new TelegramBotClient(token, cancellationToken: cts.Token);
    var me = await bot.GetMe();
    quizBot = new QuizBot(bot, state.Generator)
    {
        MiniAppUrl = miniAppUrl,
        AdminChatId = long.TryParse(Environment.GetEnvironmentVariable("ADMIN_CHAT_ID"), out var adminId) ? adminId : null,
    };
    if (!useWebhook)
    {
        // A webhook left by the hosting blocks polling: remove it (the hosting gets it back on its next start).
        var hook = await bot.GetWebhookInfo();
        if (!string.IsNullOrEmpty(hook.Url))
        {
            Console.WriteLine($"Снимаю webhook {hook.Url}: пока бот запущен здесь, хостинг не получает сообщения.");
            await bot.DeleteWebhook();
        }
        quizBot.StartPolling();
    }
    // What a new user sees in the empty chat before pressing Start, and the "/" command menu.
    await bot.SetMyDescription(
        "🎮 Квиз по Dota 2: узнай свой уровень — от 🐣 Нубика до 🧠 Гения.\n\n" +
        "10 вопросов: предметы, герои, механики и ситуации на карте. Данные из актуального патча.\n\n" +
        "Нажми «Старт» внизу или кнопку «Играть», чтобы начать.");
    await bot.SetMyShortDescription("Квиз по Dota 2: 10 вопросов, узнай свой уровень от Нубика до Гения.");
    await bot.SetMyCommands([new Telegram.Bot.Types.BotCommand { Command = "start", Description = "Начать игру" }]);
    if (miniAppUrl is not null)
        await bot.SetChatMenuButton(menuButton: new Telegram.Bot.Types.MenuButtonWebApp
        {
            Text = "Играть",
            WebApp = new Telegram.Bot.Types.WebAppInfo { Url = miniAppUrl },
        });
    Console.WriteLine(quizBot.AdminChatId is null
        ? "ADMIN_CHAT_ID не задан: жалобы на вопросы пишутся только в logs/reports-*.jsonl (узнать свой id: /id в боте)."
        : $"Жалобы на вопросы приходят в чат {quizBot.AdminChatId}.");
    Console.WriteLine($"@{me.Username} запущен." + (miniAppUrl is null ? " Mini App не подключён (нет MINIAPP_URL)." : $" Mini App: {miniAppUrl}"));
}

// Web server for the Mini App.
var builder = WebApplication.CreateBuilder(args);
// Render tells the port through PORT and needs us on all interfaces.
var port = Environment.GetEnvironmentVariable("PORT");
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("MINIAPP_LISTEN")
    ?? (port is null ? "http://localhost:5080" : $"http://0.0.0.0:{port}"));
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddOutputCache();
var app = builder.Build();
app.UseOutputCache();
app.UseDefaultFiles();
app.UseStaticFiles();
MiniApi.Map(app, () => state, () => quizBot, token);

// Telegram webhook. The secret header proves the request comes from Telegram, not from someone who found the URL.
app.MapPost("/api/telegram", async (HttpRequest req) =>
{
    if (quizBot is null || req.Headers["X-Telegram-Bot-Api-Secret-Token"] != webhookSecret) return Results.Unauthorized();
    var update = await System.Text.Json.JsonSerializer.DeserializeAsync<Telegram.Bot.Types.Update>(req.Body, JsonBotAPI.Options);
    if (update is null) return Results.BadRequest();
    // Answer Telegram at once; drawing a card takes a moment and Telegram would retry a slow request.
    _ = Task.Run(async () =>
    {
        try { await quizBot.HandleUpdate(update); }
        catch (Exception ex) { Console.WriteLine($"Ошибка обработки сообщения: {ex.Message}"); }
    });
    return Results.Ok();
});

// Hero builds need one API call per hero, so they load in the background (first run ~3 minutes).
_ = Task.Run(() => data.LoadBuildsAsync(http, cts.Token));

// New patch: OpenDota updates its constants, we pick them up within 6 hours.
_ = Task.Run(async () =>
{
    using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
    while (await timer.WaitForNextTickAsync(cts.Token))
    {
        try
        {
            var fresh = await DotaData.LoadAsync(http);
            foreach (var (id, build) in state.Data.Builds) fresh.Builds[id] = build;
            var errors = new List<string>();
            state = MakeState(fresh, errors);
            foreach (var e in errors) Console.WriteLine($"Ситуация пропущена: {e}");
            if (quizBot is not null) quizBot.Generator = state.Generator;
            Console.WriteLine($"Данные обновлены, патч {fresh.Patch}");
            await fresh.LoadBuildsAsync(http, cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.WriteLine($"Не удалось обновить данные: {ex.Message}");
        }
    }
});

Console.WriteLine($"Веб-приложение: {app.Urls.FirstOrDefault() ?? "http://localhost:5080"}. Ctrl+C — остановить.");
await app.StartAsync(cts.Token);
if (useWebhook && quizBot is not null)
{
    await quizBot.Client.SetWebhook($"{miniAppUrl}/api/telegram", secretToken: webhookSecret, cancellationToken: cts.Token);
    Console.WriteLine($"Webhook: {miniAppUrl}/api/telegram");
}
await app.WaitForShutdownAsync(cts.Token);
return 0;
