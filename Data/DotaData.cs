using System.Collections.Concurrent;
using System.Text.Json;

namespace DotaQuizBot.Data;

public record Hero(
    int Id,
    string Name,
    string LocalizedName,
    string PrimaryAttr,
    string AttackType,
    int AttackRange,
    string Img,
    int MoveSpeed,
    int BaseStr,
    int BaseAgi,
    int BaseInt)
{
    public string Key => Name.Replace("npc_dota_hero_", "");

    // 400x250 portrait instead of the 256x144 default.
    public string ImgUrl => $"{DotaData.CdnBase}/apps/dota2/images/dota_react/heroes/crops/{Key}.png";
}

public record Item(
    int Id,
    string? Dname,
    int? Cost,
    string? Qual,
    string? Img,
    string[]? Components,
    JsonElement? Cd,
    JsonElement? Mc,
    JsonElement? Attrib)
{
    public string Key { get; init; } = "";
    public string ImgUrl => DotaData.CdnBase + Img;

    // "cd" and "mc" are numbers, or false when the item has none.
    public int? Cooldown => Cd is { ValueKind: JsonValueKind.Number } c && c.GetDouble() > 0 ? (int)c.GetDouble() : null;
    public int? ManaCost => Mc is { ValueKind: JsonValueKind.Number } m && m.GetDouble() > 0 ? (int)m.GetDouble() : null;

    // Shown bonuses, e.g. ("Strength", 10) from "+ {value} Strength".
    public List<(string Label, string Value)> Stats =>
        Attrib is { ValueKind: JsonValueKind.Array } a
            ? a.EnumerateArray()
                .Where(x => x.TryGetProperty("display", out var d) && d.ValueKind == JsonValueKind.String
                            && d.GetString()!.StartsWith("+ {value}")
                            && x.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String
                            && double.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out _))
                .Select(x => (x.GetProperty("display").GetString()!.Replace("+ {value}", "").Trim(), x.GetProperty("value").GetString()!))
                .ToList()
            : [];
}

public record Ability(
    string Key, string Name, string HeroName, string Img,
    string? BkbPierce, string? DamageType, string? Dispellable,
    string? Desc, int[]? Damage, double[]? Cooldown, int[]? ManaCost)
{
    public string ImgUrl => DotaData.CdnBase + Img;
}

public record PatchInfo(string Name, DateTime Date);

// Snapshot of game constants from the OpenDota API (https://docs.opendota.com, source: github.com/odota/dotaconstants).
public class DotaData
{
    public const string CdnBase = "https://cdn.cloudflare.steamstatic.com";
    const string ApiBase = "https://api.opendota.com/api/";
    static readonly string CacheDir = Path.Combine(AppContext.BaseDirectory, "cache");
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public required string Patch { get; init; }
    public required List<Hero> Heroes { get; init; }
    public required List<Item> ShopItems { get; init; }
    public required List<Ability> Abilities { get; init; }

    public Dictionary<string, Hero> HeroByKey => _heroByKey ??= Heroes.ToDictionary(h => h.Key);
    public Dictionary<string, Item> ItemByKey => _itemByKey ??= ShopItems.ToDictionary(i => i.Key);
    Dictionary<string, Hero>? _heroByKey;
    Dictionary<string, Item>? _itemByKey;

    // Popular core items per hero id; filled in the background (one API call per hero).
    public ConcurrentDictionary<int, List<Item>> Builds { get; } = new();

    public static async Task<DotaData> LoadAsync(HttpClient http)
    {
        var heroes = await Fetch<Dictionary<string, Hero>>(http, "constants/heroes", "heroes");
        var items = await Fetch<Dictionary<string, Item>>(http, "constants/items", "items");
        var patches = await Fetch<List<PatchInfo>>(http, "constants/patch", "patch");
        var heroAbilities = await Fetch<Dictionary<string, HeroAbilities>>(http, "constants/hero_abilities", "hero_abilities");
        var abilities = await Fetch<Dictionary<string, JsonElement>>(http, "constants/abilities", "abilities");

        var heroByName = heroes.Values.ToDictionary(h => h.Name);

        var shopItems = items
            .Where(kv => !kv.Key.StartsWith("recipe_")
                         && kv.Value.Cost > 0
                         && kv.Value.Qual is not null // neutral and event items have no quality
                         && !string.IsNullOrEmpty(kv.Value.Dname)
                         && !string.IsNullOrEmpty(kv.Value.Img))
            .Select(kv => kv.Value with { Key = kv.Key })
            .DistinctBy(i => i.Dname) // Dagon 1..5 etc.
            .ToList();

        var abilityList = new List<Ability>();
        foreach (var (heroKey, ha) in heroAbilities)
        {
            if (!heroByName.TryGetValue(heroKey, out var hero)) continue;
            foreach (var key in ha.Abilities)
            {
                if (!abilities.TryGetValue(key, out var a)) continue;
                var name = Str(a, "dname");
                var img = Str(a, "img");
                if (name is null || img is null) continue;
                abilityList.Add(new Ability(key, name, hero.LocalizedName, img,
                    Str(a, "bkbpierce"), Str(a, "dmg_type"), Str(a, "dispellable"), Str(a, "desc"), Damage(a),
                    Numbers(a, "cd"), Numbers(a, "mc")?.Select(x => (int)x).ToArray()));
            }
        }

        return new DotaData
        {
            Patch = patches.Last().Name,
            Heroes = heroes.Values.ToList(),
            ShopItems = shopItems,
            Abilities = abilityList,
        };
    }

