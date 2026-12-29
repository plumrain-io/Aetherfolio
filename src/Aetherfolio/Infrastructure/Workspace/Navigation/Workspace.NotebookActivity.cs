using Aetherfolio.Core;

using Dalamud.Game.ClientState.Conditions;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private NotebookActivity ReadNotebookActivity()
    {
        var activity = NotebookActivity.None;
        if (conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51]
            || conditions[ConditionFlag.LoggingOut])
            activity |= NotebookActivity.Transition;
        if (conditions[ConditionFlag.Crafting] || conditions[ConditionFlag.PreparingToCraft]
            || conditions[ConditionFlag.ExecutingCraftingAction])
            activity |= NotebookActivity.Crafting;
        if (conditions[ConditionFlag.Gathering] || conditions[ConditionFlag.ExecutingGatheringAction]
            || conditions[ConditionFlag.Fishing])
            activity |= NotebookActivity.Gathering;
        if (conditions[ConditionFlag.InCombat])
            activity |= NotebookActivity.Combat;
        if (conditions[ConditionFlag.Casting])
            activity |= NotebookActivity.Casting;
        if (conditions[ConditionFlag.Occupied] || conditions[ConditionFlag.Occupied30] || conditions[ConditionFlag.Occupied33]
            || conditions[ConditionFlag.OccupiedInQuestEvent] || conditions[ConditionFlag.OccupiedInEvent]
            || conditions[ConditionFlag.OccupiedInCutSceneEvent]
            || conditions[ConditionFlag.Occupied38] || conditions[ConditionFlag.Occupied39] || conditions[ConditionFlag.TradeOpen]
            || conditions[ConditionFlag.OccupiedSummoningBell] || conditions[ConditionFlag.MeldingMateria]
            || conditions[ConditionFlag.Unconscious] || conditions[ConditionFlag.WatchingCutscene]
            || conditions[ConditionFlag.WatchingCutscene78])
            activity |= NotebookActivity.Occupied;
        return activity;
    }

    private InventoryActivityBlock ReadInventoryRefreshActivity(bool sessionReady)
    {
        if (!sessionReady)
            return InventoryActivityBlock.None;

        var activity = InventoryActivityBlock.None;
        if (conditions[ConditionFlag.Crafting])
            activity |= InventoryActivityBlock.Crafting;
        if (conditions[ConditionFlag.PreparingToCraft])
            activity |= InventoryActivityBlock.PreparingToCraft;
        if (conditions[ConditionFlag.ExecutingCraftingAction])
            activity |= InventoryActivityBlock.ExecutingCraftingAction;
        if (conditions[ConditionFlag.Gathering])
            activity |= InventoryActivityBlock.Gathering;
        if (conditions[ConditionFlag.ExecutingGatheringAction])
            activity |= InventoryActivityBlock.ExecutingGatheringAction;
        if (conditions[ConditionFlag.Fishing])
            activity |= InventoryActivityBlock.Fishing;
        return activity;
    }
}
