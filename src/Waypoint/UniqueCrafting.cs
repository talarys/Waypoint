namespace Waypoint;

/// <summary>
/// The Volatile Vaal Orb rule for Waypoint's Unique crafter (LocalExile's VaalCorruption.VolatileCorrupt): a surviving
/// unique is corrupted, its explicit mods rerolled as a Divine Orb would roll them, then each explicit mod gets one
/// multiplier of 0.78-1.22 for its scalable stats, rounded away from zero. Also rolls the random modifier pools a
/// unique draws from and lists the options a drawn slot may take.
/// </summary>
static class UniqueCrafting
{
    public const int MinPercent = 78, MaxPercent = 122, MaxFoulborn = 2;

    public static bool Scales(CraftMod mod, CraftStat stat) => !mod.Unscalable && stat.Scalable;

    public static bool HasFoulborn(CraftUnique unique) =>
        unique.Mods.Any(m => m.Section == "explicit" && m.Foulborn?.Count > 0);

    public static bool HasRolls(CraftUnique unique) => unique.Rolls is { Count: > 0 };

    /// <summary>The item levels above the unique's own from which one of its roll pools draws more rows (a pool's
    /// "highLevel"), each with the total random modifiers the unique has there, in order; empty from an older Gateway.</summary>
    public static IReadOnlyList<UniqueLevelRows> Rises(CraftUnique unique)
    {
        if (unique.Rolls is not { Count: > 0 } pools) return [];
        var slots = SlotsByPool(unique);
        var levels = pools.Where(p => p.HighLevel is int from && from > unique.ItemLevel && p.HighLevelCount is not null)
            .Select(p => p.HighLevel!.Value).Distinct().Order();
        var rises = new List<UniqueLevelRows>();
        int best = slots.Sum(s => s.Value.Count);
        foreach (int level in levels)
        {
            int rows = slots.Sum(s => Pool(unique, s.Key) is { HighLevel: int from, HighLevelCount: int more } && level >= from && from > unique.ItemLevel
                ? Math.Max(more, s.Value.Count) : s.Value.Count);
            if (rows <= best) continue;
            best = rows;
            rises.Add(new UniqueLevelRows(level, rows));
        }
        return rises;
    }

    /// <summary>The first rise above <paramref name="level"/>, or null.</summary>
    public static UniqueLevelRows? NextRise(CraftUnique unique, int level) => Rises(unique).FirstOrDefault(r => r.ItemLevel > level);

    static Dictionary<int, List<int>> SlotsByPool(CraftUnique unique)
    {
        var slots = new Dictionary<int, List<int>>();
        for (int i = 0; i < unique.Mods.Count; i++)
            if (unique.Mods[i].Roll is int pool && Pool(unique, pool) is not null)
            {
                if (!slots.TryGetValue(pool, out var list)) slots[pool] = list = [];
                list.Add(i);
            }
        return slots;
    }

    /// <summary>How many slots each pool has at item level <paramref name="level"/> (the template's own below a pool's
    /// "highLevel", its "highLevelCount" from it); only a template made below that level can grow.</summary>
    static Dictionary<int, int> SlotCounts(CraftUnique unique, int level) => SlotsByPool(unique).ToDictionary(s => s.Key,
        s => Pool(unique, s.Key) is { HighLevel: int from, HighLevelCount: int more } && unique.ItemLevel < from && level >= from
            ? Math.Max(more, s.Value.Count) : s.Value.Count);

    /// <summary>The unique as it is made at item level <paramref name="level"/>: each pool that draws more rows there gets
    /// the extra slots (copies of its last slot, after it). The slots are what the item holds, since the crafter sends its
    /// modifiers as they are. A unique with no rise is returned as it is.</summary>
    public static CraftUnique AtItemLevel(CraftUnique unique, int level)
    {
        var slots = SlotsByPool(unique);
        var counts = SlotCounts(unique, level);
        if (slots.All(s => counts[s.Key] == s.Value.Count)) return unique;
        var mods = new List<UniqueMod>();
        for (int i = 0; i < unique.Mods.Count; i++)
        {
            mods.Add(unique.Mods[i]);
            if (unique.Mods[i].Roll is int pool && slots.TryGetValue(pool, out var list) && list[^1] == i)
                mods.AddRange(Enumerable.Repeat(unique.Mods[i], counts[pool] - list.Count));
        }
        return unique with { Mods = mods };
    }

