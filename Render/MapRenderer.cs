using SkiaSharp;

namespace DotaQuizBot.Render;

// Our own schematic Dota map: lanes, river, jungles, towers, bases. Drawn in code, so it is sharp at any
// size, costs nothing to change when Valve reshapes the map, and every situation is just data.
public static class MapRenderer
{
    static readonly SKColor Ground = SKColor.Parse("#1c261d");
    static readonly SKColor RadiantTint = SKColor.Parse("#2c4a2f"), DireTint = SKColor.Parse("#45282a");
    static readonly SKColor RadiantJungle = SKColor.Parse("#1f3a22"), DireJungle = SKColor.Parse("#3a2022");
    static readonly SKColor River = SKColor.Parse("#2f6ea3"), Lane = SKColor.Parse("#c8ac78");
    static readonly SKColor Rad = SKColor.Parse("#3ecf6e"), Dire = SKColor.Parse("#ef4b4b");
    static readonly SKColor You = SKColor.Parse("#3ecf6e"), Ally = SKColor.Parse("#4ea1ff"), Enemy = SKColor.Parse("#ef4b4b");
    static readonly SKColor Ward = SKColor.Parse("#f2c14e");

    public static void Draw(SKCanvas c, MapScene scene, SKRect rect, SKColor[] arrowColors)
    {
        var s = rect.Width / 100f;
        SKPoint P(float x, float y) => new(rect.Left + x * s, rect.Top + y * s);
        SKPoint A(string name) { var (x, y) = MapAnchors.Resolve(name); return P(x, y); }

        c.Save();
        using (var clip = new SKRoundRect(rect, 22)) c.ClipRoundRect(clip, antialias: true);

        using var fill = new SKPaint { IsAntialias = true };
        fill.Color = Ground; c.DrawRect(rect, fill);

        // Team halves split along the river diagonal.
        using (var rad = new SKPath())
        {
            rad.MoveTo(P(0, 0)); rad.LineTo(P(0, 100)); rad.LineTo(P(100, 100)); rad.Close();
            fill.Color = RadiantTint.WithAlpha(160); c.DrawPath(rad, fill);
        }
        using (var dire = new SKPath())
        {
            dire.MoveTo(P(0, 0)); dire.LineTo(P(100, 0)); dire.LineTo(P(100, 100)); dire.Close();
            fill.Color = DireTint.WithAlpha(160); c.DrawPath(dire, fill);
        }

        // Jungles: blobs of "trees".
        var rnd = new Random(7);
        foreach (var (name, color) in new[] { ("rad_jungle", RadiantJungle), ("rad_jungle_top", RadiantJungle),
                                              ("dire_jungle", DireJungle), ("dire_jungle_bot", DireJungle) })
        {
            var (jx, jy) = MapAnchors.Resolve(name);
            for (var i = 0; i < 26; i++)
            {
                var angle = rnd.NextDouble() * Math.PI * 2;
                var dist = Math.Sqrt(rnd.NextDouble()) * 11;
                fill.Color = color.WithAlpha((byte)rnd.Next(170, 255));
                c.DrawCircle(P(jx + (float)(Math.Cos(angle) * dist), jy + (float)(Math.Sin(angle) * dist)), (float)(rnd.Next(14, 26) / 10.0 * s), fill);
            }
        }

        // River.
        using (var river = new SKPath())
        using (var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 5.5f * s, Color = River.WithAlpha(210), StrokeCap = SKStrokeCap.Round })
        {
            river.MoveTo(P(2, 2));
            river.CubicTo(P(14, 26), P(36, 30), P(50, 50));
            river.CubicTo(P(64, 70), P(86, 74), P(98, 98));
            c.DrawPath(river, stroke);
        }

