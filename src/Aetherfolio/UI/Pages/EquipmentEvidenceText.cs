using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.UI;

internal static class EquipmentEvidenceText
{
    public static string Cabinet(Workspace state, CabinetEntry? entry)
    {
        if (entry == null)
            return state.Text.T("cabinet.unknown");
        if (entry.RowId is not { } row)
            return state.Text.T("cabinet.no");
        var evidence = state.Game.CabinetObservation;
        string Label(bool stored) => state.Text.T(stored ? "cabinet.present" : "cabinet.absent");
        var status = evidence.Current?.Contains(row) is { } live ? Label(live)
            : evidence.Last?.Contains(row) is { } previous && evidence.VerifiedAt is { } at
                ? state.Text.T("cabinet.history", new
                {
                    status = Label(previous),
                    time = at.ToLocalTime().ToString("g", state.Text.Culture)
                })
                : state.Text.T(state.Game.CabinetCompatible ? "cabinet.unread" : "cabinet.incompatible");
        return state.Text.T("cabinet.yes", new
        {
            category = entry.Category,
            status
        });
    }

    public static string Registration(Workspace state, uint id)
        => state.Text.T(state.Game.EquipmentMarks?.HasRegistration(id, DateTimeOffset.UtcNow) == true
            ? "gear.registered" : "gear.unknown");

    public static string? Marks(Workspace state, StorageLocation location)
    {
        var marks = state.Game.EquipmentMarks?.Read(location, DateTimeOffset.UtcNow);
        if (marks is null or InstanceMark.None)
            return null;
        var words = new List<string>();
        if (marks.Value.HasFlag(InstanceMark.Equipped))
            words.Add(state.Text.T("gear.equipped"));
        if (marks.Value.HasFlag(InstanceMark.Dyed))
            words.Add(state.Text.T("gear.dyed"));
        if (marks.Value.HasFlag(InstanceMark.Glamoured))
            words.Add(state.Text.T("gear.glamoured"));
        if (marks.Value.HasFlag(InstanceMark.Melded))
            words.Add(state.Text.T("gear.melded"));
        if (marks.Value.HasFlag(InstanceMark.Bonded))
            words.Add(state.Text.T("gear.bonded"));
        return string.Join(" · ", words);
    }
}
