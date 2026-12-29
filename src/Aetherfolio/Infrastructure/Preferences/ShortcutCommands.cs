using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public enum ShortcutRoute
{
    Main, Item, Search
}
public sealed record ShortcutBinding(string Command, ShortcutRoute Route, string Help, int Order);

public interface IShortcutRegistry
{
    bool IsOccupied(string command);
    bool Add(ShortcutBinding binding);
    void UpdateHelp(ShortcutBinding binding);
    bool Remove(string command);
}

/// <summary>整组预检与切换；不猜备用前缀，不抢占其他命令。只保存本实例成功取得的注册。</summary>
public sealed class ShortcutCommands : IDisposable
{
    public const string DefaultPrefix = "af";
    private readonly IShortcutRegistry registry;
    private readonly ITextLocalizer text;
    private readonly Action<string> save;
    private readonly Action<string, Exception> report;
    private readonly Dictionary<string, ShortcutBinding> owned = new(StringComparer.Ordinal);
    private readonly object sync = new();
    private bool disposed;
    public string Prefix { get; private set; } = DefaultPrefix;
    public bool CanConfigure { get; private set; } = true;
    public string? FeedbackKey
    {
        get; private set;
    }
    public string Conflicts { get; private set; } = "";
    public IReadOnlyList<ShortcutBinding> ActiveBindings { get; private set; } = [];
    public bool HasError => FeedbackKey is not null and not "command.settings.applied";

    public ShortcutCommands(IShortcutRegistry registry, ITextLocalizer text, Func<string> load,
        Action<string> save, Action<string, Exception> report)
    {
        this.registry = registry;
        this.text = text;
        this.save = save;
        this.report = report;
        try
        {
            Prefix = load() ?? "";
        }
        catch (Exception ex)
        {
            CanConfigure = false;
            FeedbackKey = "command.settings.loadFailed";
            Report("command.settings.load", ex);
            return;
        }
        Bind(Prefix, persist: false);
        text.LocaleChanged += OnLocaleChanged;
    }

    // 接受可选的斜线，存储统一小写；其余字符不静默删改，避免生成意外命令。
    public static bool TryNormalize(string? input, out string prefix)
    {
        var value = input?.Trim() ?? "";
        prefix = (value.StartsWith('/') ? value[1..] : value).ToLowerInvariant();
        return prefix.Length is >= 1 and <= MaximumPrefixLength && prefix[0] is >= 'a' and <= 'z'
            && prefix.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');
    }

    public const int MaximumPrefixLength = 16;

    public IReadOnlyList<ShortcutBinding> Preview(string prefix)
    {
        var command = "/" + prefix;
        return Array.AsReadOnly(new[]
        {
            CreateBinding(command, ShortcutRoute.Main, 0),
            CreateBinding(command + "item", ShortcutRoute.Item, 1),
            CreateBinding(command + "search", ShortcutRoute.Search, 2),
        });
    }

    private ShortcutBinding CreateBinding(string command, ShortcutRoute route, int order)
        => new(command, route, route switch
        {
            ShortcutRoute.Main => text.T("command.description", new { command }),
            ShortcutRoute.Item => text.T("quick.command"),
            ShortcutRoute.Search => text.T("owned.command"),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        }, order);

    // 语言也会在角色资料载入及保存回滚时改变。只刷新实际生效的命令，不重新抢占前缀或清掉冲突提示。
    private void OnLocaleChanged(object? sender, EventArgs args)
    {
        lock (sync)
        {
            if (disposed)
                return;
            foreach (var binding in ActiveBindings)
            {
                var translated = CreateBinding(binding.Command, binding.Route, binding.Order);
                owned[binding.Command] = translated;
                try
                {
                    registry.UpdateHelp(translated);
                }
                catch (Exception ex)
                {
                    // 宿主帮助异常不能中断其他命令的刷新，也不能阻止界面语言保存或回滚。
                    Report("command.help.update", ex);
                }
            }
            Publish();
        }
    }

