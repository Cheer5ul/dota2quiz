using System.Text.RegularExpressions;
using DotaQuizBot.Data;

namespace DotaQuizBot.Quiz;

// Builds questions from live game data, so they follow every patch with no manual edits.
public class QuestionGenerator(DotaData data, List<Question> manual, List<Question> situations)
{
    readonly Random _rnd = Random.Shared;

    public string Patch => data.Patch;

    static readonly Dictionary<string, string> Attrs = new()
    {
        ["str"] = "Сила", ["agi"] = "Ловкость", ["int"] = "Интеллект", ["all"] = "Универсал",
    };

    static readonly Dictionary<string, string> DamageTypes = new()
    {
        ["Magical"] = "Магический", ["Physical"] = "Физический", ["Pure"] = "Чистый",
    };

    static readonly Dictionary<string, string> Dispels = new()
    {
        ["Yes"] = "Да, любым", ["Strong Dispels Only"] = "Только сильным", ["No"] = "Нельзя",
    };

    // Burst nukes whose "damage" value is the whole hit (no damage over time, no hidden multipliers).
    public static readonly string[] Nukes =
    [
        "lina_laguna_blade", "lina_dragon_slave", "lion_finger_of_death", "lion_impale", "zuus_lightning_bolt",
        "zuus_thundergods_wrath", "zuus_arc_lightning", "tinker_laser", "queenofpain_sonic_wave", "crystal_maiden_crystal_nova",
        "earthshaker_fissure", "vengefulspirit_magic_missile", "sniper_assassinate", "nyx_assassin_impale",
        "puck_illusory_orb", "shadow_shaman_ether_shock", "ogre_magi_fireblast", "death_prophet_carrion_swarm",
        "skywrath_mage_arcane_bolt", "mirana_starfall", "tidehunter_gush", "sven_storm_bolt", "magnataur_shockwave",
        "nevermore_shadowraze1", "leshrac_split_earth", "lich_frost_nova", "jakiro_dual_breath", "centaur_hoof_stomp",
    ];

    List<Func<Question>> Templates(Difficulty d) => d switch
    {
        Difficulty.Easy => [ItemByImage, HeroAttribute, HigherLowerEasy],
        Difficulty.Medium => [ItemCost, AbilityOwner, OddComponent, HeroByBuild, AbilityBkb, AbilityDamageType, HigherLowerClose, ItemStat],
        _ => [AbilityCooldown, AbilityManaCost, ItemCooldown, HeroStatCompare, KillCalc, KillCalc, HeroByDescription, AbilityDispel, HeroAttackRange],
    };

    // 3 easy, 4 medium, 3 hard: from "нубик" to "гений" in one run.
    public List<Question> BuildQuiz()
    {
        Difficulty[] plan = [Difficulty.Easy, Difficulty.Easy, Difficulty.Easy,
                             Difficulty.Medium, Difficulty.Medium, Difficulty.Medium, Difficulty.Medium,
                             Difficulty.Hard, Difficulty.Hard, Difficulty.Hard];
        var quiz = new List<Question>();
        foreach (var d in plan)
        {
            for (var attempt = 0; attempt < 30; attempt++)
            {
                var q = Next(d);
                // No repeats, and at most one question of each generated kind (no two "how much X gives" in a row).
                if (quiz.All(x => x.Id != q.Id && Kind(x.Id) != Kind(q.Id))) { quiz.Add(q); break; }
            }
        }
        return quiz;
    }

    static string Kind(string id) => id.Contains(':') ? id[..id.IndexOf(':')] : id;

    public Question Next(Difficulty d)
    {
        // Hand-made situations are the most interesting part: about 40% of the test when available.
        var sit = situations.Where(q => q.Difficulty == d).ToList();
        if (sit.Count > 0 && _rnd.NextDouble() < 0.4) return sit[_rnd.Next(sit.Count)];

        var verified = manual.Where(q => q.Difficulty == d).ToList();
        var templates = Templates(d);
        var pick = _rnd.Next(templates.Count + (verified.Count > 0 ? 1 : 0));
        if (pick >= templates.Count) return verified[_rnd.Next(verified.Count)];
        var q = templates[pick]();
        if (q.Id == "") q.Id = $"{templates[pick].Method.Name}:{q.CorrectText}";
        return q;
    }

    // ---------- Easy ----------

    Question ItemByImage()
    {
        var item = Pick(data.ShopItems);
        var wrong = PickOthers(data.ShopItems, item, 3).Select(i => i.Dname!);
        return Choice("Что это за предмет?", Visual.Single(item.ImgUrl), Difficulty.Easy, "Предметы", item.Dname!, wrong,
            $"Это {item.Dname}, стоит {item.Cost} золота.");
    }

