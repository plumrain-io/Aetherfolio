using Dalamud.Configuration;
using Dalamud.Game.Command;
using Dalamud.Plugin.Services;

using Lumina.Excel.Sheets;

namespace Aetherfolio.Infrastructure;

public sealed class ShortcutConfiguration : PluginPreferences, IPluginConfiguration;

/// <summary>只用公开命令服务和静态TextCommand表，不调用游戏指针或执行命令。</summary>
public sealed class DalamudShortcutRegistry(ICommandManager commands, IDataManager data,
    IReadOnlyDictionary<ShortcutRoute, IReadOnlyCommandInfo.HandlerDelegate> handlers) : IShortcutRegistry
{
    private HashSet<string>? nativeCommands;

    public bool IsOccupied(string command)
    {
        nativeCommands ??= ReadNativeCommands();
        return nativeCommands.Contains(command) || commands.Commands.Keys.Any(x => string.Equals(x, command, StringComparison.OrdinalIgnoreCase));
    }

    private HashSet<string> ReadNativeCommands()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in data.GetExcelSheet<TextCommand>())
            foreach (var value in new[] { row.Command.ToString(), row.ShortCommand.ToString(), row.Alias.ToString(), row.ShortAlias.ToString() })
                if (value.StartsWith('/'))
                    result.Add(value);
        // 表不可用时不能假装已完成原生命令预检；设置页仍可保留按钮入口并显式重试。
        if (result.Count == 0)
            throw new InvalidDataException("Native command catalog unavailable.");
        return result;
    }

    public bool Add(ShortcutBinding binding) => commands.AddHandler(binding.Command,
        new CommandInfo(handlers[binding.Route]) { HelpMessage = binding.Help, ShowInHelp = true, DisplayOrder = binding.Order });

    public void UpdateHelp(ShortcutBinding binding)
    {
        // 宿主保留 AddHandler 传入的原对象。核对本实例的委托身份，不能仅按名称修改同名命令。
        if (!commands.Commands.TryGetValue(binding.Command, out var current) || current is not CommandInfo info
            || !ReferenceEquals(info.Handler, handlers[binding.Route]))
            throw new InvalidOperationException("Shortcut registration no longer belongs to this instance.");
        info.HelpMessage = binding.Help;
    }

    public bool Remove(string command) => commands.RemoveHandler(command);
}
