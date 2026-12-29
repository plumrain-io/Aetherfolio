using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private string? shortcutPrefixDraft;

    private void DrawShortcutSettings()
    {
        if (state.Shortcuts is not { } shortcuts)
            return;
        Section("command.settings.title");
        shortcutPrefixDraft ??= shortcuts.Prefix;
        ImGui.BeginDisabled(!shortcuts.CanConfigure);
        try
        {
            ImGui.TextUnformatted(T("command.settings.prefix"));
            ImGui.SetNextItemWidth(Math.Max(1, Math.Min(Theme.Space(180), ImGui.GetContentRegionAvail().X)));
            TextInput.Draw("###settings.commandPrefix", ref shortcutPrefixDraft, ShortcutCommands.MaximumPrefixLength + 1);
            var valid = ShortcutCommands.TryNormalize(shortcutPrefixDraft, out var prefix);
            if (valid)
                Theme.Wrapped(string.Join(" · ", shortcuts.Preview(prefix).Select(x => x.Command)), true);
            else
                Theme.Wrapped(T("command.settings.invalid"), color: Theme.Warning);
            ImGui.BeginDisabled(!valid);
            try
            {
                if (Button("command.settings.apply", "settings.commandApply"))
                {
                    shortcuts.Apply(shortcutPrefixDraft);
                    if (!shortcuts.HasError)
                        shortcutPrefixDraft = shortcuts.Prefix;
                    state.Trace.Event("command.settings.apply", $"active={shortcuts.ActiveBindings.Count};state={shortcuts.FeedbackKey ?? "ready"}");
                }
            }
            finally
            {
                ImGui.EndDisabled();
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (shortcuts.FeedbackKey is { } feedback)
            Theme.Wrapped(T(feedback, new
            {
                commands = shortcuts.Conflicts
            }), color: shortcuts.HasError ? Theme.Warning : Theme.Success);
        if (shortcuts.ActiveBindings.Count == 0)
            Theme.Wrapped(T("command.settings.buttonsOnly"), true);
        else
        {
            foreach (var binding in shortcuts.ActiveBindings)
                Theme.Wrapped($"{binding.Command} → {binding.Help}");
        }
    }
}
