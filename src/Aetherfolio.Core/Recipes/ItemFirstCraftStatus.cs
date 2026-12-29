namespace Aetherfolio.Core;

/// <summary>关联配方的首次制作记录；未确认部分不能作为未制作证据。</summary>
public readonly record struct ItemFirstCraftStatus(int Total, int Completed, int Uncrafted)
{
    public bool AllComplete => Total > 0 && Completed == Total;
    public bool AllUncrafted => Total > 0 && Uncrafted == Total;
}