    Question HeroAttribute()
    {
        var hero = Pick(data.Heroes);
        var correct = Attrs[hero.PrimaryAttr];
        return Choice($"Какой основной атрибут у {hero.LocalizedName}?", Visual.Single(hero.ImgUrl), Difficulty.Easy, "Герои",
            correct, Attrs.Values.Where(v => v != correct));
    }

    Question HigherLowerEasy() => HigherLower(Difficulty.Easy, minGap: 0.3, maxGap: 10);

    // Prices within 15% of each other: you really have to know them.
    Question HigherLowerClose() => HigherLower(Difficulty.Medium, minGap: 0.02, maxGap: 0.15);

    Question HigherLower(Difficulty d, double minGap, double maxGap)
    {
        Item a, b;
        double gap;
        var tries = 0;
        do
        {
            a = Pick(data.ShopItems); b = Pick(data.ShopItems);
            gap = Math.Abs(a.Cost!.Value - b.Cost!.Value) / (double)Math.Max(a.Cost.Value, b.Cost.Value);
        }
        while ((a == b || gap < minGap || gap > maxGap) && ++tries < 500);
        var pricier = a.Cost > b.Cost ? a : b;
        return new Question
        {
            Text = "Какой предмет дороже?", Type = QuestionType.Choice, Difficulty = d, Category = "Предметы", Patch = data.Patch,
            Visual = new Visual(VisualKind.Versus, [a.ImgUrl, b.ImgUrl], [a.Dname!, b.Dname!]),
            Options = [new(a.Dname!, a == pricier), new(b.Dname!, b == pricier)],
            Explanation = $"{a.Dname} — {a.Cost}, {b.Dname} — {b.Cost}.",
        };
    }

    // ---------- Medium ----------

    Question ItemCost()
    {
        var item = Pick(data.ShopItems);
        var cost = item.Cost!.Value;
        // Hint options: real prices of other items close to the answer, so the hint still needs knowledge.
        var near = data.ShopItems.Select(i => i.Cost!.Value).Where(c => c != cost)
            .Distinct().OrderBy(c => Math.Abs(c - cost)).Take(6).OrderBy(_ => _rnd.Next()).Take(3);
        return Number($"Сколько стоит {item.Dname}? Напиши число.",
            new Visual(VisualKind.Single, [item.ImgUrl], [item.Dname!]), Difficulty.Medium, "Предметы", cost, near);
    }

    Question AbilityOwner()
    {
        var ab = Pick(data.Abilities);
        var wrong = PickOthers(data.Heroes.Select(h => h.LocalizedName).ToList(), ab.HeroName, 3);
        return Choice($"Чья это способность: {ab.Name}?", new Visual(VisualKind.Single, [ab.ImgUrl], [ab.Name]),
            Difficulty.Medium, "Способности", ab.HeroName, wrong);
    }

    Question OddComponent()
    {
        var withParts = data.ShopItems
            .Select(i => (Item: i, Parts: data.ShopItems.Where(p => i.Components?.Contains(p.Key) == true).DistinctBy(p => p.Key).ToList()))
            .Where(x => x.Parts.Count >= 3).ToList();
        if (withParts.Count == 0) return HigherLowerClose();
        var (item, parts) = Pick(withParts);
        var real = parts.OrderBy(_ => _rnd.Next()).Take(3).ToList();
        // Odd one: a similar-priced item that is not in the recipe.
        var odd = data.ShopItems.Where(i => !parts.Contains(i) && i != item && i.Cost < item.Cost)
            .OrderBy(i => Math.Abs(i.Cost!.Value - real[0].Cost!.Value)).Take(8).OrderBy(_ => _rnd.Next()).First();
        return Choice($"Что НЕ входит в сборку {item.Dname}?", new Visual(VisualKind.Single, [item.ImgUrl], [item.Dname!]),
            Difficulty.Medium, "Предметы", odd.Dname!, real.Select(r => r.Dname!),
            $"{item.Dname} собирается из: {string.Join(", ", parts.Select(p => p.Dname))}.");
    }

    Question HeroByBuild()
    {
        var withBuilds = data.Heroes.Where(h => data.Builds.ContainsKey(h.Id)).ToList();
        if (withBuilds.Count < 4) return AbilityOwner(); // builds are still loading
        var hero = Pick(withBuilds);
        var build = data.Builds[hero.Id];
        var wrong = PickOthers(withBuilds, hero, 3).Select(h => h.LocalizedName);
        return Choice("Чья это сборка? Самые популярные предметы героя в текущем патче.",
            new Visual(VisualKind.Grid, build.Select(i => i.ImgUrl).ToList(), build.Select(i => i.Dname!).ToList()),
            Difficulty.Medium, "Сборки", hero.LocalizedName, wrong);
    }

