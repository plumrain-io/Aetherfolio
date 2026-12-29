using System.Globalization;

namespace Aetherfolio.UI;

/// <summary>编辑期间保留原始文本，提交时才归一化；业务值始终在合法闭区间内。</summary>
internal sealed class IntegerRangeDraft
{
    public string LowerText = "";
    public string UpperText = "";
    private int? observedLower, observedUpper;

    public void Synchronize(int lower, int upper)
    {
        if (observedLower == lower && observedUpper == upper)
            return;
        LowerText = lower.ToString(CultureInfo.InvariantCulture);
        UpperText = upper.ToString(CultureInfo.InvariantCulture);
        observedLower = lower;
        observedUpper = upper;
    }

    public bool Commit(bool lowerEnd, ref int lower, ref int upper, int minimum, int maximum)
    {
        if (minimum > maximum || lower < minimum || upper > maximum || lower > upper)
            throw new ArgumentOutOfRangeException(nameof(minimum));
        var input = lowerEnd ? LowerText : UpperText;
        int next;
        if (input.Length == 0)
            next = lowerEnd ? minimum : maximum;
        else if (!int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out next))
        {
            // 负数、小数和溢出输入均不发布，恢复最后已提交值。
            next = lowerEnd ? lower : upper;
        }
        next = lowerEnd ? Math.Clamp(next, minimum, upper) : Math.Clamp(next, lower, maximum);
        var changed = next != (lowerEnd ? lower : upper);
        if (lowerEnd)
        {
            lower = next;
            LowerText = next.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            upper = next;
            UpperText = next.ToString(CultureInfo.InvariantCulture);
        }
        observedLower = lower;
        observedUpper = upper;
        return changed;
    }

    public void Reset()
    {
        observedLower = observedUpper = null;
        LowerText = UpperText = "";
    }
}
