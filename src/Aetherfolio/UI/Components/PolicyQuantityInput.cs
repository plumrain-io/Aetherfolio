using System.Globalization;

using Aetherfolio.Core;

namespace Aetherfolio.UI;

/// <summary>持久化保留Int64；手工新输入按游戏资源规模限九位，旧值只允许原样保留或改到新范围。</summary>
internal static class PolicyQuantityInput
{
    public static bool TryParse(string value, out long quantity)
        => long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out quantity) && quantity >= 0;

    public static long EditorMaximum(long? original)
        => Math.Max(UserInputLimits.InventoryQuantity, original ?? 0);

    public static bool TryParseEdit(string value, long? original, out long quantity)
        => TryParse(value, out quantity) && (quantity <= UserInputLimits.InventoryQuantity || quantity == original);
}