    Question ItemStat()
    {
        var withStats = data.ShopItems.Where(i => i.Stats.Count > 0).ToList();
        var item = Pick(withStats);
        var (label, value) = Pick(item.Stats);
        // Wrong answers: what other items give for the same bonus, so they all look plausible.
        var others = data.ShopItems.SelectMany(i => i.Stats).Where(st => st.Label == label && st.Value != value)
            .Select(st => st.Value).Distinct().OrderBy(_ => _rnd.Next()).Take(3).ToList();
        if (others.Count < 2) return HigherLowerClose();
        return Choice($"Сколько «{label}» даёт {item.Dname}?", new Visual(VisualKind.Single, [item.ImgUrl], [item.Dname!]),
            Difficulty.Medium, "Предметы", $"+{value}", others.Select(o => $"+{o}"),
            $"{item.Dname}: " + string.Join(", ", item.Stats.Select(st => $"+{st.Value} {st.Label}")) + ".");
    }

    // ---------- Hard ----------

    Question AbilityCooldown() => AbilityNumber(a => a.Cooldown, "Перезарядка", "с");

    Question AbilityManaCost() => AbilityNumber(a => a.ManaCost?.Select(x => (double)x).ToArray(), "Стоимость маны", "маны");

    // "Cooldown of Black Hole at level 2?" Wrong options: the other levels and close values, so guessing is hard.
    Question AbilityNumber(Func<Ability, double[]?> values, string what, string unit)
    {
        var pool = data.Abilities.Where(a => values(a) is { Length: >= 3 } v && v.Distinct().Count() >= 3).ToList();
        var ab = Pick(pool);
        var v = values(ab)!;
        var level = _rnd.Next(v.Length);
        string F(double x) => $"{x:0.##} {unit}";
        var correct = v[level];
        var step = Math.Max(1, Math.Abs(v[^1] - v[0]) / (v.Length - 1));
        var wrong = v.Where(x => x != correct)
            .Concat([correct + step, correct - step, correct + 2 * step, correct - 2 * step, correct + 3 * step, Math.Round(correct * 1.25)])
            .Where(x => x > 0 && x != correct).Distinct().OrderBy(_ => _rnd.Next()).Take(3);
        return Choice($"{what} {ab.Name} ({ab.HeroName}) на {level + 1}-м уровне?",
            new Visual(VisualKind.Single, [ab.ImgUrl], [ab.Name]), Difficulty.Hard, "Цифры", F(correct), wrong.Select(F),
            $"{ab.Name} по уровням: {string.Join(" / ", v.Select(x => x.ToString("0.##")))} {unit}.");
    }

    Question ItemCooldown()
    {
        var pool = data.ShopItems.Where(i => i.Cooldown is not null).ToList();
        var item = Pick(pool);
        var cd = item.Cooldown!.Value;
        var near = pool.Select(i => i.Cooldown!.Value).Where(c => c != cd).Distinct()
            .OrderBy(c => Math.Abs(c - cd)).Take(5).OrderBy(_ => _rnd.Next()).Take(3);
        return Choice($"Какая перезарядка у {item.Dname}?", new Visual(VisualKind.Single, [item.ImgUrl], [item.Dname!]),
            Difficulty.Hard, "Цифры", $"{cd} с", near.Select(c => $"{c} с"),
            $"{item.Dname}: перезарядка {cd} с" + (item.ManaCost is { } mc ? $", {mc} маны." : "."));
    }

    static readonly (string Name, Func<Hero, int> Get)[] HeroStats =
    [
        ("самая высокая базовая скорость передвижения", h => h.MoveSpeed),
        ("больше всего стартовой силы", h => h.BaseStr),
        ("больше всего стартовой ловкости", h => h.BaseAgi),
        ("больше всего стартового интеллекта", h => h.BaseInt),
    ];

    // Four heroes whose values differ by only a few points.
    Question HeroStatCompare()
    {
        var (name, get) = HeroStats[_rnd.Next(HeroStats.Length)];
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var anchor = Pick(data.Heroes);
            var close = data.Heroes.Where(h => Math.Abs(get(h) - get(anchor)) <= 6).GroupBy(get)
                .Select(g => g.OrderBy(_ => _rnd.Next()).First()).OrderBy(_ => _rnd.Next()).Take(4).ToList();
            if (close.Count < 4) continue;
            var best = close.MaxBy(get)!;
            return new Question
            {
                Text = $"У кого из этих героев {name}?", Type = QuestionType.Choice, Difficulty = Difficulty.Hard,
                Category = "Цифры", Patch = data.Patch,
                Visual = new Visual(VisualKind.Grid, close.Select(h => h.ImgUrl).ToList(), close.Select(h => h.LocalizedName).ToList()),
                Options = close.Select(h => new AnswerOption(h.LocalizedName, h == best)).ToList(),
                Explanation = string.Join(", ", close.OrderByDescending(get).Select(h => $"{h.LocalizedName} — {get(h)}")) + ".",
            };
        }
        return AbilityCooldown();
    }