    /// <summary>The item's modifiers after the unique changed from <paramref name="from"/> to <paramref name="to"/>
    /// (<see cref="AtItemLevel"/> of one template): a pool that grew gets copies of its last slot and every random
    /// modifier is rolled again, so no two share an option; a pool that shrank drops its last slots.</summary>
    public static List<CraftedMod> Resize(CraftUnique from, CraftUnique to, IReadOnlyDictionary<string, CraftMod> catalogMods, Random random,
        IReadOnlyList<CraftedMod> mods)
    {
        var copy = mods.Select(m => new CraftedMod { Id = m.Id, Section = m.Section, Values = [.. m.Values] }).ToList();
        var before = SlotsByPool(from);
        var after = SlotsByPool(to);
        if (copy.Count < from.Mods.Count || before.All(b => after.GetValueOrDefault(b.Key)?.Count == b.Value.Count)) return copy;
        var result = new List<CraftedMod>();
        bool grew = false;
        for (int i = 0; i < copy.Count; i++)
        {
            if (from.Mods.Count > i && from.Mods[i].Roll is int pool && before.TryGetValue(pool, out var list))
            {
                int difference = (after.GetValueOrDefault(pool)?.Count ?? list.Count) - list.Count;
                if (difference < 0 && list.IndexOf(i) >= list.Count + difference) continue;
                result.Add(copy[i]);
                if (difference > 0 && list[^1] == i)
                {
                    grew = true;
                    result.AddRange(Enumerable.Range(0, difference).Select(_ =>
                        new CraftedMod { Id = copy[i].Id, Section = copy[i].Section, Values = [.. copy[i].Values] }));
                }
            }
            else result.Add(copy[i]);
        }
        return grew ? RollModifiers(to, catalogMods, random, result) : result;
    }

    public static int FoulbornCount(CraftUnique unique, IReadOnlyList<CraftedMod> mods)
    {
        int count = 0;
        for (int i = 0; i < unique.Mods.Count && i < mods.Count; i++)
        {
            var uniqueMod = unique.Mods[i];
            if (uniqueMod.Section == "explicit" && uniqueMod.Foulborn is { Count: > 0 } options
                && mods[i].Section == "explicit" && options.Any(o => o.Id == mods[i].Id)) count++;
        }
        return count;
    }

    static bool IsFoulbornReplacement(UniqueMod uniqueMod, CraftedMod mod) =>
        uniqueMod.Section == "explicit" && uniqueMod.Foulborn?.Any(o => o.Id == mod.Id) == true;

    static UniqueRollPool? Pool(CraftUnique unique, int index) =>
        unique.Rolls is { } rolls && index >= 0 && index < rolls.Count ? rolls[index] : null;

    static (int Min, int Max) Normalize((int Min, int Max) range) =>
        range.Min <= range.Max ? range : (range.Max, range.Min);

    static bool Holds(UniqueRollOption option, CraftedMod mod)
    {
        if (option.Id != mod.Id) return false;
        for (int i = 0; i < mod.Values.Count; i++)
        {
            if (i < option.Ranges.Count)
            {
                var (min, max) = Normalize(option.Ranges[i]);
                if (mod.Values[i] < min || mod.Values[i] > max) return false;
            }
            else if (i < option.Values.Count)
            {
                if (mod.Values[i] != option.Values[i]) return false;
            }
            else return false;
        }
        return true;
    }

    static bool ValuesEqual(UniqueRollOption option, CraftedMod mod) =>
        option.Id == mod.Id && option.Values.SequenceEqual(mod.Values);

    /// <summary>Whether two options are the same draw: the same mod and the same representative values. Across pools this
    /// makes two drawn slots hold the same option; within one pool the options are told apart by their place.</summary>
    static bool SameOption(UniqueRollOption a, UniqueRollOption b) =>
        a.Id == b.Id && a.Values.SequenceEqual(b.Values);

    /// <summary>Whether an option cannot join another drawn slot's: the same option, or in a pool that repeats only one it
    /// excludes.</summary>
    static bool Blocked(UniqueRollPool pool, UniqueRollOption option, UniqueRollOption other) =>
        pool.Repeats
            ? option.Excludes?.Contains(other.Id) == true || other.Excludes?.Contains(option.Id) == true
            : SameOption(option, other);