    // Slow on purpose: the free OpenDota API allows 60 calls a minute. Cached for a week.
    public async Task LoadBuildsAsync(HttpClient http, CancellationToken ct)
    {
        var byId = ShopItems.ToDictionary(i => i.Id);
        foreach (var hero in Heroes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var name = $"builds/{hero.Id}";
                var cached = Path.Combine(CacheDir, name + ".json");
                var fresh = File.Exists(cached) && File.GetLastWriteTimeUtc(cached) > DateTime.UtcNow.AddDays(-30);
                var pop = fresh
                    ? JsonSerializer.Deserialize<ItemPopularity>(await File.ReadAllTextAsync(cached, ct), Json)!
                    : await Fetch<ItemPopularity>(http, $"heroes/{hero.Id}/itemPopularity", name);
                if (!fresh) await Task.Delay(1100, ct);

                // Core items: most bought mid and late game items that cost at least 1500.
                var core = pop.MidGameItems.Concat(pop.LateGameItems)
                    .GroupBy(kv => int.Parse(kv.Key)).Select(g => (Id: g.Key, Count: g.Sum(kv => kv.Value)))
                    .OrderByDescending(x => x.Count)
                    .Select(x => byId.GetValueOrDefault(x.Id)).OfType<Item>()
                    .Where(i => i.Cost >= 1500)
                    .Take(14).ToList();
                // Drop parts of bigger items in the same build (Yasha and Kaya next to Yasha & Kaya).
                core = core.Where(i => !core.Any(o => o.Components?.Contains(i.Key) == true)).Take(6).ToList();
                if (core.Count == 6) Builds[hero.Id] = core;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"Сборка {hero.LocalizedName} не загрузилась: {ex.Message}");
            }
        }
        Console.WriteLine($"Сборки загружены: {Builds.Count} героев");
    }

    // Some fields are "Yes"/"No" strings, but [] when empty, so read them by hand.
    static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Per-level values of the "damage" attribute, e.g. ["360","525","690"].
    static int[]? Damage(JsonElement a)
    {
        if (!a.TryGetProperty("attrib", out var attrib) || attrib.ValueKind != JsonValueKind.Array) return null;
        foreach (var at in attrib.EnumerateArray())
        {
            var k = Str(at, "key") ?? "";
            // "damage", or a named hit like "laser_damage"; not per-second, bonus or percent values.
            var isHit = k == "damage" || (k.EndsWith("_damage") && !new[] { "per", "bonus", "pct", "scepter", "splash", "tick", "max", "min" }.Any(k.Contains));
            if (!isHit || !at.TryGetProperty("value", out var v) || v.ValueKind != JsonValueKind.Array) continue;
            var values = v.EnumerateArray().Select(x => int.TryParse(x.GetString(), out var n) ? n : 0).ToArray();
            return values.All(n => n > 0) ? values : null;
        }
        return null;
    }

    // "cd": "95", ["70","60","50"] or 110: always returned as per-level values.
    static double[]? Numbers(JsonElement a, string prop)
    {
        if (!a.TryGetProperty(prop, out var v)) return null;
        var raw = v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetRawText() : x.GetString()).ToList(),
            JsonValueKind.Number => [v.GetRawText()],
            JsonValueKind.String => [v.GetString()],
            _ => [],
        };
        var nums = raw.Select(x => double.TryParse(x, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray();
        return nums.Length > 0 && nums.All(n => n > 0) ? nums : null;
    }

    // Download fresh data; if the API is down, fall back to the last saved copy.
    static async Task<T> Fetch<T>(HttpClient http, string path, string cacheName)
    {
        var cacheFile = Path.Combine(CacheDir, cacheName + ".json");
        string raw;
        try
        {
            raw = await http.GetStringAsync(ApiBase + path);
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            await File.WriteAllTextAsync(cacheFile, raw);
        }
        catch (Exception ex) when (File.Exists(cacheFile))
        {
            Console.WriteLine($"OpenDota недоступен ({ex.Message}), беру кэш {cacheName}.json");
            raw = await File.ReadAllTextAsync(cacheFile);
        }
        return JsonSerializer.Deserialize<T>(raw, Json)!;
    }

    record HeroAbilities(string[] Abilities);

    record ItemPopularity(Dictionary<string, int> MidGameItems, Dictionary<string, int> LateGameItems);
}
