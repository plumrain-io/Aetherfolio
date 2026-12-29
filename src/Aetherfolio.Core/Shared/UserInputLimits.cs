namespace Aetherfolio.Core;

/// <summary>用户可编辑字段的字符上限；ImGui的UTF-8缓冲区长度不作为业务长度。</summary>
public static class UserInputLimits
{
    public const int TagName = 32;
    public const int SavedFilterName = 64;
    public const int CraftingListName = 80;
    // 物品名称片段与支持组合语法、正则和描述检索的查询分开。
    public const int ItemNameQuery = 128;
    public const int SearchExpression = 512;
    public const int SourceQuery = 128;
    public const int ColumnFilter = 128;
    public const int ItemNote = 2048;
    public const int MaximumCrafts = 9999;
    public const int MaximumGil = 999_999_999;
    // 手工库存条件/保留目标最多九位，覆盖当前角色实际资源规模；持久模型仍能保全旧Int64值。
    public const long InventoryQuantity = 999_999_999;
}
