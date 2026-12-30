using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BattleTech;

namespace CustomComponents;

// IrianTech (TKT-170): the base game replaces some salvaged items with a random one without comparing the two.
// Keep the original unless the replacement costs more, is the same kind of item and has the same tech base (Clan or not).
[HarmonyPatch(typeof(Contract), "AddMechComponentToSalvage")]
public static class SalvageUpgradeRule
{
    // names that must match on both sides: they share a WeaponSubType with ordinary weapons (an AMS counts as a machine gun)
    private static readonly Regex Support = new(@"(^|_)(AMS|NARC|iNARC|TAG)(_|$)", RegexOptions.IgnoreCase);
    private static readonly Regex Clan = new(@"(^|_)(CLAN|CE)(_|$)", RegexOptions.IgnoreCase);
    // catch-all categories: sharing one says nothing about the kind of item
    private static readonly HashSet<string> CatchAll = new() { "Special", "AddOn" };

    // Runs last, so __state holds the item CustomComponents settled on (LootableDefault may replace it)
    [HarmonyPrefix]
    [HarmonyPriority(Priority.Last)]
    public static void Prefix(bool __runOriginal, Contract __instance, MechComponentDef def, ref State __state)
    {
        __state = __runOriginal && def != null ? new State { Def = def, Count = __instance.finalPotentialSalvage.Count } : null;
    }

    public class State
    {
        public MechComponentDef Def;
        public int Count;
    }

    [HarmonyPostfix]
    [HarmonyWrapSafe]
    public static void Postfix(Contract __instance, SimGameConstants sc, State __state)
    {
        var salvage = __instance.finalPotentialSalvage;
        if (__state == null || salvage.Count != __state.Count + 1)
        {
            return; // nothing was offered
        }

        var offered = salvage[salvage.Count - 1];
        var original = __state.Def;
        var replacement = offered.MechComponentDef;
        if (replacement == null || replacement.Description.Id == original.Description.Id)
        {
            return;
        }

        var reason = Refuse(original, replacement);
        if (reason == null)
        {
            SalvageSummary.Swapped(original, replacement);
            Log.SalvageProcess.Trace?.Log($"---- {original.Description.Id} upgraded to {replacement.Description.Id}");
            return;
        }

        Log.SalvageProcess.Trace?.Log($"---- {original.Description.Id} kept, not swapped for {replacement.Description.Id}: {reason}");

        // the same checks the base game would have applied to the original
        offered.MechComponentDef = original;
        offered.Description = new DescriptionDef(original.Description);
        offered.ComponentType = original.ComponentType;
        var tooRare = original.ComponentType != ComponentType.Weapon && original.Description.Rarity >= sc.Salvage.ItemAutoCullLevel;
        if (tooRare || !__instance.IsSalvageInContent(offered))
        {
            salvage.RemoveAt(salvage.Count - 1);
        }
    }

    // null when the swap is a real upgrade, otherwise why it is not
    public static string Refuse(MechComponentDef original, MechComponentDef replacement)
    {
        if (replacement.Description.Cost <= original.Description.Cost)
        {
            return "does not cost more";
        }

        if (IsClan(original.Description) != IsClan(replacement.Description))
        {
            return "different tech base";
        }

        if (replacement.CCFlags().NoSalvage || replacement.ComponentTags?.Contains("BLACKLISTED") == true)
        {
            return "not salvageable";
        }

        return SameKind(original, replacement) ? null : "different kind of item";
    }

    public static bool IsClan(DescriptionDef description)
    {
        return Clan.IsMatch(description.Id) || description.Manufacturer?.IndexOf("clan", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool SameKind(MechComponentDef a, MechComponentDef b)
    {
        if (a.ComponentType != b.ComponentType)
        {
            return false;
        }

        if (a.ComponentType == ComponentType.Weapon)
        {
            // the base game already picks from the same WeaponSubType
            return SupportKind(a.Description.Id) == SupportKind(b.Description.Id);
        }

        return SameGearKind(a.Description.Id, Categories(a), b.Description.Id, Categories(b));
    }

    // Items without a category (base game gear) are compared by name: Gear_Cockpit_..., Gear_Gyro_...
    public static bool SameGearKind(string idA, List<string> categoriesA, string idB, List<string> categoriesB)
    {
        if (categoriesA.Count > 0 && categoriesB.Count > 0)
        {
            return categoriesA.Any(x => !CatchAll.Contains(x) && categoriesB.Contains(x));
        }

        var partsA = idA.Split('_');
        var partsB = idB.Split('_');
        return partsA.Length > 2 && partsB.Length > 2 && partsA[0] == "Gear" && partsB[0] == "Gear"
            && string.Equals(partsA[1], partsB[1], StringComparison.OrdinalIgnoreCase);
    }

    public static string SupportKind(string id)
    {
        var match = Support.Match(id);
        return match.Success ? match.Groups[2].Value.ToUpperInvariant() : "";
    }

    private static List<string> Categories(MechComponentDef def)
    {
        return def.GetComponents<Category>().Select(x => x.CategoryID).ToList();
    }
}