    Question AbilityBkb()
    {
        var ab = Pick(data.Abilities.Where(a => a.BkbPierce is "Yes" or "No").ToList());
        return YesNo($"Пробивает ли {ab.Name} ({ab.HeroName}) иммунитет к магии (BKB)?",
            new Visual(VisualKind.Single, [ab.ImgUrl], [ab.Name]), Difficulty.Hard, "Механики", ab.BkbPierce == "Yes");
    }

    Question AbilityDamageType()
    {
        var ab = Pick(data.Abilities.Where(a => a.DamageType is not null && DamageTypes.ContainsKey(a.DamageType)).ToList());
        var correct = DamageTypes[ab.DamageType!];
        return Choice($"Какой тип урона у {ab.Name} ({ab.HeroName})?", new Visual(VisualKind.Single, [ab.ImgUrl], [ab.Name]),
            Difficulty.Hard, "Механики", correct, DamageTypes.Values.Where(v => v != correct));
    }

    Question AbilityDispel()
    {
        var ab = Pick(data.Abilities.Where(a => a.Dispellable is not null && Dispels.ContainsKey(a.Dispellable)).ToList());
        var correct = Dispels[ab.Dispellable!];
        return Choice($"Можно ли развеять эффект {ab.Name} ({ab.HeroName})?", new Visual(VisualKind.Single, [ab.ImgUrl], [ab.Name]),
            Difficulty.Hard, "Механики", correct, Dispels.Values.Where(v => v != correct));
    }

