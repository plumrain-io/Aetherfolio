using Aetherfolio.Core;
using Aetherfolio.UI;

static class StoragePositionGridTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Storage preview assertion failed.");
    }
    private static StorageContainer Container(string source, int owner, uint id, int capacity, SlotPositionKind kind)
        => new(source, owner, id, capacity, DataQuality.Stale, false, kind, []);
    private static StorageLocation Location(StorageContainer container, int slot)
        => new(container.Source, container.Owner, container.Container, slot, 1, new(10), DataQuality.Stale, container.PositionKind);
    public static void Register(Action<string, Action> test)
    {
        test("Position preview maps every ordinary display slot to five columns and seven rows", () =>
        {
            foreach (var container in new[] { Container("current", 0, 0, 35, SlotPositionKind.Display), Container("retainer", 1, 10004, 35, SlotPositionKind.Display) })
            {
                var cells = new HashSet<(int Row, int Column)>();
                for (var slot = 0; slot < 35; slot++)
                {
                    var grid = StoragePositionGrid.Create(container, Location(container, slot))!;
                    Check(grid is { Columns: 5, Rows: 7, StorageOrder: false } && grid.Row == slot / 5 && grid.Column == slot % 5);
                    cells.Add((grid.Row, grid.Column));
                }
                Check(cells.Count == 35);
                Check(StoragePositionGrid.Create(container, Location(container, 16)) is { Row: 3, Column: 1 });
                Check(StoragePositionGrid.Create(container, Location(container, 34)) is { Row: 6, Column: 4 });
            }
        });
        test("Armory grids reflect 441 real slots including only one cell on the final soul crystal row", () =>
        {
            foreach (var kind in new[] { SlotPositionKind.Display, SlotPositionKind.Storage })
            {
                var total = 0;
                foreach (var id in ArmoryInventory.Containers)
                {
                    var capacity = id is 3500 or 3300 ? 50 : id == 3400 ? 26 : 35;
                    var page = Container("armory", 0, id, capacity, kind);
                    var last = StoragePositionGrid.Create(page, Location(page, capacity - 1))!;
                    Check(last.Columns == 5 && last.CellCount == capacity && last.Rows == (capacity + 4) / 5);
                    Check(last.Column == (id == 3400 ? 0 : 4) && last.Row == last.Rows - 1);
                    Check(last.StorageOrder == (kind == SlotPositionKind.Storage));
                    Check(StoragePositionGrid.Create(page, Location(page, capacity)) is null);
                    total += last.CellCount;
                }
                Check(total == 441 && total == ArmoryInventory.MaximumSlots);
            }
            foreach (var id in new uint[] { 3300, 3400, 3500, 3204 })
            {
                var bad = Container("armory", 0, id, 35, SlotPositionKind.Storage);
                Check(StoragePositionGrid.Create(bad, Location(bad, 0)) is null);
            }
        });
        test("Raw retainer preview uses actual twenty-five slot capacity and never pretends to be display order", () =>
        {
            var raw = Container("retainer", 1, 10006, 25, SlotPositionKind.Storage);
            Check(StoragePositionGrid.Create(raw, Location(raw, 24)) is { Rows: 5, Columns: 5, Row: 4, Column: 4, StorageOrder: true });
            var current = Container("current", 0, 3, 35, SlotPositionKind.Storage);
            Check(StoragePositionGrid.Create(current, Location(current, 34)) is { Rows: 7, Row: 6, Column: 4, StorageOrder: true });
            var wrong = Container("retainer", 1, 10000, 35, SlotPositionKind.Storage);
            Check(StoragePositionGrid.Create(wrong, Location(wrong, 1)) is null);
        });
        test("Crystal preview transposes type-major slots into six element rows and three type columns", () =>
        {
            foreach (var container in new[] { Container("current", 0, 2001, 18, SlotPositionKind.Display), Container("retainer", 1, 12001, 18, SlotPositionKind.Storage) })
            {
                var cells = new HashSet<(int Row, int Column)>();
                for (var slot = 0; slot < 18; slot++)
                {
                    var grid = StoragePositionGrid.Create(container, Location(container, slot))!;
                    Check(grid is { Columns: 3, Rows: 6, StorageOrder: false } && grid.Row == slot % 6 && grid.Column == slot / 6);
                    cells.Add((grid.Row, grid.Column));
                }
                Check(cells.Count == 18);
            }
        });
        test("Position preview rejects out-of-range unknown and mismatched container identities", () =>
        {
            var container = Container("current", 0, 0, 35, SlotPositionKind.Display);
            var location = Location(container, 0);
            Check(StoragePositionGrid.Create(null, location) is null);
            Check(StoragePositionGrid.Create(container, location with { Slot = -1 }) is null);
            Check(StoragePositionGrid.Create(container, location with { Slot = 35 }) is null);
            Check(StoragePositionGrid.Create(container, location with { Owner = 1 }) is null);
            Check(StoragePositionGrid.Create(container, location with { Source = "retainer" }) is null);
            Check(StoragePositionGrid.Create(container, location with { Container = 1 }) is null);
            Check(StoragePositionGrid.Create(container, location with { PositionKind = SlotPositionKind.Storage }) is null);
            var unknown = Container("current", 0, 5000, 35, SlotPositionKind.Display);
            Check(StoragePositionGrid.Create(unknown, Location(unknown, 0)) is null);
            var wrongShape = Container("current", 0, 2001, 35, SlotPositionKind.Display);
            Check(StoragePositionGrid.Create(wrongShape, Location(wrongShape, 0)) is null);
        });
    }
}
