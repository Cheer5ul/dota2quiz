using System.Globalization;

namespace DotaQuizBot.Render;

// A situation on the schematic map. Points are anchor names ("dire_top_t1") or "x,y" in 0..100,
// origin top-left, Radiant base bottom-left, Dire base top-right. The player is always Radiant.
public record MapScene(
    string You,
    List<MapArrow> Arrows,
    List<string>? Allies = null,
    List<string>? Enemies = null,
    List<string>? Wards = null,
    int Missing = 0,          // enemies not visible on the map
    List<string>? Destroyed = null); // towers that are already down

public record MapArrow(string To, string Text);

public static class MapAnchors
{
    static readonly Dictionary<string, (float X, float Y)> Radiant = new()
    {
        ["base"] = (11, 89),
        ["top_t1"] = (8, 40), ["top_t2"] = (9, 57), ["top_t3"] = (9, 74),
        ["mid_t1"] = (41, 59), ["mid_t2"] = (31, 69), ["mid_t3"] = (21, 79),
        ["bot_t1"] = (66, 92), ["bot_t2"] = (46, 91), ["bot_t3"] = (26, 91),
        ["jungle"] = (58, 74),        // safe-lane jungle, between mid and bot
        ["jungle_top"] = (25, 44),    // offlane-side jungle, between top and mid
        ["fountain"] = (4, 96),
        ["top_lane"] = (8, 26), ["bot_lane"] = (80, 92), ["mid_lane"] = (44, 56),
    };

    public static readonly Dictionary<string, (float X, float Y)> All = Build();

    static Dictionary<string, (float X, float Y)> Build()
    {
        var all = new Dictionary<string, (float, float)>();
        foreach (var (k, p) in Radiant)
        {
            all["rad_" + k] = p;
            // Dire mirrors Radiant through the map centre; Radiant top lane faces Dire bot lane.
            var mirrored = k.Replace("top", "TMP").Replace("bot", "top").Replace("TMP", "bot");
            all["dire_" + mirrored] = (100 - p.X, 100 - p.Y);
        }
        all["river_top"] = (27, 27);
        all["river_mid"] = (50, 50);
        all["river_bot"] = (73, 73);
        all["top_corner"] = (8, 8);
        all["bot_corner"] = (92, 92);
        return all;
    }

    public static bool TryResolve(string point, out (float X, float Y) p)
    {
        if (All.TryGetValue(point, out p)) return true;
        var parts = point.Split(',');
        if (parts.Length == 2
            && float.TryParse(parts[0], CultureInfo.InvariantCulture, out var x)
            && float.TryParse(parts[1], CultureInfo.InvariantCulture, out var y)
            && x is >= 0 and <= 100 && y is >= 0 and <= 100)
        {
            p = (x, y);
            return true;
        }
        return false;
    }

    public static (float X, float Y) Resolve(string point) =>
        TryResolve(point, out var p) ? p : throw new ArgumentException($"Неизвестная точка карты: {point}");

    public static IEnumerable<string> Towers => All.Keys.Where(k => k.Contains("_t"));
}
