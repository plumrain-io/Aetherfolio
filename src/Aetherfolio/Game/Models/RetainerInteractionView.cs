namespace Aetherfolio.Game;

public sealed record RetainerInteractionView(ulong Owner, bool ListOpen, bool MenuReady,
    bool InventoryOpen, bool TalkOpen, ulong ActiveToken, ulong SelectedToken, uint ObjectId, IReadOnlyList<ulong> Targets);