    static (int Index, UniqueRollOption Option)? FindOption(UniqueRollPool pool, CraftedMod mod)
    {
        UniqueRollOption? fallback = null, sameValues = null;
        int fallbackIndex = -1, sameValuesIndex = -1;
        for (int index = 0; index < pool.Options.Count; index++)
        {
            var option = pool.Options[index];
            if (option.Id != mod.Id) continue;
            if (Holds(option, mod)) return (index, option);
            if (sameValues is null && ValuesEqual(option, mod)) { sameValues = option; sameValuesIndex = index; }
            if (fallback is null) { fallback = option; fallbackIndex = index; }
        }
        if (sameValues is not null) return (sameValuesIndex, sameValues);
        if (fallback is not null) return (fallbackIndex, fallback);
        return null;
    }

    /// <summary>Whether a modifier choice matches a search query: every whitespace-separated part of the query is
    /// contained, ignoring case, in the choice's text or id. An empty query matches everything.</summary>
    public static bool MatchesChoice(string text, string id, string query) =>
        query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(part => text.Contains(part, StringComparison.OrdinalIgnoreCase)
                || id.Contains(part, StringComparison.OrdinalIgnoreCase));

    static UniqueMod FromOption(UniqueRollOption option, string section) =>
        new(option.Id, section, option.Values, option.Ranges);

    static UniqueMod FromFoulborn(UniqueFoulbornMod option, string section) =>
        new(option.Id, section, option.Values, option.Ranges);

    /// <summary>The unique modifier a crafted mod in a known slot currently is, with its own ranges: a fixed mod, a drawn
    /// option (preferring the option whose ranges hold the current values when several share an id), or a Foulborn
    /// replacement.</summary>
    public static UniqueMod? ActiveMod(CraftUnique unique, CraftedMod mod, int slot)
    {
        if (slot < 0 || slot >= unique.Mods.Count || unique.Mods[slot].Section != mod.Section) return null;
        var uniqueMod = unique.Mods[slot];
        if (uniqueMod.Roll is int rollIndex && Pool(unique, rollIndex) is { } pool)
        {
            if (FindOption(pool, mod) is { } match) return FromOption(match.Option, uniqueMod.Section);
            if (IsFoulbornReplacement(uniqueMod, mod))
                return FromFoulborn(uniqueMod.Foulborn!.First(o => o.Id == mod.Id), uniqueMod.Section);
            if (uniqueMod.Id == mod.Id) return uniqueMod;
            return null;
        }
        if (uniqueMod.Id == mod.Id) return uniqueMod;
        if (IsFoulbornReplacement(uniqueMod, mod))
            return FromFoulborn(uniqueMod.Foulborn!.First(o => o.Id == mod.Id), uniqueMod.Section);
        return null;
    }

    static bool Conflicts(UniqueRollPool pool, UniqueRollOption candidate, IReadOnlyList<UniqueRollOption> taken,
        IReadOnlyDictionary<string, CraftMod> catalogMods)
    {
        if (pool.Distinct is "family" or "stats")
        {
            var candidateMod = catalogMods.GetValueOrDefault(candidate.Id);
            if (candidateMod is null) return false;
            foreach (var other in taken)
            {
                if (catalogMods.GetValueOrDefault(other.Id) is not { } otherMod) continue;
                if (pool.Distinct == "family"
                    && candidateMod.Families.Any(otherMod.Families.Contains)) return true;
                if (pool.Distinct == "stats"
                    && candidateMod.Stats.Any(c => otherMod.Stats.Any(o => o.Id == c.Id))) return true;
            }
        }
        return false;
    }

    /// <summary>The drawing option a slot currently holds, or null when it is no option of its pool (a Foulborn
    /// replacement, a fixed mod, or a slot with no random pool).</summary>
    public static UniqueRollOption? OptionForSlot(CraftUnique unique, IReadOnlyList<CraftedMod> mods, int slot) =>
        DrawnOption(unique, mods, slot);

    static UniqueRollOption? DrawnOption(CraftUnique unique, IReadOnlyList<CraftedMod> mods, int slot)
    {
        if (slot < 0 || slot >= unique.Mods.Count || slot >= mods.Count) return null;
        if (unique.Mods[slot].Roll is not int rollIndex || Pool(unique, rollIndex) is not { } pool) return null;
        if (IsFoulbornReplacement(unique.Mods[slot], mods[slot])) return null;
        return FindOption(pool, mods[slot]) is { } match ? match.Option : null;
    }

