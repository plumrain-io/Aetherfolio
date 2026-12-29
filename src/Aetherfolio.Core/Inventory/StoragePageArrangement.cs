namespace Aetherfolio.Core;

/// <summary>只安排背包页的矩形，不改变任一页内槽位或真实位置映射。</summary>
public readonly record struct StoragePageArrangement(int Columns, bool CrystalsBeside)
{
    public static StoragePageArrangement Choose(float available, float pageWidth, float gap, int pages, float crystalWidth = 0)
    {
        if (!float.IsFinite(available) || !float.IsFinite(pageWidth) || !float.IsFinite(gap)
            || available <= 0 || pageWidth <= 0 || gap < 0 || pages <= 0)
            return new(1, false);
        bool Fits(int columns) => columns * pageWidth + (columns - 1) * gap <= available;
        var columns = pages == 4 ? Fits(4) ? 4 : Fits(2) ? 2 : 1
            : Math.Clamp((int)((available + gap) / (pageWidth + gap)), 1, Math.Min(3, pages));
        var gridWidth = columns * pageWidth + (columns - 1) * gap;
        return new(columns, crystalWidth > 0 && gridWidth + gap + crystalWidth <= available);
    }
}
