using DotaQuizBot;
using DotaQuizBot.Bot;
using DotaQuizBot.Data;
using DotaQuizBot.Quiz;
using DotaQuizBot.Web;
using Telegram.Bot;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
var dataDir = Path.Combine(AppContext.BaseDirectory, "data");
var manualPath = Path.Combine(dataDir, "manual-questions.json");
var situationsPath = Path.Combine(dataDir, "situations.json");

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

// dotnet run -- --dry : build quizzes and preview cards without Telegram.
if (args.Contains("--dry"))
{
    await data.LoadBuildsAsync(http, cts.Token);
    if (!InitData.SelfTest()) { Console.WriteLine("Проверка подписи initData НЕ прошла"); return 1; }
    return await SelfCheck.Run(data, state.Generator, manualPath, situationErrors);
}

// Telegram bot (optional: without a token only the Mini App web server runs, handy for testing in a browser).
var token = Environment.GetEnvironmentVariable("TELEGRAM_BOT_TOKEN");
var miniAppUrl = Environment.GetEnvironmentVariable("MINIAPP_URL")?.TrimEnd('/');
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
    quizBot = new QuizBot(bot, state.Generator) { MiniAppUrl = miniAppUrl };
    quizBot.Start();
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
    Console.WriteLine($"@{me.Username} запущен." + (miniAppUrl is null ? " Mini App не подключён (нет MINIAPP_URL)." : $" Mini App: {miniAppUrl}"));
}

// Web server for the Mini App.
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("MINIAPP_LISTEN") ?? "http://localhost:5080");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddOutputCache();
var app = builder.Build();
app.UseOutputCache();
app.UseDefaultFiles();
app.UseStaticFiles();
MiniApi.Map(app, () => state, () => quizBot, token);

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
await app.RunAsync(cts.Token);
return 0;