    Question HeroByDescription()
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var ab = Pick(data.Abilities);
            if (ab.Desc is not { Length: >= 70 and <= 420 } desc) continue;
            var masked = Mask(desc, ab);
            if (masked is null) continue;
            var wrong = PickOthers(data.Heroes.Select(h => h.LocalizedName).ToList(), ab.HeroName, 3);
            return Choice("Угадай героя по описанию способности (текст из игры, имена скрыты).",
                new Visual(VisualKind.Quote, Quote: masked), Difficulty.Hard, "Герои", ab.HeroName, wrong,
                $"Это {ab.Name} — способность {ab.HeroName}.");
        }
        return AbilityOwner();
    }

    // Hides the hero and ability names; null if the text still gives the answer away.
    static string? Mask(string desc, Ability ab)
    {
        var text = desc.Replace("\n", " ");
        var names = new[] { ab.Name, ab.HeroName }
            .Concat(ab.HeroName.Split(' ', '-').Where(w => w.Length > 3))
            .Concat(ab.Name.Split(' ').Where(w => w.Length > 4));
        foreach (var n in names.OrderByDescending(n => n.Length))
            text = Regex.Replace(text, $@"\b{Regex.Escape(n)}('s)?\b", "___", RegexOptions.IgnoreCase);
        return text.Contains(ab.HeroName, StringComparison.OrdinalIgnoreCase) ? null : Regex.Replace(text, @"\s+", " ").Trim();
    }

    // "Will it kill?" Damage numbers are NOT given: the player must know them. Sometimes a two-spell combo,
    // sometimes the target holds a Cloak (resistances stack multiplicatively: 1 - 0.75 × (1 - cloak)).
    Question KillCalc()
    {
        var pool = data.Abilities.Where(a => Nukes.Contains(a.Key) && a.Damage is { Length: > 0 } && a.Damage.Max() >= 150
                                             && a.DamageType is "Magical" or "Pure").ToList();
        if (pool.Count == 0) return AbilityBkb();

        var first = Pick(pool);
        var spells = new List<Ability> { first };
        var partner = pool.Where(a => a.HeroName == first.HeroName && a.Key != first.Key).ToList();
        if (partner.Count > 0 && _rnd.Next(2) == 0) spells.Add(Pick(partner));
        var hits = spells.Select(a => (Ability: a, Level: _rnd.Next(a.Damage!.Length))).ToList();

        var cloakItem = data.ItemByKey.GetValueOrDefault("cloak");
        var cloakPct = cloakItem?.Stats.Where(st => st.Label.Contains("Magic Resistance"))
            .Select(st => double.Parse(st.Value, System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault() ?? 0;
        var hasMagic = hits.Any(h => h.Ability.DamageType == "Magical");
        var withCloak = cloakPct > 0 && hasMagic && _rnd.Next(2) == 0;
        var magicMult = 0.75 * (withCloak ? 1 - cloakPct / 100 : 1);

        double effective = 0;
        var parts = new List<string>();
        foreach (var (ab, lvl) in hits)
        {
            var dmg = ab.Damage![lvl];
            if (ab.DamageType == "Pure") { effective += dmg; parts.Add($"{ab.Name} {dmg} (чистый)"); }
            else { effective += dmg * magicMult; parts.Add($"{ab.Name} {dmg} × {magicMult:0.###} = {dmg * magicMult:0}"); }
        }
        var eff = (int)Math.Floor(effective);
        var kills = _rnd.Next(2) == 0;
        // Close to the edge (4–12%), so a rough guess is not enough.
        var hp = (int)Math.Round(eff * (kills ? 0.88 + _rnd.NextDouble() * 0.08 : 1.04 + _rnd.NextDouble() * 0.08) / 5) * 5;
        if (kills && hp > eff) hp = eff - eff % 5;
        if (!kills && hp <= eff) hp = eff + 5;

        var combo = string.Join(" + ", hits.Select(h => $"{h.Ability.Name} ({h.Level + 1}-й уровень)"));
        var defense = withCloak ? $"25% базового магрезиста и Cloak (+{cloakPct:0}%)" : "25% базового магрезиста";
        return YesNo($"{first.HeroName}: {combo}. У цели {hp} HP, {defense}, других защит и усилений нет. Убьёт?",
            new Visual(VisualKind.Grid, hits.Select(h => h.Ability.ImgUrl).ToList(), hits.Select(h => $"{h.Ability.Name} · ур. {h.Level + 1}").ToList()),
            Difficulty.Hard, "Урон", eff >= hp,
            $"{string.Join("; ", parts)}. Итого {eff} {(eff >= hp ? "≥" : "<")} {hp} HP." +
            (withCloak ? " Магрезисты складываются умножением: 1 − 0.75 × (1 − Cloak)." : ""));
    }

    Question HeroAttackRange()
    {
        var hero = Pick(data.Heroes.Where(h => h.AttackType == "Ranged").ToList());
        var near = data.Heroes.Where(h => h.AttackType == "Ranged").Select(h => h.AttackRange)
            .Where(r => r != hero.AttackRange).Distinct().OrderBy(_ => _rnd.Next()).Take(3);
        return Number($"Какая базовая дальность атаки у {hero.LocalizedName}? Напиши число.",
            new Visual(VisualKind.Single, [hero.ImgUrl], [hero.LocalizedName]), Difficulty.Hard, "Герои", hero.AttackRange, near);
    }

    // ---------- helpers ----------

    Question Choice(string text, Visual visual, Difficulty d, string cat, string correct, IEnumerable<string> wrong, string? why = null) => new()
    {
        Text = text, Visual = visual, Type = QuestionType.Choice, Difficulty = d, Category = cat, Patch = data.Patch,
        Options = wrong.Where(w => w != correct).Distinct().Take(3).Select(w => new AnswerOption(w, false))
            .Append(new AnswerOption(correct, true)).OrderBy(_ => _rnd.Next()).ToList(),
        Explanation = why,
    };

    Question YesNo(string text, Visual visual, Difficulty d, string cat, bool yes, string? why = null) => new()
    {
        Text = text, Visual = visual, Type = QuestionType.TrueFalse, Difficulty = d, Category = cat, Patch = data.Patch,
        Options = [new("Да", yes), new("Нет", !yes)],
        Explanation = why,
    };

    Question Number(string text, Visual visual, Difficulty d, string cat, int correct, IEnumerable<int> hintWrong) => new()
    {
        Text = text, Visual = visual, Type = QuestionType.Number, Difficulty = d, Category = cat, Patch = data.Patch,
        CorrectNumber = correct,
        Options = hintWrong.Select(n => new AnswerOption(n.ToString(), false)).Append(new AnswerOption(correct.ToString(), true))
            .OrderBy(_ => _rnd.Next()).ToList(),
    };

    T Pick<T>(IReadOnlyList<T> list) => list[_rnd.Next(list.Count)];

    IEnumerable<T> PickOthers<T>(IReadOnlyList<T> list, T except, int n) =>
        list.Where(x => !EqualityComparer<T>.Default.Equals(x, except)).Distinct().OrderBy(_ => _rnd.Next()).Take(n);
}
