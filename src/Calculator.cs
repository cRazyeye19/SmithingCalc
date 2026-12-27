using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.Core;
using TaleWorlds.Localization;

namespace SmithingCalc;

internal sealed class UsageStats
{
    public string Id;
    public bool IsMissile;
    public int Length, ThrustSpeed, SwingSpeed, ThrustDamage, SwingDamage, Handling, MissileSpeed, Accuracy, Stack;
    public string WeaponClass, SwingType, ThrustType;
    public float Inertia, CenterOfMass, SwingFactor;
}

internal sealed class Build
{
    public CraftingTemplate Template;
    public readonly CraftingPiece[] Pieces = new CraftingPiece[4];   // null = slot not used by the template
    public readonly int[] Scales = { 100, 100, 100, 100 };

    public Build Clone()
    {
        var b = new Build { Template = Template };
        Array.Copy(Pieces, b.Pieces, 4);
        Array.Copy(Scales, b.Scales, 4);
        return b;
    }

    public string Key => string.Join("|", Pieces.Select(p => p?.StringId ?? "-")) + "|" + string.Join(",", Scales);
}

internal sealed class Result
{
    public float Weight;
    public double TierAverage;
    public List<UsageStats> Usages = new List<UsageStats>();

    /// <summary>Best quality the forge can give this design (see DefaultSmithingModel.AdjustQualityRegardingDesignTier).</summary>
    public string QualityCap => TierAverage >= 4.5 ? "Legendary" : TierAverage >= 3.5 ? "Masterwork" : "Fine";
}

