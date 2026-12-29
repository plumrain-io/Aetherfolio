using System.Diagnostics;
using System.Globalization;

using Aetherfolio.Infrastructure;

using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Hooking;
using Dalamud.Memory;
using Dalamud.Plugin.Services;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Aetherfolio.Game;

/// <summary>
/// 将 AF 的不可变物品信息追加到游戏原生物品提示。
///
/// 这个入口只在Tooltip所需布局及函数契约通过后安装。Framework线程负责安装、禁用和释放；
/// Detour 不访问 Workspace、库存集合或后台任务，也不保存任何原生指针。
/// </summary>
internal sealed unsafe class NativeItemTooltipHook : IDisposable
{
    private const string GenerateItemTooltipSignature =
        "48 89 5C 24 ?? 55 56 57 41 54 41 55 41 56 41 57 48 83 EC ?? 48 8B 42 ?? 4C 8B EA";

    private const int DescriptionField = 13;
    private const int EffectsField = 16;
    private const int LevelsField = 23;
    private const int VisibilityArrayIndex = 5;
    private const int DescriptionVisibility = 2;
    private const int EffectsVisibility = 256;
    private const int LevelsVisibility = 32768;
    private const int MaxNativeStringBytes = 8192;
    private static readonly long SlowReportIntervalTicks = Stopwatch.Frequency * 5;
    private static readonly (int Field, int Visibility)[] CandidateFields =
    [
        (DescriptionField, DescriptionVisibility),
        (EffectsField, EffectsVisibility),
        (LevelsField, LevelsVisibility),
    ];

    private readonly IFramework framework;
    private readonly IGameInteropProvider interop;
    private readonly IGameGui gameGui;
    private readonly IChatGui chat;
    private readonly Func<NativeItemTooltipSnapshotSource?> readSnapshot;
    private readonly Action<string, Exception> report;
    private readonly Action<string> reportSlow;
    private Hook<NativeItemTooltipGenerateDelegate>? hook;
    private int startRequested;
    private int disposed;
    private int callbacksEnabled;
    private int signatureFailureReported;
    private int appendFailureReported;
    private int originalFailureReported;
    private int generationActive;
    private readonly NativeItemTooltipSlowReportGate slowReportGate = new(SlowReportIntervalTicks);
    private DalamudLinkPayload? blockStart;
    private DalamudLinkPayload? blockEnd;

