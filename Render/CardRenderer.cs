using DotaQuizBot.Quiz;
using SkiaSharp;

namespace DotaQuizBot.Render;

// Draws 1280x720 PNG cards. Valve icons are tiny (items are 88x64), so instead of sending them
// raw (Telegram stretches them into a blurry mess) we place them, smoothly scaled, on a designed card.
public static class CardRenderer
{
    const int W = 1280, H = 720, M = 48;

    static readonly SKColor Bg1 = SKColor.Parse("#0b0f17"), Bg2 = SKColor.Parse("#182033");
    static readonly SKColor Panel = SKColor.Parse("#1a2234"), Border = SKColor.Parse("#2c3852");
    static readonly SKColor TextC = SKColor.Parse("#eef1f6"), Muted = SKColor.Parse("#8c97ad");
    static readonly SKColor Accent = SKColor.Parse("#e5483b");
    static readonly SKColor Green = SKColor.Parse("#3ecf6e"), Red = SKColor.Parse("#ef4b4b");
    static readonly SKColor Yellow = SKColor.Parse("#f2c14e"), Blue = SKColor.Parse("#4ea1ff");
    static readonly SKColor[] ArrowColors = [SKColor.Parse("#4ea1ff"), SKColor.Parse("#ffa23e"), SKColor.Parse("#c084fc"), SKColor.Parse("#2dd4bf")];

    static readonly SKTypeface Regular = Face(SKFontStyleWeight.Normal);
    static readonly SKTypeface Bold = Face(SKFontStyleWeight.Bold);
    static readonly SKSamplingOptions Smooth = new(SKCubicResampler.Mitchell);

    // Segoe UI on Windows, DejaVu Sans on the Linux server (Dockerfile installs it; both have Cyrillic).
    // FromFamilyName returns some fallback font instead of null, so check which family we really got.
    static SKTypeface Face(SKFontStyleWeight weight) =>
        new[] { "Segoe UI", "DejaVu Sans" }
            .Select(f => (Family: f, Face: SKTypeface.FromFamilyName(f, weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright)))
            .FirstOrDefault(x => x.Face?.FamilyName == x.Family).Face
        ?? SKTypeface.Default;

    public static string DifficultyName(Difficulty d) => d switch
    {
        Difficulty.Easy => "ЛЁГКИЙ", Difficulty.Medium => "СРЕДНИЙ", _ => "СЛОЖНЫЙ",
    };

    static SKColor DifficultyColor(Difficulty d) => d switch
    {
        Difficulty.Easy => Green, Difficulty.Medium => Yellow, _ => Red,
    };

    // history: results of already answered questions (true = correct).
    public static async Task<byte[]> QuestionCard(Question q, int index, int total, IReadOnlyList<bool> history)
    {
        var images = new List<SKImage?>();
        foreach (var url in q.Visual.Images ?? []) images.Add(await ImageCache.GetAsync(url));

        return Draw(c =>
        {
            Background(c);
            Header(c, $"ВОПРОС {index + 1} / {total}", DifficultyName(q.Difficulty), DifficultyColor(q.Difficulty));
            Progress(c, total, index, history);

            var area = new SKRect(M, 132, W - M, 664);
            switch (q.Visual.Kind)
            {
                case VisualKind.Single: Single(c, images[0], area, q.Visual.Labels?.FirstOrDefault()); break;
                case VisualKind.Versus: Versus(c, images, q.Visual.Labels, area); break;
                case VisualKind.Grid: Grid(c, images, q.Visual.Labels, area); break;
                case VisualKind.Quote: Quote(c, q.Visual.Quote!, area); break;
                case VisualKind.Map: MapCard(c, q.Visual.Map!, area); break;
                default: TextCard(c, q.Text, area); break;
            }

            Text(c, $"{q.Category.ToUpperInvariant()}  ·  ПАТЧ {q.Patch}", M, H - 22, 17, Muted, Regular);
        });
    }

