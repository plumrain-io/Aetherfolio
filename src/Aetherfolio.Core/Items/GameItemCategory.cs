namespace Aetherfolio.Core;

/// <summary>原生类型来自ItemUICategory，市场分类来自ItemSearchCategory；不把标签或配方推断写成游戏类型。</summary>
public sealed record GameItemCategory(uint Id, string Name, int MajorOrder, int MinorOrder, uint SearchId, string SearchName);
