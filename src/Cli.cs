using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TaleWorlds.Core;

namespace SmithingCalc;

internal static class Cli
{
    private static readonly string[] SlotNames = { "Blade", "Guard", "Handle", "Pommel" };
    private const int MinScale = 90, MaxScale = 110;   // the smithing screen's slider: -10..+10 (CraftingPieceGrid.xml)

    private const string Usage = @"SmithingCalc - Bannerlord smithing stats, computed with the game's own code.

Usage: SmithingCalc <command> [options]

Commands
  find <text>                     Crafted items whose id or name contains <text>.
  item <id|name>                  Pieces, slider settings, quality cap and stats of a crafted item.
  replicate <id|name>             Closest builds to that item that can still roll a chosen quality
                                  (default: Legendary). Searches pieces and all four sliders.
  pieces <template> [slot]        Pieces a template can use (slot: blade, guard, handle, pommel).
  templates                       All crafting templates (weapon types).
  design <template> <blade> <guard> <handle> <pommel> [bladeSize guardSize handleSize pommelSize]
                                  Stats of any design. Sizes are percentages (90-110); default 100.
                                  Use - for a slot the template does not have.
  batch                           Read design lines (same arguments as design) from standard input.
  rank                            Every crafted melee weapon usage, with swing damage standing still and
                                  at a gallop. Filters: --class, --min-reach; sort: --sort.
  profile <id|name|design args>   Swing damage along the weapon (hands to tip), standing and at --speed.
  optimize <template>             Search that weapon type for the best swing build that can still roll
                                  --quality (default Legendary). Score = damage across the outer half of
                                  the weapon at --speed (mounted) + 1.5 x the same standing, scaled by
                                  swing speed (on foot). Filters: --min-reach (default 100), --usage <id>.
  info                            Which modules were loaded and how much smithing data they hold.

Options
  --game <folder>       Game folder (default: D:\GAMES\Mount & Blade 2 - Bannerlord, or BANNERLORD_GAME).
  --native-only         Only official data (Native, SandBoxCore, SandBox, StoryMode), not mods.
  --quality <q>         replicate: Legendary (tier avg >= 4.5), Masterwork (>= 3.5) or Fine (any).
  --vary <slots>        replicate: slots it may change, comma-separated, or all (default: guard,pommel).
                        Sliders of all slots are always tuned.
  --top <n>             replicate: how many builds to show (default 3).
  --max-combos <n>      replicate: piece combinations allowed before it refuses (default 200000).
  --speed <m/s>         rank: relative speed for the gallop column (default 10, a speed-45 horse at full gallop
                        into a standing target).
  --sort <key>          rank: mounted (default), foot, reach or speed.
  --class <text>        rank: only usages whose class contains <text> (e.g. TwoHandedAxe, Sword, Polearm).
  --min-reach <n>       rank: only usages with at least this reach.
  --top <n>             rank: rows to show (default 25).
";

    public static int Run(string[] args, string gameFolder)
    {
        var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pos = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--native-only") opts[a] = "1";
            else if (a.StartsWith("--") && i + 1 < args.Length) opts[a] = args[++i];
            else if (a == "-h" || a == "--help" || a == "help") { Console.Write(Usage); return 0; }
            else pos.Add(a);
        }
        if (pos.Count == 0) { Console.Write(Usage); return 1; }

        var data = GameData.Load(gameFolder, opts.ContainsKey("--native-only"));
        foreach (string w in data.Warnings) Console.Error.WriteLine("warning: " + w);

