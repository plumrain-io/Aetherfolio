namespace Aetherfolio.Core;

public sealed record ItemConsumableEffect(uint ParameterId, string Parameter, bool Relative, int Value, int Maximum);

/// <summary>按品质保存静态食药参数；不计算角色实际增益、经验或恢复药效果。</summary>
public sealed class ItemConsumableDetails
{
    public IReadOnlyList<ItemConsumableEffect> Normal
    {
        get;
    }
    public IReadOnlyList<ItemConsumableEffect>? HighQuality
    {
        get;
    }
    public ItemConsumableDetails(IEnumerable<ItemConsumableEffect> normal, IEnumerable<ItemConsumableEffect>? highQuality = null)
    {
        Normal = Freeze(normal);
        HighQuality = highQuality is null ? null : Freeze(highQuality);
    }
    public IReadOnlyList<ItemConsumableEffect>? ForQuality(bool hq) => hq ? HighQuality : Normal;
    private static IReadOnlyList<ItemConsumableEffect> Freeze(IEnumerable<ItemConsumableEffect> effects)
    {
        var frozen = effects.ToArray();
        if (frozen.Length > 3 || frozen.Any(x => x is null || x.ParameterId == 0 || string.IsNullOrWhiteSpace(x.Parameter)
            || x.Value is < -128 or > 127 || x.Maximum is < 0 or > short.MaxValue)
            || frozen.Select(x => x.ParameterId).Distinct().Count() != frozen.Length)
            throw new InvalidDataException("Invalid consumable effects.");
        return Array.AsReadOnly(frozen);
    }
}