    /// <summary>The options a drawn slot may take now: weighted above zero, not the same option (id and values) as any
    /// other drawn slot of the unique whatever its pool (in a pool that repeats: none another slot excludes), and adhering to this pool's "family" or "stats" distinct rule
    /// against the other draws of the same pool.</summary>
    public static IReadOnlyList<UniqueRollOption> OptionsForSlot(CraftUnique unique, IReadOnlyList<CraftedMod> mods, int slot,
        IReadOnlyDictionary<string, CraftMod> catalogMods)
    {
        if (slot < 0 || slot >= unique.Mods.Count) return [];
        if (unique.Mods[slot].Roll is not int rollIndex || Pool(unique, rollIndex) is not { } pool) return [];
        var taken = new List<UniqueRollOption>();    // options other drawn slots hold, whatever their pool
        var samePool = new List<UniqueRollOption>(); // … of this pool, for the distinct rule
        for (int i = 0; i < unique.Mods.Count && i < mods.Count; i++)
        {
            if (i == slot) continue;
            if (unique.Mods[i].Roll is not int otherRoll || Pool(unique, otherRoll) is not { } otherPool) continue;
            if (IsFoulbornReplacement(unique.Mods[i], mods[i])) continue;
            if (FindOption(otherPool, mods[i]) is not { } match) continue;
            if (!taken.Any(o => SameOption(o, match.Option))) taken.Add(match.Option);
            if (otherRoll == rollIndex) samePool.Add(match.Option);
        }
        var options = new List<UniqueRollOption>();
        foreach (var option in pool.Options)
        {
            if (option.Weight <= 0) continue;
            if (taken.Any(o => Blocked(pool, option, o))) continue;
            if (Conflicts(pool, option, samePool, catalogMods)) continue;
            options.Add(option);
        }
        return options;
    }

    static int[] RollOptionValues(UniqueRollOption option, IReadOnlyDictionary<string, CraftMod> catalogMods, Random random)
    {
        var mod = catalogMods.GetValueOrDefault(option.Id);
        int count = mod?.Stats.Count ?? Math.Max(option.Values.Count, option.Ranges.Count);
        var values = new int[count];
        for (int i = 0; i < count; i++)
        {
            int min, max;
            if (i < option.Ranges.Count) (min, max) = Normalize(option.Ranges[i]);
            else if (mod is not null && i < mod.Stats.Count)
            {
                var stat = mod.Stats[i];
                (min, max) = (Math.Min(stat.Min, stat.Max), Math.Max(stat.Min, stat.Max));
            }
            else if (i < option.Values.Count) min = max = option.Values[i];
            else min = max = 0;
            values[i] = min == max ? min : random.Next(min, max + 1);
        }
        return values;
    }

    /// <summary>Rolls every random modifier slot of a unique: each draw is chosen by weight among the options still allowed
    /// (no draw may repeat the same option as another slot of the unique whatever its pool unless the pool repeats, and no shared family or stat
    /// for a pool's "family"/"stats" rule), then each of its values rolls evenly within its range. Other mods, a Foulborn
    /// replacement and a chosen corruption implicit stay as they are. Without active mods the unique's template mods are
    /// the starting point.</summary>
    public static List<CraftedMod> RollModifiers(CraftUnique unique, IReadOnlyDictionary<string, CraftMod> catalogMods, Random random,
        IReadOnlyList<CraftedMod>? activeMods = null)
    {
        var source = activeMods is null
            ? unique.Mods.Select(m => new CraftedMod { Id = m.Id, Section = m.Section, Values = [.. m.Values] }).ToList()
            : activeMods.Select(m => new CraftedMod { Id = m.Id, Section = m.Section, Values = [.. m.Values] }).ToList();
        if (!HasRolls(unique)) return source;
        var slotsByPool = new Dictionary<int, List<int>>();
        for (int i = 0; i < unique.Mods.Count && i < source.Count; i++)
        {
            var uniqueMod = unique.Mods[i];
            if (uniqueMod.Roll is not int rollIndex || Pool(unique, rollIndex) is null) continue;
            if (IsFoulbornReplacement(uniqueMod, source[i])) continue;
            if (!slotsByPool.TryGetValue(rollIndex, out var slots)) slotsByPool[rollIndex] = slots = [];
            slots.Add(i);
        }
        var rolled = new List<(int PoolIndex, UniqueRollOption Option)>();
        foreach (var (rollIndex, slots) in slotsByPool)
        {
            var pool = Pool(unique, rollIndex)!;
            var taken = new List<UniqueRollOption>();
            var takenIndices = new HashSet<int>();
            foreach (int slot in slots)
            {
                var candidates = new List<(int Index, UniqueRollOption Option)>();
                double total = 0;
                for (int index = 0; index < pool.Options.Count; index++)
                {
                    var option = pool.Options[index];
                    if (option.Weight <= 0 || !pool.Repeats && takenIndices.Contains(index)) continue;
                    if (rolled.Any(r => (pool.Repeats || r.PoolIndex != rollIndex) && Blocked(pool, option, r.Option))) continue;
                    if (Conflicts(pool, option, taken, catalogMods)) continue;
                    candidates.Add((index, option));
                    total += option.Weight;
                }
                if (candidates.Count == 0) continue;
                double roll = random.NextDouble() * total;
                double running = 0;
                int chosenIndex = candidates[0].Index;
                UniqueRollOption chosenOption = candidates[0].Option;
                foreach (var (index, option) in candidates)
                {
                    running += option.Weight;
                    if (roll < running) { chosenIndex = index; chosenOption = option; break; }
                }
                takenIndices.Add(chosenIndex);
                taken.Add(chosenOption);
                rolled.Add((rollIndex, chosenOption));
                source[slot] = new CraftedMod
                {
                    Id = chosenOption.Id,
                    Section = unique.Mods[slot].Section,
                    Values = [.. RollOptionValues(chosenOption, catalogMods, random)],
                };
            }
        }
        return source;
    }