    public NativeItemTooltipHook(
        IFramework framework,
        IGameInteropProvider interop,
        IGameGui gameGui,
        IChatGui chat,
        Func<NativeItemTooltipSnapshotSource?> readSnapshot,
        Action<string, Exception> report,
        Action<string> reportSlow)
    {
        this.framework = framework;
        this.interop = interop;
        this.gameGui = gameGui;
        this.chat = chat;
        this.readSnapshot = readSnapshot;
        this.report = report;
        this.reportSlow = reportSlow;
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref startRequested, 1) != 0)
            return;
        Schedule("items.nativeTooltip.install", InstallOnFramework);
    }

    private void InstallOnFramework()
    {
        if (Volatile.Read(ref disposed) != 0 || framework.IsFrameworkUnloading || hook is not null)
            return;
        try
        {
            blockStart = chat.AddChatLinkHandler(NativeItemTooltipPayload.StartCommand, (_, _) => { });
            blockEnd = chat.AddChatLinkHandler(NativeItemTooltipPayload.EndCommand, (_, _) => { });
            var created = interop.HookFromSignature<NativeItemTooltipGenerateDelegate>(
                GenerateItemTooltipSignature, GenerateItemTooltipDetour);
            Volatile.Write(ref hook, created);
            try
            {
                created.Enable();
                Volatile.Write(ref callbacksEnabled, 1);
            }
            catch
            {
                Volatile.Write(ref callbacksEnabled, 0);
                try
                {
                    created.Disable();
                }
                catch { }
                try
                {
                    created.Dispose();
                }
                catch { }
                throw;
            }
        }
        catch (Exception ex)
        {
            // 签名门禁失败只关闭原生提示扩展，不影响 AF 其他功能。
            ReleaseMarkers();
            ReportOnce(ref signatureFailureReported, "items.nativeTooltip.install", ex);
        }
    }

    private unsafe void GenerateItemTooltipDetour(
        AddonItemDetail* addon,
        NumberArrayData* numberArray,
        StringArrayData* stringArray)
    {
        NativeItemTooltipGenerateDelegate? original;
        try
        {
            original = Volatile.Read(ref hook)?.OriginalDisposeSafe;
        }
        catch (Exception ex)
        {
            ReportOnce(ref originalFailureReported, "items.nativeTooltip.originalUnavailable", ex);
            return;
        }

        if (original is null)
        {
            ReportOnce(ref originalFailureReported, "items.nativeTooltip.originalUnavailable",
                new InvalidOperationException("Tooltip hook callback has no original delegate."));
            return;
        }

        // 数组在进入生成函数前已就绪；必须先追加，再让游戏生成文本节点与布局。
        // 在 Original 返回后才改数组，会让扩展错过本次生成，等后续重绘才可见。
        // 读取已发布的托管投影；可选首次制作状态仅查当前物品的受检关联配方，
        // 不等待下一帧为当前 Hover 准备文本，也不进入 Workspace 查询。
        var ownsGeneration = Interlocked.CompareExchange(ref generationActive, 1, 0) == 0;
        var extensionStarted = Stopwatch.GetTimestamp();
        double hoveredItemReadMilliseconds = 0;
        double snapshotProjectionMilliseconds = 0;
        double hoveredItemValidationMilliseconds = 0;
        double nativeArrayWriteMilliseconds = 0;
        double extensionMilliseconds;
        try
        {
            if (ownsGeneration && Volatile.Read(ref callbacksEnabled) != 0)
            {
                try
                {
                    if (framework.IsInFrameworkUpdateThread)
                    {
                        var stageStarted = Stopwatch.GetTimestamp();
                        var hoveredItem = gameGui.HoveredItem;
                        hoveredItemReadMilliseconds = Stopwatch.GetElapsedTime(stageStarted).TotalMilliseconds;

                        stageStarted = Stopwatch.GetTimestamp();
                        var snapshot = readSnapshot()?.Read(hoveredItem);
                        snapshotProjectionMilliseconds = Stopwatch.GetElapsedTime(stageStarted).TotalMilliseconds;

                        stageStarted = Stopwatch.GetTimestamp();
                        var hoveredItemUnchanged = gameGui.HoveredItem == hoveredItem;
                        hoveredItemValidationMilliseconds = Stopwatch.GetElapsedTime(stageStarted).TotalMilliseconds;
                        if (hoveredItemUnchanged && blockStart is { } start && blockEnd is { } end)
                        {
                            stageStarted = Stopwatch.GetTimestamp();
                            ReplaceSnapshot(numberArray, stringArray, snapshot, start, end);
                            nativeArrayWriteMilliseconds = Stopwatch.GetElapsedTime(stageStarted).TotalMilliseconds;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 托管异常不得越过原生回调边界；AccessViolation/FailFast 等进程级故障
                    // 不属于可由 catch 隔离的范围，仍由版本和指针门禁尽量避免。
                    ReportOnce(ref appendFailureReported, "items.nativeTooltip.append", ex);
                }
            }
        }
        finally
        {
            extensionMilliseconds = Stopwatch.GetElapsedTime(extensionStarted).TotalMilliseconds;
        }

        // 无论扩展是否可用/失败，原函数和其他插件的 Hook 链恰好调用一次。
        var originalStarted = Stopwatch.GetTimestamp();
        try
        {
            original(addon, numberArray, stringArray);
        }
        catch (Exception ex)
        {
            ReportOnce(ref originalFailureReported, "items.nativeTooltip.original", ex);
            return;
        }
        finally
        {
            var originalMilliseconds = Stopwatch.GetElapsedTime(originalStarted).TotalMilliseconds;
            if (ownsGeneration)
                Volatile.Write(ref generationActive, 0);
            ReportSlowGeneration(
                extensionMilliseconds,
                hoveredItemReadMilliseconds,
                snapshotProjectionMilliseconds,
                hoveredItemValidationMilliseconds,
                nativeArrayWriteMilliseconds,
                originalMilliseconds);
        }
    }

    private void ReportSlowGeneration(
        double extensionMilliseconds,
        double hoveredItemReadMilliseconds,
        double snapshotProjectionMilliseconds,
        double hoveredItemValidationMilliseconds,
        double nativeArrayWriteMilliseconds,
        double originalMilliseconds)
    {
        if (!slowReportGate.TryAcquire(
                extensionMilliseconds, originalMilliseconds, Stopwatch.GetTimestamp()))
            return;

        try
        {
            reportSlow(string.Format(
                CultureInfo.InvariantCulture,
                "extensionMs={0:F2};hoveredItemReadMs={1:F2};snapshotProjectionMs={2:F2};"
                    + "hoveredItemValidationMs={3:F2};nativeArrayWriteMs={4:F2};originalCallMs={5:F2}",
                extensionMilliseconds,
                hoveredItemReadMilliseconds,
                snapshotProjectionMilliseconds,
                hoveredItemValidationMilliseconds,
                nativeArrayWriteMilliseconds,
                originalMilliseconds));
        }
        catch
        {
            // 性能诊断回调属于可选日志出口，不能影响原生 Tooltip 生成。
        }
    }

    private static void ReplaceSnapshot(
        NumberArrayData* numberArray,
        StringArrayData* stringArray,
        NativeItemTooltipSnapshot? snapshot, DalamudLinkPayload start, DalamudLinkPayload end)
    {
        if (numberArray is null || !IsPlausibleAddress((nint)numberArray)
            || !CheckedGameMemory.Read<int>((nint)numberArray + 0x8, out var numberSize)
            || numberSize <= VisibilityArrayIndex
            || !CheckedGameMemory.Read<nint>((nint)numberArray + 0x28, out var numberArrayAddress)
            || !IsPlausibleAddress(numberArrayAddress)
            || !CheckedGameMemory.Read<int>(numberArrayAddress + VisibilityArrayIndex * sizeof(int), out var visibility)
            || stringArray is null || !IsPlausibleAddress((nint)stringArray)
            || !CheckedGameMemory.Read<int>((nint)stringArray + 0x8, out var size)
            || !CheckedGameMemory.Read<nint>((nint)stringArray + 0x28, out var arrayAddress)
            || !IsPlausibleAddress(arrayAddress) || size <= 0 || size > 128)
            return;

        var appended = false;
        var updates = new List<(int Field, byte[] Text)>(CandidateFields.Length);
        foreach (var (field, visibilityFlag) in CandidateFields)
        {
            if (field >= size)
                continue;
            if (!CheckedGameMemory.Read<nint>(arrayAddress + field * sizeof(nint), out var address))
                continue;
            if (!IsPlausibleAddress(address))
                continue;
            if (!TryReadSeString(address, out var current))
                continue;
            var addHere = !appended && (visibility & visibilityFlag) != 0 && snapshot is not null;
            var replacement = NativeItemTooltipPayload.Replace(current, addHere ? snapshot!.Text : null, start, end);
            if (replacement is null)
                return;
            var encoded = replacement.EncodeWithNullTerminator();
            if (encoded.Length > MaxNativeStringBytes)
                return;
            appended |= addHere;
            if (!encoded.AsSpan().SequenceEqual(current.EncodeWithNullTerminator()))
                updates.Add((field, encoded));
        }

        foreach (var update in updates)
        {
            // 把文本复制进游戏 UI 内存；抑制额外订阅更新，避免本次生成期间递归更新。
            stringArray->SetValue(update.Field, update.Text, readBeforeWrite: false, managed: true, suppressUpdates: true);
        }
    }

    private static bool TryReadSeString(nint address, out SeString result)
    {
        result = SeString.Empty;
        if (!IsPlausibleAddress(address))
            return false;

        // 使用受检进程复制而不是直接解引用字符串指针；字符串过长或跨不可读页
        // 直接放弃本次追加，不把不可靠地址交给 SeString.Parse。
        Span<byte> buffer = stackalloc byte[MaxNativeStringBytes];
        var copied = 0;
        while (copied < buffer.Length)
        {
            var current = address + copied;
            var pageOffset = (nuint)current % (nuint)Environment.SystemPageSize;
            var bytes = Math.Min(buffer.Length - copied, Environment.SystemPageSize - (int)pageOffset);
            var chunk = buffer.Slice(copied, bytes);
            if (!CheckedGameMemory.Copy(current, chunk))
                return false;
            var terminator = chunk.IndexOf((byte)0);
            if (terminator >= 0)
            {
                copied += terminator;
                try
                {
                    result = SeString.Parse(buffer[..copied]);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
            copied += bytes;
        }
        return false;
    }

    private static bool IsPlausibleAddress(nint address)
        => OperatingSystem.IsWindows() && (nuint)address >= 0x10000
            && (nuint)address <= 0x7FFFFFFFFFFF;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        Volatile.Write(ref callbacksEnabled, 0);
        Schedule("items.nativeTooltip.dispose", DisposeOnFramework);
    }

    private void DisposeOnFramework()
    {
        // 保留已释放的 Hook 对象供可能正在返回的 Detour 调用 OriginalDisposeSafe；
        // 不让在途回调因字段先清空而丢失宿主原函数。
        var current = Volatile.Read(ref hook);
        if (current is null)
        {
            ReleaseMarkers();
            return;
        }
        try
        {
            current.Disable();
        }
        catch (Exception ex)
        {
            ReportSafely("items.nativeTooltip.disable", ex);
        }
        finally
        {
            try
            {
                current.Dispose();
            }
            catch (Exception ex)
            {
                ReportSafely("items.nativeTooltip.dispose", ex);
            }
            ReleaseMarkers();
        }
    }

    private void ReleaseMarkers()
    {
        if (blockStart is not null)
        {
            try
            {
                chat.RemoveChatLinkHandler(NativeItemTooltipPayload.StartCommand);
            }
            catch (Exception ex)
            {
                ReportSafely("items.nativeTooltip.markerStart.dispose", ex);
            }
            blockStart = null;
        }
        if (blockEnd is not null)
        {
            try
            {
                chat.RemoveChatLinkHandler(NativeItemTooltipPayload.EndCommand);
            }
            catch (Exception ex)
            {
                ReportSafely("items.nativeTooltip.markerEnd.dispose", ex);
            }
            blockEnd = null;
        }
    }

    private void Schedule(string operation, Action action)
    {
        try
        {
            if (framework.IsInFrameworkUpdateThread)
            {
                action();
                return;
            }

            var pending = framework.RunOnFrameworkThread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    ReportSafely(operation, ex);
                }
            });
            _ = pending.ContinueWith(completed =>
            {
                if (completed.Exception is { } exception)
                    ReportSafely(operation, exception.GetBaseException());
            }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            // 宿主正在销毁 Framework 时不再等待或阻塞。安装失败可安全降级；
            // 释放失败只记录，不能从非 Framework 线程强拆一个正在运行的 Hook。
            ReportSafely(operation, ex);
        }
    }

    private void ReportOnce(ref int flag, string operation, Exception exception)
    {
        if (Interlocked.Exchange(ref flag, 1) == 0)
            ReportSafely(operation, exception);
    }

    private void ReportSafely(string operation, Exception exception)
    {
        try
        {
            report(operation, exception);
        }
        catch { /* 诊断接收端失败不能改变 Hook 生命周期。 */ }
    }
}