    // Just the map, square, for the Mini App (legend and options are HTML there).
    public static byte[] MapImage(MapScene scene, int size = 1000)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        surface.Canvas.Clear(SKColors.Transparent);
        MapRenderer.Draw(surface.Canvas, scene, new SKRect(2, 2, size - 2, size - 2), ArrowColors);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static byte[] ResultCard(int score, int max, int correct, int total, string level, IReadOnlyList<bool> history, string patch)
    {
        var percent = max == 0 ? 0 : score * 100 / max;
        var color = percent switch { < 40 => Red, < 60 => Yellow, < 80 => Blue, _ => Green };
        return Draw(c =>
        {
            Background(c);
            Header(c, "ИТОГ ТЕСТА", $"ПАТЧ {patch}", Muted);
            Progress(c, total, total, history);

            // Score ring.
            var center = new SKPoint(330, 410);
            const float r = 170;
            using var track = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 28, Color = Panel };
            c.DrawCircle(center, r, track);
            using var arc = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 28, Color = color, StrokeCap = SKStrokeCap.Round };
            using var path = new SKPath();
            path.AddArc(new SKRect(center.X - r, center.Y - r, center.X + r, center.Y + r), -90, Math.Max(1, 360f * percent / 100));
            c.DrawPath(path, arc);
            Text(c, $"{percent}%", center.X, center.Y + 26, 84, TextC, Bold, SKTextAlign.Center);
            Text(c, "от максимума", center.X, center.Y + 70, 22, Muted, Regular, SKTextAlign.Center);

            const float x = 610;
            Text(c, "ТВОЙ УРОВЕНЬ", x, 250, 24, Muted, Bold);
            Text(c, level, x, 340, 88, color, Bold);
            Text(c, $"Верных ответов: {correct} из {total}", x, 430, 34, TextC, Regular);
            Text(c, $"Очки: {score} из {max}", x, 485, 34, TextC, Regular);
            Text(c, "Подсказка даёт половину очков", x, 560, 22, Muted, Regular);
        });
    }

    // ---------- layout pieces ----------

    static byte[] Draw(Action<SKCanvas> paint)
    {
        using var surface = SKSurface.Create(new SKImageInfo(W, H));
        paint(surface.Canvas);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    static void Background(SKCanvas c)
    {
        using var p = new SKPaint
        {
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(W, H), [Bg1, Bg2], SKShaderTileMode.Clamp),
        };
        c.DrawRect(0, 0, W, H, p);
        // Soft red glow in the corner.
        using var glow = new SKPaint
        {
            Shader = SKShader.CreateRadialGradient(new SKPoint(W, 0), 520, [Accent.WithAlpha(60), SKColors.Transparent], SKShaderTileMode.Clamp),
        };
        c.DrawRect(0, 0, W, H, glow);
    }

    static void Header(SKCanvas c, string center, string chip, SKColor chipColor)
    {
        using var mark = new SKPaint { IsAntialias = true, Color = Accent };
        c.DrawRoundRect(new SKRect(M, 34, M + 16, 50), 4, 4, mark);
        Text(c, "DOTA 2  КВИЗ", M + 30, 52, 26, TextC, Bold);
        Text(c, center, W / 2f, 52, 24, Muted, Bold, SKTextAlign.Center);

        using var font = new SKFont(Bold, 20);
        var w = font.MeasureText(chip) + 36;
        var rect = new SKRect(W - M - w, 26, W - M, 60);
        using var bg = new SKPaint { IsAntialias = true, Color = chipColor.WithAlpha(40) };
        using var border = new SKPaint { IsAntialias = true, Color = chipColor, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
        c.DrawRoundRect(rect, 17, 17, bg);
        c.DrawRoundRect(rect, 17, 17, border);
        Text(c, chip, rect.MidX, 50, 20, chipColor, Bold, SKTextAlign.Center);
    }

    static void Progress(SKCanvas c, int total, int current, IReadOnlyList<bool> history)
    {
        const float gap = 8, y = 84, h = 8;
        var segW = (W - 2 * M - gap * (total - 1)) / total;
        using var p = new SKPaint { IsAntialias = true };
        for (var i = 0; i < total; i++)
        {
            p.Color = i < history.Count ? (history[i] ? Green : Red)
                : i == current ? TextC
                : Panel;
            var x = M + i * (segW + gap);
            c.DrawRoundRect(new SKRect(x, y, x + segW, y + h), 4, 4, p);
        }
    }

    static void Single(SKCanvas c, SKImage? img, SKRect area, string? label)
    {
        var box = new SKRect(area.MidX - 380, area.Top + 10, area.MidX + 380, area.Bottom - (label is null ? 10 : 60));
        var pic = Picture(c, img, box, maxScale: 5);
        if (label is not null) Text(c, label, area.MidX, pic.Bottom + 50, 30, TextC, Bold, SKTextAlign.Center);
    }

    static void Versus(SKCanvas c, List<SKImage?> images, List<string>? labels, SKRect area)
    {
        var half = (area.Width - 140) / 2;
        for (var i = 0; i < 2; i++)
        {
            var left = i == 0 ? area.Left : area.Right - half;
            var pic = Picture(c, images.ElementAtOrDefault(i), new SKRect(left, area.Top + 20, left + half, area.Bottom - 70), maxScale: 4.5f);
            if (labels?.ElementAtOrDefault(i) is { } l) Text(c, l, left + half / 2, pic.Bottom + 52, 30, TextC, Bold, SKTextAlign.Center);
        }
        var mid = new SKPoint(area.MidX, area.MidY - 30);
        using var circle = new SKPaint { IsAntialias = true, Color = Accent };
        c.DrawCircle(mid, 44, circle);
        Text(c, "VS", mid.X, mid.Y + 12, 34, SKColors.White, Bold, SKTextAlign.Center);
    }

    static void Grid(SKCanvas c, List<SKImage?> images, List<string>? labels, SKRect area)
    {
        var cols = Math.Min(images.Count, 3);
        var rows = (images.Count + cols - 1) / cols;
        const float gap = 28;
        var cellW = Math.Min(images.Count <= 2 ? 480 : 330, (area.Width - gap * (cols - 1)) / cols);
        var cellH = Math.Min(cellW * 0.73f + (labels is null ? 0 : 40), (area.Height - gap * (rows - 1)) / rows);
        var startX = area.MidX - (cols * cellW + (cols - 1) * gap) / 2;
        var startY = area.MidY - (rows * cellH + (rows - 1) * gap) / 2;
        for (var i = 0; i < images.Count; i++)
        {
            var x = startX + (i % cols) * (cellW + gap);
            var y = startY + (i / cols) * (cellH + gap);
            var picH = cellH - (labels is null ? 0 : 40);
            Picture(c, images[i], new SKRect(x, y, x + cellW, y + picH), maxScale: 4);
            if (labels?.ElementAtOrDefault(i) is { } l) Text(c, l, x + cellW / 2, y + cellH - 8, 22, TextC, Bold, SKTextAlign.Center);
        }
    }

    static void Quote(SKCanvas c, string quote, SKRect area)
    {
        var box = new SKRect(area.Left + 60, area.Top + 20, area.Right - 60, area.Bottom - 10);
        RoundPanel(c, box);
        using var bar = new SKPaint { IsAntialias = true, Color = Accent };
        c.DrawRoundRect(new SKRect(box.Left, box.Top, box.Left + 8, box.Bottom), 4, 4, bar);
        Text(c, "ОПИСАНИЕ СПОСОБНОСТИ", box.Left + 60, box.Top + 60, 22, Muted, Bold);
        var size = quote.Length > 380 ? 26 : quote.Length > 220 ? 30 : 36;
        Paragraph(c, quote, new SKRect(box.Left + 60, box.Top + 90, box.Right - 50, box.Bottom - 30), size, TextC, Regular, center: false);
    }

    static void TextCard(SKCanvas c, string text, SKRect area)
    {
        var box = new SKRect(area.Left + 60, area.Top + 20, area.Right - 60, area.Bottom - 10);
        RoundPanel(c, box);
        var size = text.Length > 260 ? 30 : text.Length > 140 ? 36 : 44;
        Paragraph(c, text, new SKRect(box.Left + 50, box.Top + 40, box.Right - 50, box.Bottom - 30), size, TextC, Bold, center: true);
    }

    // ---------- map ----------

    static void MapCard(SKCanvas c, MapScene scene, SKRect area)
    {
        var size = area.Height;
        var mapRect = new SKRect(area.Left, area.Top, area.Left + size, area.Top + size);
        MapRenderer.Draw(c, scene, mapRect, ArrowColors);

        // Legend and options on the right.
        var x = mapRect.Right + 44;
        var y = area.Top + 26;
        Text(c, "НА КАРТЕ", x, y, 20, Muted, Bold);
        y += 42;
        LegendDot(c, x, y, Green, "Ты"); LegendDot(c, x + 140, y, Blue, "Союзники"); LegendDot(c, x + 330, y, Red, "Враги");
        y += 42;
        if (scene.Wards is { Count: > 0 }) { LegendDot(c, x, y, Yellow, "Вард"); y += 42; }
        if (scene.Missing > 0)
        {
            Text(c, $"Не видно на карте: {scene.Missing} {Plural(scene.Missing)}", x, y + 6, 24, Red, Bold);
            y += 46;
        }

        y += 10;
        Text(c, "КУДА ИДТИ?", x, y, 20, Muted, Bold);
        y += 22;
        for (var i = 0; i < scene.Arrows.Count; i++)
        {
            var color = ArrowColors[i % ArrowColors.Length];
            using var dot = new SKPaint { IsAntialias = true, Color = color };
            c.DrawCircle(x + 20, y + 26, 20, dot);
            Text(c, ((char)('A' + i)).ToString(), x + 20, y + 35, 24, SKColors.White, Bold, SKTextAlign.Center);
            var used = Paragraph(c, scene.Arrows[i].Text, new SKRect(x + 56, y + 8, W - M, y + 200), 24, TextC, Regular, center: false, valign: false);
            y += Math.Max(56, used + 22);
        }
    }

    static string Plural(int n) => n == 1 ? "враг" : n < 5 ? "врага" : "врагов";

    static void LegendDot(SKCanvas c, float x, float y, SKColor color, string label)
    {
        using var p = new SKPaint { IsAntialias = true, Color = color };
        c.DrawCircle(x + 9, y - 8, 9, p);
        Text(c, label, x + 26, y, 22, TextC, Regular);
    }

    // ---------- primitives ----------

    static void RoundPanel(SKCanvas c, SKRect box)
    {
        using var fill = new SKPaint { IsAntialias = true, Color = Panel.WithAlpha(230) };
        using var border = new SKPaint { IsAntialias = true, Color = Border, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
        c.DrawRoundRect(box, 22, 22, fill);
        c.DrawRoundRect(box, 22, 22, border);
    }

    // Draws an icon scaled to fit the box (but not more than maxScale), with shadow and border.
    static SKRect Picture(SKCanvas c, SKImage? img, SKRect box, float maxScale)
    {
        if (img is null)
        {
            RoundPanel(c, box);
            Text(c, "?", box.MidX, box.MidY + 30, 90, Muted, Bold, SKTextAlign.Center);
            return box;
        }
        var scale = Math.Min(maxScale, Math.Min(box.Width / img.Width, box.Height / img.Height));
        var w = img.Width * scale;
        var h = img.Height * scale;
        var dest = new SKRect(box.MidX - w / 2, box.MidY - h / 2, box.MidX + w / 2, box.MidY + h / 2);
        var radius = Math.Min(w, h) * 0.06f;

        using (var shadow = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(150), ImageFilter = SKImageFilter.CreateBlur(18, 18) })
            c.DrawRoundRect(new SKRect(dest.Left, dest.Top + 10, dest.Right, dest.Bottom + 10), radius, radius, shadow);

        c.Save();
        using (var clip = new SKRoundRect(dest, radius)) c.ClipRoundRect(clip, antialias: true);
        c.DrawImage(img, dest, Smooth);
        c.Restore();

        using var border = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(40), Style = SKPaintStyle.Stroke, StrokeWidth = 3 };
        c.DrawRoundRect(dest, radius, radius, border);
        return dest;
    }

    public static void Text(SKCanvas c, string text, float x, float y, float size, SKColor color, SKTypeface face,
        SKTextAlign align = SKTextAlign.Left)
    {
        using var font = new SKFont(face, size) { Subpixel = true, Edging = SKFontEdging.SubpixelAntialias };
        using var paint = new SKPaint { IsAntialias = true, Color = color };
        c.DrawText(text, x, y, align, font, paint);
    }

    // Word-wrapped text; shrinks the font until it fits. Returns used height.
    static float Paragraph(SKCanvas c, string text, SKRect box, float size, SKColor color, SKTypeface face, bool center, bool valign = true)
    {
        while (true)
        {
            using var font = new SKFont(face, size);
            var lines = Wrap(text, font, box.Width);
            var lineH = size * 1.32f;
            var height = lines.Count * lineH;
            if (height <= box.Height || size <= 16)
            {
                var y = (valign ? box.Top + (box.Height - height) / 2 : box.Top) + size;
                foreach (var line in lines)
                {
                    Text(c, line, center ? box.MidX : box.Left, y, size, color, face, center ? SKTextAlign.Center : SKTextAlign.Left);
                    y += lineH;
                }
                return height;
            }
            size -= 2;
        }
    }

    static List<string> Wrap(string text, SKFont font, float maxWidth)
    {
        var lines = new List<string>();
        foreach (var para in text.Split('\n'))
        {
            var line = "";
            foreach (var word in para.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (font.MeasureText(candidate) > maxWidth && line.Length > 0)
                {
                    lines.Add(line);
                    line = word;
                }
                else line = candidate;
            }
            lines.Add(line);
        }
        return lines;
    }
}
