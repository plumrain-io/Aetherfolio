using Aetherfolio.Core;

namespace Aetherfolio.UI;

/// <summary>只描述所在容器内部的位置，不读取或推断其他格子的库存。</summary>
internal sealed record StoragePositionGrid
{
    public int Columns
    {
        get;
    }
    public int Rows
    {
        get;
    }
    public int Row
    {
        get;
    }
    public int Column
    {
        get;
    }
    public bool StorageOrder
    {
        get;
    }
    public int CellCount
    {
        get;
    }

    private StoragePositionGrid(int columns, int rows, int row, int column, bool storageOrder, int? cellCount = null)
    {
        CellCount = cellCount ?? columns * rows;
        Columns = columns;
        Rows = rows;
        Row = row;
        Column = column;
        StorageOrder = storageOrder;
    }

    public static StoragePositionGrid? Create(StorageContainer? container, StorageLocation location)
    {
        if (location.PositionKind == SlotPositionKind.Unknown || container is null || container.Source != location.Source || container.Owner != location.Owner
            || container.Container != location.Container || container.PositionKind != location.PositionKind
            || location.Slot < 0 || location.Slot >= container.Capacity || !Enum.IsDefined(location.PositionKind))
            return null;
        if (ArmoryInventory.IsPage(container))
            return new(5, (container.Capacity + 4) / 5, location.Slot / 5, location.Slot % 5,
                location.PositionKind == SlotPositionKind.Storage, container.Capacity);
        var current = container.Source == "current" && container.Owner == 0;
        var retainer = container.Source == "retainer" && container.Owner > 0;
        var saddlebag = container.Source == "saddlebag" && container.Owner == 0 && container.Container is 4000 or 4001 or 4100 or 4101;
        if (container.Capacity == 18 && (current && container.Container == 2001 || retainer && container.Container == 12001))
            // 六元素为行、碎晶/水晶/晶簇为列，原始序号按类型每组六项排列。
            return new(3, 6, location.Slot % 6, location.Slot / 6, false);
        if (container.Capacity == 35 && (current && container.Container <= 3 || saddlebag
            || retainer && container.Container is >= 10000 and <= 10004 && location.PositionKind == SlotPositionKind.Display))
            return new(5, 7, location.Slot / 5, location.Slot % 5, location.PositionKind == SlotPositionKind.Storage);
        if (retainer && container.Container is >= 10000 and <= 10006 && container.Capacity == 25
            && location.PositionKind == SlotPositionKind.Storage)
            return new(5, 5, location.Slot / 5, location.Slot % 5, true);
        return null;
    }
}
