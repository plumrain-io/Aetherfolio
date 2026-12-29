namespace Aetherfolio.Core;

public enum CommandAction
{
    Open, Help, Item, Search, Goals, Retainers, Settings, ClearCache, Invalid
}
public sealed record ParsedCommand(CommandAction Action, string? Query = null, string? ErrorKey = null);

public sealed class CommandParser
{
    private readonly HashSet<CommandAction> enabled;
    public CommandParser(IEnumerable<CommandAction>? enabledActions = null)
        => enabled = new(enabledActions ?? [CommandAction.Item, CommandAction.Search, CommandAction.Goals, CommandAction.Retainers, CommandAction.Settings, CommandAction.ClearCache]);

    public ParsedCommand Parse(string? arguments)
    {
        var result = ParseCore(arguments);
        CoreTrace.Verbose(7000, $"command.parsed; action={result.Action}; error={result.ErrorKey ?? "none"}");
        return result;
    }

    private ParsedCommand ParseCore(string? arguments)
    {
        var input = arguments?.Trim() ?? "";
        if (input.Length == 0)
            return new(CommandAction.Open);
        var separator = -1;
        // 中文输入法全角空格与普通空格具有相同的分隔语义，查询内容本身保持原样。
        for (var i = 0; i < input.Length; i++)
            if (char.IsWhiteSpace(input[i]))
            {
                separator = i;
                break;
            }
        var command = separator < 0 ? input : input[..separator];
        var query = separator < 0 ? "" : input[(separator + 1)..].Trim();
        var action = command.ToLowerInvariant() switch
        {
            "help" => CommandAction.Help,
            "item" => CommandAction.Item,
            "search" => CommandAction.Search,
            "goals" => CommandAction.Goals,
            "retainers" => CommandAction.Retainers,
            "settings" => CommandAction.Settings,
            "clearcache" => CommandAction.ClearCache,
            _ => CommandAction.Invalid,
        };
        if (action == CommandAction.Invalid || (action != CommandAction.Help && !enabled.Contains(action)))
            return new(CommandAction.Invalid, ErrorKey: TextKeys.CommandUnknown);
        if (action is not (CommandAction.Item or CommandAction.Search) && query.Length > 0)
            return new(CommandAction.Invalid, ErrorKey: TextKeys.CommandUnexpectedArguments);
        return new(action, query.Length == 0 ? null : query);
    }

    public IReadOnlyList<CommandAction> EnabledActions => enabled.OrderBy(x => x).ToArray();
}
