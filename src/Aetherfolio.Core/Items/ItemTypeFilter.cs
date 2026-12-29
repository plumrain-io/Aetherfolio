namespace Aetherfolio.Core;

/// <summary>只持有类型事实，不引用完整物品定义或游戏表行。</summary>
public sealed record ItemTypeFacts(GameItemCategory? Category, bool? Equippable);

/// <summary>物品和配方产物共用的类型条件；缺失事实不能证明命中受限类型。</summary>
public sealed record ItemTypeFilter(int? Group = null, string Category = "", bool? Equippable = null)
{
    public bool Matches(string category, GameItemCategory? nativeCategory, bool? equippable)
        => (!Group.HasValue || nativeCategory?.MajorOrder == Group)
            && (Category.Length == 0 || Category == category)
            && (!Equippable.HasValue || equippable == Equippable);
}
