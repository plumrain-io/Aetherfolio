using System.Text;

using Lumina.Text.Expressions;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;

namespace Aetherfolio.Game;

/// <summary>保留游戏菜单模板的静态文字，只允许已核实的栏位数量占位符。</summary>
internal sealed record RetainerMenuLabel(string Prefix, string? Suffix, string Separator)
{
    private static readonly UTF8Encoding TextEncoding = new(false, true);

    internal static RetainerMenuLabel? Create(ReadOnlySeStringSpan source)
    {
        if (source.ByteLength is < 1 or > 511)
            return null;

        var literal = new StringBuilder();
        string? prefix = null;
        var separator = "";
        try
        {
            foreach (var payload in source)
            {
                if (payload.Type == ReadOnlySePayloadType.Text)
                {
                    literal.Append(TextEncoding.GetString(payload.Body));
                    continue;
                }
                if (IsFormatting(payload))
                    continue;
                if (prefix is not null || payload.Type != ReadOnlySePayloadType.Macro
                    || payload.MacroCode != MacroCode.Kilo || payload.ExpressionCount != 2
                    || !payload.TryGetExpression(out var count, out var grouping)
                    || !count.TryGetParameterExpression(out var parameter, out var operand)
                    || parameter != ExpressionType.LocalNumber || !operand.TryGetUInt(out var number) || number != 1
                    || !grouping.TryGetString(out var groupingText))
                    return null;

                separator = TextEncoding.GetString(groupingText.Data);
                if (separator is not ("," or "." or " " or "\u00a0"))
                    return null;
                prefix = literal.ToString();
                literal.Clear();
            }
        }
        catch (ArgumentException)
        {
            return null;
        }

        var result = prefix is null
            ? new RetainerMenuLabel(literal.ToString(), null, "")
            : new RetainerMenuLabel(prefix, literal.ToString(), separator);
        return string.IsNullOrWhiteSpace(result.Prefix) ? null : result;
    }

    internal bool Matches(string text)
    {
        if (Suffix is null)
            return text == Prefix;
        if (text.Length <= Prefix.Length + Suffix.Length
            || !text.StartsWith(Prefix, StringComparison.Ordinal) || !text.EndsWith(Suffix, StringComparison.Ordinal))
            return false;

        var count = text.AsSpan(Prefix.Length, text.Length - Prefix.Length - Suffix.Length);
        if (count.Length > 14)
            return false;
        for (var i = 0; i < count.Length; i++)
        {
            if (char.IsAsciiDigit(count[i]))
                continue;
            if (i == 0 || i == count.Length - 1 || !char.IsAsciiDigit(count[i - 1])
                || !count[i..].StartsWith(Separator, StringComparison.Ordinal))
                return false;
            i += Separator.Length - 1;
            if (i + 1 >= count.Length || !char.IsAsciiDigit(count[i + 1]))
                return false;
        }
        return true;
    }

    internal static bool VisibleText(ReadOnlySpan<byte> bytes, out string text)
    {
        text = "";
        try
        {
            var source = new ReadOnlySeStringSpan(bytes);
            foreach (var payload in source)
            {
                if (payload.Type == ReadOnlySePayloadType.Text)
                    _ = TextEncoding.GetCharCount(payload.Body);
                else if (!IsFormatting(payload) && !(payload.Type == ReadOnlySePayloadType.Macro
                    && payload.MacroCode == MacroCode.Icon && payload.ExpressionCount == 1
                    && payload.TryGetExpression(out var icon) && icon.TryGetUInt(out _)))
                    return false;
            }
            text = source.ToString();
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsFormatting(ReadOnlySePayloadSpan payload)
        => payload.Type == ReadOnlySePayloadType.Macro
            && payload.MacroCode is MacroCode.Color or MacroCode.EdgeColor or MacroCode.ShadowColor
                or MacroCode.ColorType or MacroCode.EdgeColorType or MacroCode.Bold or MacroCode.Italic
            && payload.Validate();
}