        string cmd = pos[0].ToLowerInvariant();
        var rest = pos.Skip(1).ToList();
        switch (cmd)
        {
            case "find": return Find(data, string.Join(" ", rest));
            case "item": return ShowItem(data, string.Join(" ", rest));
            case "replicate": return Replicate(data, string.Join(" ", rest), opts);
            case "pieces": return ListPieces(data, rest);
            case "templates": return ListTemplates(data);
            case "design": return Design(data, rest);
            case "batch": return Batch(data);
            case "rank": return Rank(data, opts);
            case "profile": return Profile(data, string.Join(" ", rest), opts);
            case "optimize": return Optimize(data, rest, opts);
            case "info":
                Console.WriteLine("Modules loaded, in order: " + string.Join(", ", data.LoadedModules));
                Console.WriteLine($"Crafting pieces: {data.Objects.GetObjectTypeList<CraftingPiece>().Count}, templates: {data.Objects.GetObjectTypeList<CraftingTemplate>().Count}, crafted items: {data.Items.Count}");
                return 0;
            default: Console.Error.WriteLine($"Unknown command \"{pos[0]}\".\n"); Console.Write(Usage); return 1;
        }
    }

    // ---- commands ---------------------------------------------------------

    private static int Find(GameData data, string text)
    {
        var hits = data.Items.Values.Where(d => d.Id.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0
                                             || d.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                                    .OrderBy(d => d.Name).ThenBy(d => d.Id).ToList();
        if (hits.Count == 0) { Console.WriteLine($"No crafted item matches \"{text}\". (Non-crafted items cannot be smithed.)"); return 1; }
        foreach (var d in hits) Console.WriteLine($"{d.Id,-40} {d.Name,-36} {d.Template,-22} [{d.Module}]");
        return 0;
    }

    private static int ShowItem(GameData data, string query)
    {
        var def = Resolve(data, query);
        if (def == null) return 1;
        var b = FromDef(data, def);
        if (b == null) return 1;
        var r = Calculator.Evaluate(b);
        Console.WriteLine($"{def.Name} ({def.Id}) from {def.Module}, template {def.Template}");
        PrintBuild(b, r, null);
        return 0;
    }

    private static int Design(GameData data, List<string> a)
    {
        var b = ParseDesign(data, a);
        if (b == null) return 1;
        var r = Calculator.Evaluate(b);
        if (r == null) { Console.Error.WriteLine("The game rejected this design (a piece is not usable with this template)."); return 1; }
        PrintBuild(b, r, null);
        return 0;
    }

    private static int Batch(GameData data)
    {
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            var a = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (a.Count == 0 || a[0].StartsWith("#")) continue;
            var b = ParseDesign(data, a);
            var r = b == null ? null : Calculator.Evaluate(b);
            Console.WriteLine(r == null ? line + " | invalid" : line + " | " + OneLine(r));
        }
        return 0;
    }

    private static int Rank(GameData data, Dictionary<string, string> opts)
    {
        float speed = opts.TryGetValue("--speed", out var sp) ? float.Parse(sp, CultureInfo.InvariantCulture) : 10f;
        int top = opts.TryGetValue("--top", out var tp) ? int.Parse(tp) : 25;
        int minReach = opts.TryGetValue("--min-reach", out var mr) ? int.Parse(mr) : 0;
        opts.TryGetValue("--class", out var cls);
        string sort = opts.TryGetValue("--sort", out var so) ? so.ToLowerInvariant() : "mounted";

        var rows = new List<(CraftedItemDef def, Result r, UsageStats u, float mounted)>();
        foreach (var def in data.Items.Values)
        {
            var b = FromDef(data, def);
            var r = b == null ? null : Calculator.Evaluate(b);
            if (r == null) continue;
            foreach (var u in r.Usages)
            {
                if (u.IsMissile || u.SwingType == "-" || u.SwingDamage <= 0) continue;
                if (u.Length < minReach) continue;
                if (cls != null && u.Id.IndexOf(cls, StringComparison.OrdinalIgnoreCase) < 0
                                && u.WeaponClass.IndexOf(cls, StringComparison.OrdinalIgnoreCase) < 0) continue;
                rows.Add((def, r, u, Calculator.SwingDamageAtSpeed(u, r.Weight, speed)));
            }
        }
        IEnumerable<(CraftedItemDef def, Result r, UsageStats u, float mounted)> ordered = sort switch
        {
            "foot" => rows.OrderByDescending(x => x.u.SwingDamage),
            "reach" => rows.OrderByDescending(x => x.u.Length),
            "speed" => rows.OrderByDescending(x => x.u.SwingSpeed),
            _ => rows.OrderByDescending(x => x.mounted),
        };
        Console.WriteLine($"{"Item",-34} {"Usage",-26} {"Type",-6} {"Reach",5} {"SwSpd",5} {"SwDmg",5} {"@" + speed.ToString("0", CultureInfo.InvariantCulture) + "m/s",6} {"Hand",4} {"Wt",5} {"Cap",-10} Id");
        foreach (var x in ordered.Take(top))
            Console.WriteLine($"{Trunc(x.def.Name, 34),-34} {Trunc(x.u.Id, 26),-26} {Trunc(x.u.SwingType, 6),-6} {x.u.Length,5} {x.u.SwingSpeed,5} {x.u.SwingDamage,5} {x.mounted,6:0} {x.u.Handling,4} {x.r.Weight,5:0.00} {x.r.QualityCap,-10} {x.def.Id}");
        Console.WriteLine($"{rows.Count} usages matched. Damage ignores armor, perks and the quality bonus; the gallop column assumes a head-on hit.");
        return 0;
    }

    private static int Profile(GameData data, string query, Dictionary<string, string> opts)
    {
        float speed = opts.TryGetValue("--speed", out var sp) ? float.Parse(sp, CultureInfo.InvariantCulture) : 10f;
        var words = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        bool isDesign = (words.Count == 5 || words.Count == 9) && data.Objects.GetObject<CraftingTemplate>(words[0]) != null;
        var def = isDesign ? null : Resolve(data, query);
        var b = isDesign ? ParseDesign(data, words) : def == null ? null : FromDef(data, def);
        var r = b == null ? null : Calculator.Evaluate(b);
        if (r == null) return 1;
        Console.WriteLine($"{(isDesign ? "Design" : $"{def.Name} ({def.Id})")}, weight {r.Weight:0.00}. Swing damage by where the hit lands (cm from the hands):");
        foreach (var u in r.Usages.Where(x => !x.IsMissile && x.SwingType != "-" && x.SwingDamage > 0))
        {
            Console.WriteLine($"  {u.Id} (reach {u.Length}, {u.SwingType})");
            var pts = new[] { 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f, 0.8f, 0.9f, 0.95f };
            Console.WriteLine("    at       " + string.Join("", pts.Select(p => $"{Math.Round(p * u.Length),6}")));
            Console.WriteLine("    standing " + string.Join("", pts.Select(p => $"{Calculator.SwingDamageAtPoint(u, r.Weight, p, 0),6:0}")));
            Console.WriteLine($"    {speed:0}m/s     " + string.Join("", pts.Select(p => $"{Calculator.SwingDamageAtPoint(u, r.Weight, p, speed),6:0}")));
            var fine = Enumerable.Range(5, 96).Select(k => k / 100f).Select(p => (p, d: Calculator.SwingDamageAtPoint(u, r.Weight, p, 0))).ToList();
            float peak = fine.Max(x => x.d);
            var strong = fine.Where(x => x.d >= 0.8f * peak).ToList();
            Console.WriteLine($"    strong zone (>= 80% of best, standing): {Math.Round(strong.First().p * u.Length)}-{Math.Round(strong.Last().p * u.Length)} cm from the hands");
        }
        return 0;
    }

    private static readonly float[] OuterHalf = { 0.5f, 0.55f, 0.6f, 0.65f, 0.7f, 0.75f, 0.8f, 0.85f, 0.9f, 0.95f };

    private static (double score, double mounted, double foot, UsageStats u) SwingScore(Result r, string usageId, int minReach, float speed)
    {
        var u = usageId != null ? r.Usages.FirstOrDefault(x => x.Id.Equals(usageId, StringComparison.OrdinalIgnoreCase))
                                : r.Usages.Where(x => !x.IsMissile && x.SwingType != "-").OrderByDescending(x => x.SwingDamage).FirstOrDefault();
        if (u == null || u.SwingDamage <= 0 || u.Length < minReach) return (double.MinValue, 0, 0, u);
        double mounted = OuterHalf.Average(p => Calculator.SwingDamageAtPoint(u, r.Weight, p, speed));
        double foot = OuterHalf.Average(p => Calculator.SwingDamageAtPoint(u, r.Weight, p, 0)) * u.SwingSpeed / 90.0;
        return (mounted + 1.5 * foot, mounted, foot, u);
    }

    private static int Optimize(GameData data, List<string> a, Dictionary<string, string> opts)
    {
        if (a.Count == 0) { Console.Error.WriteLine("optimize <template>"); return 1; }
        var t = data.Objects.GetObject<CraftingTemplate>(a[0]);
        if (t == null) { Console.Error.WriteLine($"No template \"{a[0]}\". Run: SmithingCalc templates"); return 1; }
        float speed = opts.TryGetValue("--speed", out var sp) ? float.Parse(sp, CultureInfo.InvariantCulture) : 10f;
        int minReach = opts.TryGetValue("--min-reach", out var mr) ? int.Parse(mr) : 100;
        int top = opts.TryGetValue("--top", out var tp) ? int.Parse(tp) : 3;
        opts.TryGetValue("--usage", out var usageId);
        string quality = opts.TryGetValue("--quality", out var q) ? q : "Legendary";
        double minAvg = quality.ToLowerInvariant() switch { "legendary" => 4.5, "masterwork" => 3.5, "fine" => 0, _ => double.NaN };
        if (double.IsNaN(minAvg)) { Console.Error.WriteLine("--quality must be Legendary, Masterwork or Fine."); return 1; }

        var cand = new List<CraftingPiece>[4];
        var slotsUsed = new List<int>();
        for (int i = 0; i < 4; i++)
        {
            cand[i] = t.IsPieceTypeUsable((CraftingPiece.PieceTypes)i)
                ? t.Pieces.Where(p => (int)p.PieceType == i && !p.IsHiddenOnDesigner).ToList() : new List<CraftingPiece>();
            if (cand[i].Count > 0) slotsUsed.Add(i);
        }
        int need = (int)Math.Ceiling(minAvg * slotsUsed.Count - 1e-9);
        var cache = new Dictionary<string, (double s, Result r)>();
        (double s, Result r) Eval(Build b)
        {
            if (cache.TryGetValue(b.Key, out var hit)) return hit;
            var r = Calculator.Evaluate(b);
            var v = (r == null ? double.MinValue : SwingScore(r, usageId, minReach, speed).score, r);
            return cache[b.Key] = v;
        }
        int TierSum(Build b) => slotsUsed.Sum(i => b.Pieces[i].PieceTier);

        // Starting points: every blade, with the highest-tier lightest piece in the other slots.
        var starts = new List<Build>();
        foreach (var blade in cand[0].Count > 0 ? cand[0] : new List<CraftingPiece> { null })
        {
            var b = new Build { Template = t };
            foreach (int i in slotsUsed)
                b.Pieces[i] = i == 0 && blade != null ? blade : cand[i].OrderByDescending(p => p.PieceTier).ThenBy(p => p.Weight).First();
            if (TierSum(b) >= need) starts.Add(b);
        }
        var seeds = starts.Select(b => (b, Eval(b).s)).Where(x => x.s > double.MinValue).OrderByDescending(x => x.s).Take(12).Select(x => x.b).ToList();
        if (Environment.GetEnvironmentVariable("SC_DEBUG") != null) Console.Error.WriteLine($"starts {starts.Count}, seeds {seeds.Count}, cache {cache.Count}, need {need}, slots {string.Join(",", slotsUsed)}, cand {string.Join(",", cand.Select(c => c.Count))}");
        if (seeds.Count == 0) { Console.WriteLine($"No {quality}-eligible design of {t.StringId} reaches --min-reach {minReach}."); return 1; }

        // Coordinate ascent over pieces (tier total kept >= need) and sliders.
        var results = new List<(double s, Build b, Result r)>();
        foreach (var seed in seeds)
        {
            var cur = seed.Clone();
            double curS = Eval(cur).s;
            for (bool improved = true; improved;)
            {
                improved = false;
                foreach (int i in slotsUsed)
                    foreach (var p in cand[i])
                    {
                        if (p == cur.Pieces[i]) continue;
                        var b = cur.Clone(); b.Pieces[i] = p; b.Scales[i] = 100;
                        if (TierSum(b) < need) continue;
                        double s2 = Eval(b).s;
                        if (s2 > curS + 1e-9) { cur = b; curS = s2; improved = true; }
                    }
                foreach (int i in slotsUsed.Where(i => cur.Pieces[i].Length > 0))
                    foreach (int d in new[] { -10, -5, -2, -1, 1, 2, 5, 10 })
                    {
                        var b = cur.Clone(); b.Scales[i] = Math.Max(MinScale, Math.Min(MaxScale, cur.Scales[i] + d));
                        if (b.Scales[i] == cur.Scales[i]) continue;
                        double s2 = Eval(b).s;
                        if (s2 > curS + 1e-9) { cur = b; curS = s2; improved = true; }
                    }
            }
            results.Add((curS, cur, Eval(cur).r));
        }

        // Pair moves on the best few: change two slots at once, which single moves cannot do once the
        // tier total sits exactly at the limit. Then re-run single moves and sliders.
        var polished = new List<(double s, Build b, Result r)>();
        foreach (var (s0, b0, _) in results.OrderByDescending(x => x.s).Take(4))
        {
            var cur = b0.Clone(); double curS = s0;
            for (bool improved = true; improved;)
            {
                improved = false;
                for (int x = 0; x < slotsUsed.Count; x++)
                    for (int y = x + 1; y < slotsUsed.Count; y++)
                    {
                        int i = slotsUsed[x], j = slotsUsed[y];
                        Build bestB = null; double bestS = curS;
                        foreach (var p in cand[i])
                            foreach (var p2 in cand[j])
                            {
                                if (p == cur.Pieces[i] || p2 == cur.Pieces[j]) continue;
                                var b = cur.Clone(); b.Pieces[i] = p; b.Pieces[j] = p2;
                                if (p.Length > 0) b.Scales[i] = 100;
                                if (p2.Length > 0) b.Scales[j] = 100;
                                if (TierSum(b) < need) continue;
                                double s2 = Eval(b).s;
                                if (s2 > bestS + 1e-9) { bestS = s2; bestB = b; }
                            }
                        if (bestB != null) { cur = bestB; curS = bestS; improved = true; }
                    }
                foreach (int i in slotsUsed)
                    foreach (var p in cand[i])
                    {
                        if (p == cur.Pieces[i]) continue;
                        var b = cur.Clone(); b.Pieces[i] = p; b.Scales[i] = 100;
                        if (TierSum(b) < need) continue;
                        double s2 = Eval(b).s;
                        if (s2 > curS + 1e-9) { cur = b; curS = s2; improved = true; }
                    }
                for (bool sl = true; sl;)
                {
                    sl = false;
                    foreach (int i in slotsUsed.Where(i => cur.Pieces[i].Length > 0))
                        foreach (int d in new[] { -10, -5, -2, -1, 1, 2, 5, 10 })
                        {
                            var b = cur.Clone(); b.Scales[i] = Math.Max(MinScale, Math.Min(MaxScale, cur.Scales[i] + d));
                            if (b.Scales[i] == cur.Scales[i]) continue;
                            double s2 = Eval(b).s;
                            if (s2 > curS + 1e-9) { cur = b; curS = s2; sl = true; improved = true; }
                        }
                }
            }
            polished.Add((curS, cur, Eval(cur).r));
        }
        results.AddRange(polished);
        var best = results.GroupBy(x => x.b.Key).Select(g => g.First()).OrderByDescending(x => x.s).Take(top).ToList();
        Console.WriteLine($"Best {quality}-eligible {t.StringId} builds for swinging (reach >= {minReach}, gallop {speed:0} m/s; {cache.Count} designs evaluated):");
        int n = 1;
        foreach (var (sc, b, r) in best)
        {
            var info = SwingScore(r, usageId, minReach, speed);
            Console.WriteLine($"\n#{n++}  score {sc:0}  (outer-half swing damage: {info.mounted:0} at a gallop, {info.foot * 90 / info.u.SwingSpeed:0} standing; usage {info.u.Id})");
            PrintBuild(b, r, null);
        }
        Console.WriteLine("\nSliders are counted from the center (0 = 100%). Pick every piece first: choosing a piece resets its slider.");
        return 0;
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s.Substring(0, n - 1) + "~";

    private static int ListTemplates(GameData data)
    {
        foreach (var t in data.Objects.GetObjectTypeList<CraftingTemplate>().OrderBy(t => t.StringId))
            Console.WriteLine($"{t.StringId,-28} {t.ItemType,-16} {t.Pieces.Count} pieces");
        return 0;
    }

    private static int ListPieces(GameData data, List<string> a)
    {
        if (a.Count == 0) { Console.Error.WriteLine("pieces <template> [slot]"); return 1; }
        var t = data.Objects.GetObject<CraftingTemplate>(a[0]);
        if (t == null) { Console.Error.WriteLine($"No template \"{a[0]}\". Run: SmithingCalc templates"); return 1; }
        int slot = a.Count > 1 ? SlotIndex(a[1]) : -1;
        foreach (var p in t.Pieces.Where(p => slot < 0 || (int)p.PieceType == slot)
                                   .OrderBy(p => p.PieceType).ThenBy(p => p.PieceTier).ThenBy(p => p.StringId))
        {
            string flags = (p.IsHiddenOnDesigner ? " hidden" : "") + (p.IsUnique ? " unique" : "") + (p.IsGivenByDefault ? " default" : "");
            Console.WriteLine($"{p.PieceType,-7} T{p.PieceTier}  {p.StringId,-34} {Text.Clean(p.Name.ToString()),-40} {p.Weight,5:0.00}kg{flags}");
        }
        return 0;
    }

    private static int Replicate(GameData data, string query, Dictionary<string, string> opts)
    {
        var def = Resolve(data, query);
        if (def == null) return 1;
        var orig = FromDef(data, def);
        if (orig == null) return 1;
        var reference = Calculator.Evaluate(orig);

        string quality = opts.TryGetValue("--quality", out var q) ? q : "Legendary";
        double minAvg = quality.ToLowerInvariant() switch { "legendary" => 4.5, "masterwork" => 3.5, "fine" => 0, _ => double.NaN };
        if (double.IsNaN(minAvg)) { Console.Error.WriteLine("--quality must be Legendary, Masterwork or Fine."); return 1; }
        string varyText = opts.TryGetValue("--vary", out var v) ? v : "guard,pommel";
        if (varyText.Equals("all", StringComparison.OrdinalIgnoreCase)) varyText = "blade,guard,handle,pommel";
        var vary = varyText.Split(',').Select(SlotIndex).ToHashSet();
        if (vary.Count == 0 || vary.Contains(-1)) { Console.Error.WriteLine("--vary takes blade, guard, handle, pommel (comma-separated) or all."); return 1; }
        int top = opts.TryGetValue("--top", out var tp) ? int.Parse(tp) : 3;
        long maxCombos = opts.TryGetValue("--max-combos", out var mc) ? long.Parse(mc) : 200000;

        Console.WriteLine($"Original: {def.Name} ({def.Id}), template {def.Template}");
        PrintBuild(orig, reference, null);
        if (reference.TierAverage >= minAvg)
        {
            Console.WriteLine($"\nThe exact original can already roll {quality}: forge it as above.");
            return 0;
        }

        // Candidate pieces per slot.
        var cand = new List<CraftingPiece>[4];
        int validSlots = 0;
        for (int i = 0; i < 4; i++)
        {
            bool usable = orig.Pieces[i] != null && orig.Template.IsPieceTypeUsable((CraftingPiece.PieceTypes)i);
            if (usable) validSlots++;
            cand[i] = !usable ? new List<CraftingPiece> { null }
                    : vary.Contains(i) ? orig.Template.Pieces.Where(p => (int)p.PieceType == i && !p.IsHiddenOnDesigner).ToList()
                    : new List<CraftingPiece> { orig.Pieces[i] };
        }
        int needTierSum = (int)Math.Ceiling(minAvg * validSlots - 1e-9);
        int maxPossible = cand.Sum(c => c.Max(p => p?.PieceTier ?? 0));
        if (maxPossible < needTierSum)
        {
            Console.WriteLine($"\n{quality} needs a tier total of {needTierSum} over {validSlots} pieces; changing only {string.Join(", ", vary.Select(i => SlotNames[i]))} reaches at most {maxPossible}.");
            Console.WriteLine("Allow more slots, for example --vary guard,handle,pommel or --vary all.");
            return 1;
        }
        long combos = cand.Aggregate(1L, (acc, c) => acc * c.Count);
        if (combos > maxCombos)
        {
            Console.WriteLine($"\n{combos:N0} piece combinations is more than --max-combos {maxCombos:N0}. Vary fewer slots or raise the limit.");
            return 1;
        }

        // Stage 1: every combination that meets the tier target, at the original sizes (100% for new pieces).
        var stage1 = new List<(double d, Build b, Result r)>();
        int dropped = 0;
        foreach (var combo in Product(cand))
        {
            if (combo.Sum(p => p?.PieceTier ?? 0) < needTierSum) continue;
            var b = new Build { Template = orig.Template };
            for (int i = 0; i < 4; i++)
            {
                b.Pieces[i] = combo[i];
                b.Scales[i] = combo[i] == orig.Pieces[i] ? orig.Scales[i] : 100;
            }
            var r = Calculator.Evaluate(b);
            if (r == null || reference.Usages.Any(u => r.Usages.All(x => x.Id != u.Id))) { dropped++; continue; }
            stage1.Add((Calculator.Distance(r, reference), b, r));
        }
        if (stage1.Count == 0)
        {
            Console.WriteLine($"\nNo combination meets {quality} while keeping every usage of the original ({dropped} lost a usage).");
            return 1;
        }

        // Stage 2: tune all four sliders for the most promising combinations.
        var tuned = stage1.OrderBy(x => x.d).Take(Math.Max(25, top * 6))
                          .Select(x => Tune(x.b, reference))
                          .GroupBy(x => string.Join("|", x.b.Pieces.Select(p => p?.StringId)))
                          .Select(g => g.OrderBy(x => x.d).First())
                          .OrderBy(x => x.d).ThenBy(x => x.b.Pieces.Sum(p => p?.PieceTier ?? 0))
                          .Take(top).ToList();

        Console.WriteLine($"\nClosest {quality}-eligible builds ({stage1.Count} piece combinations checked, sliders tuned on the best):");
        int n = 1;
        foreach (var (d, b, r) in tuned)
        {
            Console.WriteLine($"\n#{n++}  difference score {d:0.0} (0 = identical stats)");
            PrintBuild(b, r, reference);
        }
        Console.WriteLine("\nSliders are counted from the center (0 = 100%). Negative is left. Pick every piece first:");
        Console.WriteLine("choosing a piece resets its slider to the center.");
        return 0;
    }

    // ---- search helpers -----------------------------------------------------

    private static (double d, Build b, Result r) Tune(Build start, Result reference)
    {
        var slots = Enumerable.Range(0, 4).Where(i => start.Pieces[i] != null && start.Pieces[i].Length > 0).ToArray();
        var best = (d: double.MaxValue, b: start, r: (Result)null);
        var cache = new Dictionary<string, (double, Result)>();

        (double, Result) Score(Build b)
        {
            if (cache.TryGetValue(b.Key, out var hit)) return hit;
            var r = Calculator.Evaluate(b);
            var s = (r == null ? double.MaxValue : Calculator.Distance(r, reference), r);
            cache[b.Key] = s;
            return s;
        }

        // Several starting points: the given sizes, and new pieces at either end of the slider.
        var starts = new List<Build> { start.Clone() };
        foreach (int s in new[] { MinScale, MaxScale })
        {
            var b = start.Clone();
            foreach (int i in slots) if (start.Scales[i] == 100) b.Scales[i] = s;
            starts.Add(b);
        }

        foreach (var s0 in starts)
        {
            var cur = s0; var (curD, curR) = Score(cur);
            bool improved = true;
            while (improved)
            {
                improved = false;
                foreach (var nb in Neighbours(cur, slots))
                {
                    var (d, r) = Score(nb);
                    if (d < curD - 1e-9) { cur = nb; curD = d; curR = r; improved = true; }
                }
            }
            if (curD < best.d) best = (curD, cur, curR);
        }
        return best;
    }

    private static IEnumerable<Build> Neighbours(Build b, int[] slots)
    {
        int[] steps = { -1, 1, -2, 2, -5, 5 };
        foreach (int i in slots)
            foreach (int s in steps)
            {
                int v = b.Scales[i] + s;
                if (v < MinScale || v > MaxScale) continue;
                var nb = b.Clone(); nb.Scales[i] = v; yield return nb;
            }
        for (int x = 0; x < slots.Length; x++)
            for (int y = x + 1; y < slots.Length; y++)
                foreach (int sx in new[] { -1, 1 })
                    foreach (int sy in new[] { -1, 1 })
                    {
                        int vx = b.Scales[slots[x]] + sx, vy = b.Scales[slots[y]] + sy;
                        if (vx < MinScale || vx > MaxScale || vy < MinScale || vy > MaxScale) continue;
                        var nb = b.Clone(); nb.Scales[slots[x]] = vx; nb.Scales[slots[y]] = vy; yield return nb;
                    }
    }

    private static IEnumerable<CraftingPiece[]> Product(List<CraftingPiece>[] c)
    {
        foreach (var a in c[0]) foreach (var b in c[1]) foreach (var d in c[2]) foreach (var e in c[3])
            yield return new[] { a, b, d, e };
    }

    // ---- parsing and output -------------------------------------------------

    private static CraftedItemDef Resolve(GameData data, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) { Console.Error.WriteLine("Give an item id or name. Use: SmithingCalc find <text>"); return null; }
        if (data.Items.TryGetValue(query, out var def)) return def;
        var byName = data.Items.Values.Where(d => string.Equals(d.Name, query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count == 1) return byName[0];
        if (byName.Count > 1)
        {
            Console.Error.WriteLine($"Several items are named \"{query}\"; use an id:");
            foreach (var d in byName) Console.Error.WriteLine($"  {d.Id,-40} [{d.Module}]");
            return null;
        }
        Console.Error.WriteLine($"No crafted item \"{query}\". Try: SmithingCalc find {query}");
        return null;
    }

    private static Build FromDef(GameData data, CraftedItemDef def)
    {
        var t = data.Objects.GetObject<CraftingTemplate>(def.Template);
        if (t == null) { Console.Error.WriteLine($"Template \"{def.Template}\" is not loaded."); return null; }
        var b = new Build { Template = t };
        for (int i = 0; i < 4; i++)
        {
            if (def.PieceIds[i] == null)
            {
                // Some item definitions leave a slot out (most lances have no guard or pommel). The forge
                // cannot: every slot the template has holds a piece, at least its weightless "None" piece,
                // which counts as tier 1 for the quality cap. Use that piece so the copy is what you can forge.
                if (!t.IsPieceTypeUsable((CraftingPiece.PieceTypes)i)) continue;
                b.Pieces[i] = t.Pieces.Where(p => (int)p.PieceType == i && p.Weight == 0 && p.Length == 0 && !p.IsHiddenOnDesigner)
                                      .OrderByDescending(p => p.IsGivenByDefault).ThenBy(p => p.PieceTier).ThenBy(p => p.StringId)
                                      .FirstOrDefault();
                if (b.Pieces[i] != null)
                    Console.WriteLine($"Note: the item data has no {SlotNames[i].ToLowerInvariant()}; the forge needs one, so the copy uses \"{Text.Clean(b.Pieces[i].Name.ToString())}\" (tier {b.Pieces[i].PieceTier}, no weight). Stats are unchanged.");
                continue;
            }
            b.Pieces[i] = data.Objects.GetObject<CraftingPiece>(def.PieceIds[i]);
            if (b.Pieces[i] == null) { Console.Error.WriteLine($"Piece \"{def.PieceIds[i]}\" is not loaded."); return null; }
            b.Scales[i] = def.Scales[i];
        }
        return b;
    }

    private static Build ParseDesign(GameData data, List<string> a)
    {
        if (a.Count != 5 && a.Count != 9) { Console.Error.WriteLine("design <template> <blade> <guard> <handle> <pommel> [4 sizes]"); return null; }
        var t = data.Objects.GetObject<CraftingTemplate>(a[0]);
        if (t == null) { Console.Error.WriteLine($"No template \"{a[0]}\"."); return null; }
        var b = new Build { Template = t };
        for (int i = 0; i < 4; i++)
        {
            string id = a[1 + i];
            if (id != "-")
            {
                b.Pieces[i] = data.Objects.GetObject<CraftingPiece>(id);
                if (b.Pieces[i] == null) { Console.Error.WriteLine($"No piece \"{id}\"."); return null; }
            }
            if (a.Count == 9) b.Scales[i] = int.Parse(a[5 + i], CultureInfo.InvariantCulture);
        }
        return b;
    }

    private static int SlotIndex(string s) => s.Trim().ToLowerInvariant() switch
    {
        "blade" or "head" => 0, "guard" => 1, "handle" or "shaft" or "grip" => 2, "pommel" => 3, _ => -1,
    };

    private static string Slider(int scale) => scale == 100 ? "0" : (scale > 100 ? "+" : "") + (scale - 100);

    private static void PrintBuild(Build b, Result r, Result reference)
    {
        for (int i = 0; i < 4; i++)
        {
            var p = b.Pieces[i];
            if (p == null) { Console.WriteLine($"  {SlotNames[i],-7} (not used)"); continue; }
            string size = p.Length > 0 ? $"slider {Slider(b.Scales[i]),3} ({b.Scales[i]}%)" : "size has no effect";
            Console.WriteLine($"  {SlotNames[i],-7} {Text.Clean(p.Name.ToString()),-38} {p.StringId,-30} T{p.PieceTier}  {size}");
        }
        Console.WriteLine($"  Tier average {r.TierAverage:0.00} -> best possible quality: {r.QualityCap}");
        Console.WriteLine($"  Weight {r.Weight:0.00}{Delta(r.Weight, reference?.Weight)}");
        foreach (var u in r.Usages)
        {
            var o = reference?.Usages.FirstOrDefault(x => x.Id == u.Id);
            string line = $"    {u.Id,-28} reach {u.Length}{D(u.Length, o?.Length)}  thrust spd {u.ThrustSpeed}{D(u.ThrustSpeed, o?.ThrustSpeed)}"
                        + $"  swing spd {u.SwingSpeed}{D(u.SwingSpeed, o?.SwingSpeed)}  thrust dmg {u.ThrustDamage}{D(u.ThrustDamage, o?.ThrustDamage)}"
                        + $"  swing dmg {u.SwingDamage}{D(u.SwingDamage, o?.SwingDamage)}  handling {u.Handling}{D(u.Handling, o?.Handling)}";
            if (u.IsMissile)
                line += $"  missile spd {u.MissileSpeed}{D(u.MissileSpeed, o?.MissileSpeed)}  accuracy {u.Accuracy}{D(u.Accuracy, o?.Accuracy)}  stack {u.Stack}{D(u.Stack, o?.Stack)}";
            Console.WriteLine(line);
        }
    }

    private static string OneLine(Result r) =>
        $"w {r.Weight:0.00} tierAvg {r.TierAverage:0.00} cap {r.QualityCap} || " + string.Join(" || ", r.Usages.Select(u =>
            $"{u.Id}: reach {u.Length} tspd {u.ThrustSpeed} sspd {u.SwingSpeed} tdmg {u.ThrustDamage} sdmg {u.SwingDamage} hnd {u.Handling}"
            + (u.IsMissile ? $" mspd {u.MissileSpeed} acc {u.Accuracy} stack {u.Stack}" : "")));

    private static string D(int v, int? o) => o == null || o == v ? "" : $" ({(v > o ? "+" : "")}{v - o})";
    private static string Delta(float v, float? o) => o == null || Math.Abs(v - o.Value) < 0.005 ? "" : $" ({(v > o ? "+" : "")}{v - o:0.00})";
}