/// <summary>Runs the game's own crafted-weapon stat code (TaleWorlds.Core) on a design.</summary>
internal static class Calculator
{
    private static readonly MethodInfo GenerateCrafted =
        typeof(Crafting).GetNestedType("CraftedItemGenerationHelper", BindingFlags.NonPublic)
            .GetMethod("GenerateCraftedItem", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

    private static readonly MethodInfo InitCrafted =
        typeof(ItemObject).GetMethod("InitCraftedItemObject", BindingFlags.Static | BindingFlags.NonPublic);

    private static readonly TextObject Name = new TextObject("{=!}SmithingCalc");

    public static Result Evaluate(Build b)
    {
        var els = new WeaponDesignElement[4];
        for (int i = 0; i < 4; i++)
        {
            var type = (CraftingPiece.PieceTypes)i;
            els[i] = b.Pieces[i] == null || !b.Template.IsPieceTypeUsable(type)
                ? WeaponDesignElement.GetInvalidPieceForType(type)
                : WeaponDesignElement.CreateUsablePiece(b.Pieces[i], b.Scales[i]);
        }
        var design = new WeaponDesign(b.Template, Name, els);
        float weight = (float)Math.Round(design.UsedPieces.Sum(p => p.ScaledWeight), 2);   // as Crafting.GenerateItem
        var item = new ItemObject();
        object[] initArgs = { item, Name, null, els[0].CraftingPiece.AdditionalItemFlags, weight, 0.5f, design, b.Template.ItemType };
        InitCrafted.Invoke(null, initArgs);
        item = (ItemObject)GenerateCrafted.Invoke(null, new object[] { initArgs[0], design, null });
        if (item == null) return null;   // a piece is not valid for this template

        var valid = els.Where(e => e.IsValid).ToList();
        var r = new Result { Weight = item.Weight, TierAverage = valid.Average(e => (double)e.CraftingPiece.PieceTier) };
        if (item.Weapons == null) return r;
        foreach (var w in item.Weapons)
        {
            r.Usages.Add(new UsageStats
            {
                Id = w.WeaponDescriptionId,
                IsMissile = w.MissileSpeed > 0,
                Length = w.WeaponLength,
                ThrustSpeed = w.ThrustSpeed,
                SwingSpeed = w.SwingSpeed,
                ThrustDamage = w.ThrustDamage,
                SwingDamage = w.SwingDamage,
                Handling = w.Handling,
                MissileSpeed = w.MissileSpeed,
                Accuracy = w.Accuracy,
                Stack = w.MaxDataValue,
                WeaponClass = w.WeaponClass.ToString(),
                SwingType = w.SwingDamageType == DamageTypes.Invalid ? "-" : w.SwingDamageType.ToString(),
                ThrustType = w.ThrustDamageType == DamageTypes.Invalid ? "-" : w.ThrustDamageType.ToString(),
                Inertia = w.TotalInertia,
                CenterOfMass = w.CenterOfMass,
                SwingFactor = w.SwingDamageFactor,
            });
        }
        return r;
    }

    /// <summary>
    /// How far a result is from a reference: summed absolute differences of the stats the smithing
    /// screen shows, over every usage of the reference, plus 10 points per kg of weight difference.
    /// A missing usage costs 1000.
    /// </summary>
    public static double Distance(Result r, Result reference)
    {
        double d = 10 * Math.Abs(r.Weight - reference.Weight);
        foreach (var u in reference.Usages)
        {
            var c = r.Usages.FirstOrDefault(x => x.Id == u.Id);
            if (c == null) { d += 1000; continue; }
            d += Math.Abs(c.Length - u.Length) + Math.Abs(c.ThrustSpeed - u.ThrustSpeed) + Math.Abs(c.SwingSpeed - u.SwingSpeed)
               + Math.Abs(c.ThrustDamage - u.ThrustDamage) + Math.Abs(c.SwingDamage - u.SwingDamage) + Math.Abs(c.Handling - u.Handling);
            if (u.IsMissile)
                d += Math.Abs(c.MissileSpeed - u.MissileSpeed) + Math.Abs(c.Accuracy - u.Accuracy) + Math.Abs(c.Stack - u.Stack);
        }
        return d;
    }

    /// <summary>
    /// Swing damage with extra speed from movement, computed like the smithing screen's swing damage
    /// (Crafting.CraftingStats.CalculateSwingBaseDamage) but with the mission code's extra linear speed:
    /// 0.7 x the relative speed along the blow (MissionCombatMechanicsHelper.CalculateBaseMeleeBlowMagnitude).
    /// relativeSpeed 0 reproduces the screen's value. Ignores armor, perks and quality.
    /// </summary>
    public static float SwingDamageAtSpeed(UsageStats u, float weight, float relativeSpeed)
    {
        if (u.SwingType == "-" || u.SwingSpeed <= 0) return 0;
        // The item keeps only rounded swing speed and reach, so calibrate: the result at speed 0 is
        // scaled to the exact swing damage the game stored.
        float still = Magnitude(u, weight, 0f);
        return still <= 0 ? 0 : u.SwingDamage * Magnitude(u, weight, 0.7f * relativeSpeed) / still;
    }

    private static float Magnitude(UsageStats u, float weight, float extra)
    {
        float angular = u.SwingSpeed / 4.5454545f, reach = u.Length * 0.01f, best = 0;
        for (float p = 0.93f; p > 0.5f; p -= 0.05f)
            best = Math.Max(best, CombatStatCalculator.CalculateBaseBlowMagnitudeForSwing(angular, reach, weight, u.Inertia, u.CenterOfMass, p, extra));
        return best;
    }

    /// <summary>Swing damage when the hit lands at a given point along the weapon (0 = hands, 1 = tip),
    /// scaled so the best point at speed 0 equals the stored swing damage.</summary>
    public static float SwingDamageAtPoint(UsageStats u, float weight, float point, float relativeSpeed)
    {
        float still = Magnitude(u, weight, 0f);
        if (still <= 0) return 0;
        float m = CombatStatCalculator.CalculateStrikeMagnitudeForSwing(u.SwingSpeed / 4.5454545f, point, weight, u.Length * 0.01f, u.Inertia, u.CenterOfMass, 0.7f * relativeSpeed);
        return Math.Max(0, u.SwingDamage * m / still);
    }
}