    /// <summary>The range a scalable stat can show after a Volatile Vaal Orb: the rounded 0.78 and 1.22 ends of the
    /// native min and max. An unscalable mod or stat keeps its native range.</summary>
    public static (int Min, int Max) VolatileRange(CraftMod mod, CraftStat stat, (int Min, int Max) native)
    {
        if (!Scales(mod, stat)) return native;
        decimal[] ends =
        [
            native.Min * 0.78m, native.Min * 1.22m,
            native.Max * 0.78m, native.Max * 1.22m,
        ];
        int a = Round(ends.Min()), b = Round(ends.Max());
        return (Math.Min(a, b), Math.Max(a, b));
    }

    /// <summary>One scaled value, rounded to the nearest integer with halves away from zero, as the server does.</summary>
    public static int VolatileValue(int nativeValue, int percent) =>
        Round((decimal)nativeValue * percent / 100);

    /// <summary>One explicit mod as a surviving Volatile Vaal Orb result: values rolled in its active ranges and scaled by
    /// the mod's volatile percent.</summary>
    public static CraftedMod RollVolatileMod(CraftUnique unique, IReadOnlyDictionary<string, CraftMod> catalogMods, Random random,
        CraftedMod active, int slot)
    {
        var uniqueMod = ActiveMod(unique, active, slot);
        if (active.Section != "explicit" || uniqueMod is null || !catalogMods.TryGetValue(active.Id, out var mod))
            return new CraftedMod { Id = active.Id, Section = active.Section, Values = [.. active.Values] };
        int percent = random.Next(MinPercent, MaxPercent + 1);
        var values = new int[mod.Stats.Count];
        for (int i = 0; i < values.Length; i++)
        {
            var (min, max) = i < uniqueMod.Ranges.Count
                ? uniqueMod.Ranges[i]
                : (Math.Min(mod.Stats[i].Min, mod.Stats[i].Max), Math.Max(mod.Stats[i].Min, mod.Stats[i].Max));
            if (min > max) (min, max) = (max, min);
            int value = random.Next(min, max + 1);
            values[i] = Scales(mod, mod.Stats[i]) ? VolatileValue(value, percent) : value;
        }
        return new CraftedMod { Id = active.Id, Section = active.Section, Values = [.. values] };
    }

    /// <summary>The explicit mods of a unique rerolled as a surviving Volatile Vaal Orb result, in item mod order. Hidden,
    /// implicit and other non-explicit mods stay as they were.</summary>
    public static List<CraftedMod> RollVolatile(CraftUnique unique, IReadOnlyDictionary<string, CraftMod> catalogMods, Random random,
        IReadOnlyList<CraftedMod>? activeMods = null)
    {
        var source = activeMods ?? [.. unique.Mods.Select(m => new CraftedMod { Id = m.Id, Section = m.Section, Values = [.. m.Values] })];
        var rolled = new List<CraftedMod>(source.Count);
        for (int slot = 0; slot < source.Count; slot++)
            rolled.Add(RollVolatileMod(unique, catalogMods, random, source[slot], slot));
        return rolled;
    }

    static int Round(decimal value) =>
        (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);
}