    public bool Apply(string input) => Bind(input, persist: true);

    private bool Bind(string input, bool persist)
    {
        lock (sync)
        {
            if (disposed || !CanConfigure)
                return false;
            Conflicts = "";
            if (!TryNormalize(input, out var prefix))
            {
                FeedbackKey = "command.settings.invalid";
                return false;
            }
            var desired = Preview(prefix);
            var previous = owned.Values.ToArray();
            var changing = !desired.SequenceEqual(ActiveBindings);
            var mutated = false;
            try
            {
                // 在注销原命令前核对整组。注册返回值仍是最终裁决，不能依赖预检消除竞争。
                Conflicts = string.Join("、", desired.Where(x => !owned.ContainsKey(x.Command) && registry.IsOccupied(x.Command)).Select(x => x.Command));
                if (Conflicts.Length > 0)
                {
                    FeedbackKey = "command.settings.collision";
                    return false;
                }
                // 整组重建也覆盖新主命令恰好等于旧快捷命令的情况（例如af→afitem）。
                if (changing)
                {
                    mutated = true;
                    Release(previous.Select(x => x.Command));
                    if (owned.Count > 0)
                    {
                        Restore(previous);
                        return false;
                    }
                }
                foreach (var binding in desired)
                {
                    if (owned.ContainsKey(binding.Command))
                        continue;
                    if (!registry.Add(binding))
                    {
                        FeedbackKey = "command.settings.registerFailed";
                        Rollback(previous);
                        return false;
                    }
                    owned.Add(binding.Command, binding);
                }
                // 保存失败恢复原组，不把未保存的新前缀留作会话特例。
                if (persist)
                {
                    try
                    {
                        save(prefix);
                    }
                    catch (Exception ex)
                    {
                        FeedbackKey = "command.settings.saveFailed";
                        Report("command.settings.save", ex);
                        if (changing)
                            Rollback(previous);
                        return false;
                    }
                }
                Prefix = prefix;
                FeedbackKey = persist ? "command.settings.applied" : null;
                return !HasError;
            }
            catch (Exception ex)
            {
                FeedbackKey = "command.settings.registerFailed";
                Report("command.register", ex);
                if (mutated)
                    Rollback(previous);
                return false;
            }
            finally
            {
                Publish();
            }
        }
    }

    private void Rollback(ShortcutBinding[] previous)
    {
        Release(owned.Keys.ToArray());
        Restore(previous);
    }

    private void Restore(IEnumerable<ShortcutBinding> bindings)
    {
        foreach (var binding in bindings)
        {
            if (owned.ContainsKey(binding.Command))
                continue;
            try
            {
                if (registry.Add(binding))
                    owned.Add(binding.Command, binding);
                else
                    FeedbackKey = "command.settings.restoreFailed";
            }
            catch (Exception ex)
            {
                FeedbackKey = "command.settings.restoreFailed";
                Report("command.restore", ex);
            }
        }
    }

    private void Release(IEnumerable<string> commands)
    {
        foreach (var command in commands)
        {
            try
            {
                if (registry.Remove(command))
                    owned.Remove(command);
                else
                    FeedbackKey = "command.settings.removeFailed";
            }
            catch (Exception ex)
            {
                FeedbackKey = "command.settings.removeFailed";
                Report("command.remove", ex);
            }
        }
    }

    private void Publish() => ActiveBindings = Array.AsReadOnly(owned.Values.OrderBy(x => x.Order).ThenBy(x => x.Command, StringComparer.Ordinal).ToArray());
    private void Report(string operation, Exception exception)
        => ExceptionBoundary.Run("command.report", () => report(operation, exception), (_, _) => { });

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
                return;
            disposed = true;
            text.LocaleChanged -= OnLocaleChanged;
            Release(owned.Keys.ToArray());
            Publish();
        }
    }
}
