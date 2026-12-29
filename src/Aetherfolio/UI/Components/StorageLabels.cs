using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.UI;

public static class StorageLabels
{
    public static string Owner(Workspace state, int owner) => owner == 0 ? state.Text.T("common.current")
        : state.Privacy.Retainer(state.RetainerInventory.OwnerName(owner), state.Text.T("storage.retainerName", new
        {
            number = owner
        }));
    public static string SourceOwner(Workspace state, string source, int owner) => source switch
    {
        "equipped" => state.Text.T("storage.source.equipped"),
        "armory" => state.Text.T("storage.source.armory"),
        "saddlebag" => state.Text.T("storage.source.saddlebags"),
        _ => Owner(state, owner)
    };
    public static string Container(Workspace state, uint container) => container switch
    {
        EquippedInventory.ContainerId => state.Text.T("storage.source.equipped"),
        3500 => state.Text.T("storage.armory.mainHand"),
        3200 => state.Text.T("storage.armory.offHand"),
        3201 => state.Text.T("storage.armory.head"),
        3202 => state.Text.T("storage.armory.body"),
        3203 => state.Text.T("storage.armory.hands"),
        3205 => state.Text.T("storage.armory.legs"),
        3206 => state.Text.T("storage.armory.feet"),
        3207 => state.Text.T("storage.armory.ears"),
        3208 => state.Text.T("storage.armory.neck"),
        3209 => state.Text.T("storage.armory.wrists"),
        3300 => state.Text.T("storage.armory.rings"),
        3400 => state.Text.T("storage.armory.soulCrystals"),
        2001 or 12001 => state.Text.T("inventory.crystals"),
        12002 => state.Text.T("storage.retainerMarket"),
        12999 => state.Text.T("storage.retainerBagSummary"),
        4000 or 4001 => state.Text.T("storage.saddlebagPage", new { page = container - 3999 }),
        4100 or 4101 => state.Text.T("storage.premiumSaddlebagPage", new { page = container - 4097 }),
        >= 10000 and <= 10006 => state.Text.T("storage.retainerBag", new { page = container - 9999 }),
        _ => state.Text.T("inventory.bag", new { page = container + 1 })
    };
    public static string Position(Workspace state, StorageLocation location)
        => Position(state, location.Container, location.Slot, location.PositionKind, location.IsMarketEstimate);

    private static string Position(Workspace state, uint container, int slot, SlotPositionKind kind, bool estimated)
        => container == EquippedInventory.ContainerId && EquippedInventory.Part(slot) is { } part
            ? state.Text.T(EquipmentSlotChoices.TextKey(part))
            : state.Text.T(estimated ? "storage.marketEstimate" : kind == SlotPositionKind.Unknown ? "storage.positionUnknown"
                : kind == SlotPositionKind.Storage ? "storage.storageSlot" : "storage.displaySlot", new
                {
                    number = slot + 1
                });

    public static string Cell(Workspace state, string source, int owner, uint container, int slot, SlotPositionKind kind,
        bool estimated = false)
        => SourceOwner(state, source, owner) + " · "
            + (source == "equipped" ? "" : Container(state, container) + " · ")
            + Position(state, container, slot, kind, estimated);

    public static string Location(Workspace state, StorageLocation location)
        => Cell(state, location.Source, location.Owner, location.Container, location.Slot, location.PositionKind, location.IsMarketEstimate)
        + (location.Source is "current" or "equipped" or "armory" && location.Quality != DataQuality.Fresh
            ? " · " + state.Text.T("preview.notUpdated") : "");
}
