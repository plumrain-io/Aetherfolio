using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>列集合变化时使用独立ImGui身份，防止旧列宽被套到另一个布局；名称始终占主要宽度。</summary>
internal readonly record struct RetainerVentureLayout(int Mode)
{
    public static IReadOnlyList<string> FilterKeys
    {
        get;
    } = Array.AsReadOnly(new[]
    {
        "item", "task", "quantities", "duration", "itemLevel", "gathering"
    });

    public bool Compact => Mode > 0;
    public bool Narrow => Mode == 2;
    public int ColumnCount => Narrow ? 2 : Compact ? 4 : 6;
    public string TableId => Mode switch
    {
        2 => "retainer.venture.rows.narrow.v2",
        1 => "retainer.venture.rows.compact.v2",
        _ => "retainer.venture.rows.full.v2"
    };

    public static RetainerVentureLayout ForWidth(float width)
        => new(width < AetherfolioTheme.Space(540) ? 2 : width < AetherfolioTheme.Space(850) ? 1 : 0);

    public float Weight(uint column) => column switch
    {
        1 => Narrow ? 1.5f : 3.2f,
        2 => Narrow ? 1.5f : 1.7f,
        3 => 1.65f,
        4 => 1.2f,
        _ => 1f
    };

    public void SetupColumn(string header, uint column)
        => ImGui.TableSetupColumn(header, ImGuiTableColumnFlags.WidthStretch, Weight(column), column);
}
