using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace Aetherfolio.Game;

/// <summary>只替换 AF 自有的有界区块；不按可见标题或数量文本删除其他插件内容。</summary>
internal static class NativeItemTooltipPayload
{
    internal const uint StartCommand = 0xAF0101;
    internal const uint EndCommand = 0xAF0102;
    private static readonly byte[] LinkTerminatorBytes = RawPayload.LinkTerminator.Encode();

    public static SeString? Replace(SeString current, string? text,
        DalamudLinkPayload start, DalamudLinkPayload end)
    {
        var payloads = new List<Payload>(current.Payloads.Count + 6);
        for (var i = 0; i < current.Payloads.Count; i++)
        {
            var payload = current.Payloads[i];
            if (IsMarker(payload, end))
                return null; // 不完整或被修改的区块不猜边界。
            if (!IsMarker(payload, start))
            {
                payloads.Add(payload);
                continue;
            }

            var last = i + 1;
            for (; last < current.Payloads.Count && !IsMarker(current.Payloads[last], end); last++)
            {
                // 本区块只由纯文本和空链接的终止符组成。外部插入其他 payload 时保守放弃。
                if (current.Payloads[last] is not TextPayload && !IsTerminator(current.Payloads[last]))
                    return null;
            }
            if (last == current.Payloads.Count || last + 1 == current.Payloads.Count
                || !IsTerminator(current.Payloads[last + 1]))
                return null;
            i = last + 1;
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            // 空链接只作所有权标记，立即关闭，不让实际提示文字成为可点击链接。
            payloads.Add(start);
            payloads.Add(RawPayload.LinkTerminator);
            payloads.Add(new TextPayload("\n\n" + text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\r', '\n') + "\n\n"));
            payloads.Add(end);
            payloads.Add(RawPayload.LinkTerminator);
        }
        return new SeString(payloads);
    }

    private static bool IsMarker(Payload payload, DalamudLinkPayload marker)
        => payload is DalamudLinkPayload link && link.CommandId == marker.CommandId
            && string.Equals(link.Plugin, marker.Plugin, StringComparison.Ordinal);

    private static bool IsTerminator(Payload payload)
        => payload is RawPayload raw
            && raw.Encode().AsSpan().SequenceEqual(LinkTerminatorBytes);
}
