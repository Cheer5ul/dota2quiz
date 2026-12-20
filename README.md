# 🎮 Dota 2 Quiz Bot

Telegram-бот и Mini App: проверь, насколько хорошо ты знаешь Доту. **10 вопросов** от лёгких к очень сложным, в конце твой уровень: от 🐣 Нубика до 🧠 Гения.

Вопросы собираются из данных **актуального патча** (сейчас 7.42) через [OpenDota API](https://docs.opendota.com), а ситуации на карте бот рисует сам.

<p align="center">
  <img src="docs/screenshots/main.png" width="560" alt="Бот в Telegram">
</p>

## Как выглядит

Играть можно в **Mini App** (приложение внутри Telegram) или **прямо в чате**.

<table>
  <tr>
    <td align="center"><img src="docs/screenshots/q2.jpg" width="230"><br><sub>Mini App на телефоне: чья сборка?</sub></td>
    <td align="center"><img src="docs/screenshots/q3.png" width="300"><br><sub>Ситуация на карте</sub></td>
    <td align="center"><img src="docs/screenshots/q1.png" width="260"><br><sub>Игра в чате</sub></td>
  </tr>
</table>

<table>
  <tr>
    <td align="center"><img src="docs/screenshots/r3.png" width="300"><br><sub>Итог в Mini App</sub></td>
    <td align="center"><img src="docs/screenshots/r1.png" width="260"><br><sub>Итог в чате</sub></td>
    <td align="center"><img src="docs/screenshots/r2.jpg" width="300"><br><sub>Карточка результата</sub></td>
  </tr>
</table>

## Какие вопросы

| | Примеры |
|---|---|
| 🟢 Лёгкие | предмет по картинке, атрибут героя, что дороже |
| 🟡 Средние | цена предмета, чья способность, чья сборка, пробивает ли BKB |
| 🔴 Сложные | «убьёт ли комбо» без подсказки урона, кулдауны и мана по уровням, герой по описанию |
| 🗺 Ситуации | 100+ ручных вопросов: карта со стрелками, контрпики, тактика |

Очки: 100 / 200 / 300 за лёгкий / средний / сложный. Подсказка даёт половину.

## Запуск

Нужен [.NET 10](https://dotnet.microsoft.com/download) и токен бота от [@BotFather](https://t.me/BotFather).

**1. Один раз сохрани токен** (не коммить его в репозиторий):

```powershell
[Environment]::SetEnvironmentVariable('TELEGRAM_BOT_TOKEN', 'сюда_токен', 'User')
```

**2. Запусти:**

```powershell
powershell -ExecutionPolicy Bypass -File .\start.ps1
```

Скрипт откроет HTTPS-туннель (Telegram пускает Mini App только по HTTPS) и запустит бота. Порядок: [Tailscale Funnel](https://tailscale.com/kb/1223/funnel) с постоянным адресом, если установлен, иначе Cloudflare quick tunnel, иначе localhost.run.

**3.** Открой бота в Telegram и нажми **Старт** или **Играть**.

Другие режимы:

```powershell
dotnet run              # только бот в чате, без Mini App (если не задан MINIAPP_URL)
dotnet run -- --dry     # самопроверка: 300 тестов, превью карточек в preview/
dotnet run -- --reports # жалобы игроков «🚩 Ошибка в вопросе», сгруппированные по вопросам
```

Без токена запускается только веб-приложение на http://localhost:5080, его можно открыть в браузере.

## Хостинг на Render (бесплатно)

Бот работает в Docker на бесплатном тарифе [Render](https://render.com). Render сам даёт HTTPS-адрес `https://<имя>.onrender.com`, бот принимает сообщения через webhook.

1. Залей проект на GitHub.
2. На Render: **New → Blueprint**, выбери репозиторий. Render прочитает `render.yaml` и спросит две переменные:
   - `TELEGRAM_BOT_TOKEN` — токен от @BotFather;
   - `ADMIN_CHAT_ID` — твой id, куда придут жалобы на вопросы (узнать: `/id` в боте).
3. Дождись первой сборки, это 5–7 минут: внутри образа скачиваются данные патча. В логах появится `Webhook: https://…/api/telegram`.

Каждый `git push` в `main` пересобирает бота сам.

Что важно знать:
- Бесплатный сервер **засыпает через 15 минут** без запросов. Первое сообщение после сна ждёт до минуты, дальше всё быстро.
- После сна диск очищается: логи `logs/` пропадают. Жалобы на вопросы не теряются, они приходят тебе в Telegram.
- Не запускай бота одновременно на компьютере и на Render. Локальный запуск снимает webhook, и Render перестаёт получать сообщения до своего перезапуска (в Render: Manual Deploy → Restart service).

Свой Docker без Render:

```powershell
docker build -t dota-quiz-bot .
docker run -p 8080:8080 -e PORT=8080 -e TELEGRAM_BOT_TOKEN=... -e MINIAPP_URL=https://твой-домен -e WEBHOOK=1 dota-quiz-bot
```

## Как устроено

```
Data/      загрузка данных OpenDota, кэш в cache/
Quiz/      генератор вопросов, ситуации, очки и уровни
Render/    картинки вопросов и карты (SkiaSharp)
Bot/       Telegram-бот и логи ответов
Web/       API для Mini App, проверка подписи Telegram
wwwroot/   Mini App: HTML + CSS + JS без сборки
Data/      situations.json — ручные вопросы
```

- Данные патча обновляются раз в 6 часов: вышел патч, и вопросы сами обновились.
- Ответы и итоги пишутся в `logs/*.jsonl`. По ним видно, какие вопросы слишком лёгкие. Папка в `.gitignore`: там Telegram-id игроков.
- Кнопка «🚩 Ошибка в вопросе» в Mini App и в чате: жалоба пишется в `logs/reports-*.jsonl` и приходит в чат `ADMIN_CHAT_ID`.
- Состояние игр хранится в памяти, базы данных пока нет.

## Добавить свою ситуацию

Открой `Data/situations.json` и допиши запись. Точки на карте задаются именами (`dire_top_t1`, `rad_jungle`, полный список в `Render/MapScene.cs`) или координатами `"x,y"` от 0 до 100. Карту и стрелки бот нарисует сам. Проверка: `dotnet run -- --dry`.

---

<sub>

**Авторские права и сторонние материалы**

© Автор проекта. Все права защищены. Код и вопросы (`Data/situations.json`) нельзя копировать, изменять и распространять без разрешения автора.

Dota 2, названия героев, предметов и способностей, их изображения и иконки — товарные знаки и собственность [Valve Corporation](https://www.valvesoftware.com). Проект фанатский, некоммерческий, не связан с Valve и ею не одобрен.

Данные об игре: [OpenDota API](https://www.opendota.com) и [odota/dotaconstants](https://github.com/odota/dotaconstants). Изображения загружаются с CDN Steam.

Библиотеки: [Telegram.Bot](https://github.com/TelegramBots/Telegram.Bot) (MIT), [SkiaSharp](https://github.com/mono/SkiaSharp) (MIT), [.NET / ASP.NET Core](https://github.com/dotnet/aspnetcore) (MIT), [Telegram Web Apps SDK](https://core.telegram.org/bots/webapps).

</sub>