        // Lanes.
        using (var lane = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.6f * s, Color = Lane.WithAlpha(150), StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round })
        {
            Polyline(c, lane, P(11, 89), P(8, 80), P(8, 8), P(80, 8), P(89, 11));   // top
            Polyline(c, lane, P(11, 89), P(20, 92), P(92, 92), P(92, 20), P(89, 11)); // bot
            Polyline(c, lane, P(13, 87), P(87, 13));                                // mid
        }

        // Bases.
        Base(c, A("rad_base"), s, Rad);
        Base(c, A("dire_base"), s, Dire);

        // Towers.
        var destroyed = new HashSet<string>(scene.Destroyed ?? []);
        foreach (var tower in MapAnchors.Towers)
        {
            var p = A(tower);
            var half = 1.7f * s;
            var color = tower.StartsWith("rad") ? Rad : Dire;
            if (destroyed.Contains(tower))
            {
                using var x = new SKPaint { IsAntialias = true, Color = SKColors.Gray, StrokeWidth = 0.6f * s, Style = SKPaintStyle.Stroke };
                c.DrawLine(p.X - half, p.Y - half, p.X + half, p.Y + half, x);
                c.DrawLine(p.X - half, p.Y + half, p.X + half, p.Y - half, x);
                continue;
            }
            fill.Color = color;
            c.DrawRoundRect(new SKRect(p.X - half, p.Y - half, p.X + half, p.Y + half), 0.5f * s, 0.5f * s, fill);
            using var edge = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(160), Style = SKPaintStyle.Stroke, StrokeWidth = 0.35f * s };
            c.DrawRoundRect(new SKRect(p.X - half, p.Y - half, p.X + half, p.Y + half), 0.5f * s, 0.5f * s, edge);
        }

        CardRenderer.Text(c, "RADIANT", P(3, 98).X, P(3, 98).Y, 2.6f * s, Rad.WithAlpha(200), SKTypeface.Default);
        CardRenderer.Text(c, "DIRE", P(97, 4.5f).X, P(97, 4.5f).Y, 2.6f * s, Dire.WithAlpha(200), SKTypeface.Default, SKTextAlign.Right);

        // Arrows from the player.
        var from = A(scene.You);
        for (var i = 0; i < scene.Arrows.Count; i++)
            Arrow(c, from, A(scene.Arrows[i].To), arrowColors[i % arrowColors.Length], (char)('A' + i), s, i);

        foreach (var w in scene.Wards ?? []) Unit(c, A(w), 1.3f * s, Ward, s);
        foreach (var e in scene.Enemies ?? []) Unit(c, A(e), 1.8f * s, Enemy, s);
        foreach (var a in scene.Allies ?? []) Unit(c, A(a), 1.8f * s, Ally, s);

        // The player: bigger dot with a halo.
        using (var halo = new SKPaint { IsAntialias = true, Color = You.WithAlpha(70) })
            c.DrawCircle(from, 4.2f * s, halo);
        Unit(c, from, 2.4f * s, You, s);

        c.Restore();
        using var border = new SKPaint { IsAntialias = true, Color = SKColor.Parse("#2c3852"), Style = SKPaintStyle.Stroke, StrokeWidth = 3 };
        c.DrawRoundRect(rect, 22, 22, border);
    }

    static void Polyline(SKCanvas c, SKPaint paint, params SKPoint[] points)
    {
        using var path = new SKPath();
        path.MoveTo(points[0]);
        foreach (var p in points.Skip(1)) path.LineTo(p);
        c.DrawPath(path, paint);
    }

    static void Base(SKCanvas c, SKPoint p, float s, SKColor color)
    {
        var r = 6 * s;
        using var fill = new SKPaint { IsAntialias = true, Color = color.WithAlpha(70) };
        using var edge = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f * s };
        var rect = new SKRect(p.X - r, p.Y - r, p.X + r, p.Y + r);
        c.DrawRoundRect(rect, 2 * s, 2 * s, fill);
        c.DrawRoundRect(rect, 2 * s, 2 * s, edge);
        using var core = new SKPaint { IsAntialias = true, Color = color };
        c.DrawCircle(p, 2 * s, core);
    }

    static void Unit(SKCanvas c, SKPoint p, float r, SKColor color, float s)
    {
        using var fill = new SKPaint { IsAntialias = true, Color = color };
        using var edge = new SKPaint { IsAntialias = true, Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 0.45f * s };
        c.DrawCircle(p, r, fill);
        c.DrawCircle(p, r, edge);
    }

    static void Arrow(SKCanvas c, SKPoint from, SKPoint to, SKColor color, char label, float s, int index)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1) return;
        // Stop short of the target and start outside the player's halo.
        var ux = dx / len; var uy = dy / len;
        var start = new SKPoint(from.X + ux * 4.5f * s, from.Y + uy * 4.5f * s);
        var end = new SKPoint(to.X - ux * 2.2f * s, to.Y - uy * 2.2f * s);
        // Alternate the bend so arrows to nearby targets don't overlap.
        var bend = (index % 2 == 0 ? 1 : -1) * Math.Min(len * 0.18f, 8 * s);
        var ctrl = new SKPoint((start.X + end.X) / 2 - uy * bend, (start.Y + end.Y) / 2 + ux * bend);

        using var shadow = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.9f * s, Color = SKColors.Black.WithAlpha(120), StrokeCap = SKStrokeCap.Round };
        using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.1f * s, Color = color, StrokeCap = SKStrokeCap.Round };
        using var path = new SKPath();
        path.MoveTo(start);
        path.QuadTo(ctrl, end);
        c.DrawPath(path, shadow);
        c.DrawPath(path, line);

        // Arrow head along the curve's end tangent.
        var tx = end.X - ctrl.X; var ty = end.Y - ctrl.Y;
        var tl = MathF.Sqrt(tx * tx + ty * ty);
        tx /= tl; ty /= tl;
        var head = 3.2f * s;
        using var tip = new SKPath();
        tip.MoveTo(end.X + tx * head * 0.4f, end.Y + ty * head * 0.4f);
        tip.LineTo(end.X - tx * head - ty * head * 0.6f, end.Y - ty * head + tx * head * 0.6f);
        tip.LineTo(end.X - tx * head + ty * head * 0.6f, end.Y - ty * head - tx * head * 0.6f);
        tip.Close();
        using var headPaint = new SKPaint { IsAntialias = true, Color = color };
        c.DrawPath(tip, headPaint);

        // Letter badge in the middle of the curve.
        var mid = new SKPoint(0.25f * start.X + 0.5f * ctrl.X + 0.25f * end.X, 0.25f * start.Y + 0.5f * ctrl.Y + 0.25f * end.Y);
        using var badge = new SKPaint { IsAntialias = true, Color = color };
        using var ring = new SKPaint { IsAntialias = true, Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 0.4f * s };
        c.DrawCircle(mid, 2.9f * s, badge);
        c.DrawCircle(mid, 2.9f * s, ring);
        CardRenderer.Text(c, label.ToString(), mid.X, mid.Y + 1.15f * s, 3.3f * s, SKColors.White, SKTypeface.Default, SKTextAlign.Center);
    }
}
