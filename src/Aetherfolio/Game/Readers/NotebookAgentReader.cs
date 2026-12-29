using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.Interop;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

internal readonly record struct NotebookAgent(nint Address, nint Vtable, nint CanActivate);

/// <summary>按动作核验布局后受检复制嵌入Agent表；只返回当前调用使用的地址，不跨帧保存。</summary>
internal static unsafe class NotebookAgentReader
{
    // UIModule不能封送；按已审计的显式布局、字段类型和实际unmanaged尺寸核对。
    private static bool Size<T>(int expected) where T : unmanaged => typeof(T).IsExplicitLayout
        && typeof(T).StructLayoutAttribute?.Size == expected && sizeof(T) == expected;
    private static bool Field<T>(string name, int offset, Type type, int bytes) where T : unmanaged
    {
        var field = typeof(T).GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return offset >= 0 && bytes > 0 && offset <= sizeof(T) - bytes && field?.FieldType == type
            && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset;
    }
    private static bool Field<T, TValue>(string name, int offset) where T : unmanaged where TValue : unmanaged
        => Field<T>(name, offset, typeof(TValue), sizeof(TValue));

    private static bool AgentArray()
    {
        // 生成数组是SDK内部类型。InlineArray的唯一元素类型及长度确定其实际尺寸，不作封送。
        var type = typeof(AgentModule).GetField("_agents", BindingFlags.NonPublic | BindingFlags.Instance)?.FieldType;
        if (type is null || type.Assembly != typeof(AgentModule).Assembly || !type.IsValueType || !type.IsGenericType
            || type.GetGenericTypeDefinition().FullName != "FFXIVClientStructs.Interop.Generated.FixedSizeArray509`1"
            || type.GetGenericArguments() is not [var element] || element != typeof(Pointer<AgentInterface>)
            || !type.IsLayoutSequential || type.StructLayoutAttribute?.Size != 0
            || type.GetCustomAttribute<InlineArrayAttribute>()?.Length != 509)
            return false;
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return fields is [{ FieldType: var fieldType }] && fieldType == element
            && sizeof(Pointer<AgentInterface>) == sizeof(nint)
            && Field<AgentModule>("_agents", 0x20, type, 509 * sizeof(Pointer<AgentInterface>));
    }

    private static readonly bool CommonLayoutVerified = sizeof(nint) == 8
        && Size<UIModule>(0xFFBA0 - 0x10) && Size<UIModuleInterface>(8)
        && Size<RaptureAtkModule>(0x2A980 - 0x10) && Size<AgentModule>(0x1018)
        && Size<AgentInterface>(0x28)
        && Field<UIModule, UIModuleInterface>("UIModuleInterface", 0)
        && Field<UIModule, RaptureAtkModule>("RaptureAtkModule", 0xD2690)
        && Field<RaptureAtkModule, AgentModule>("AgentModule", 0x12428)
        && Field<AgentModule>(nameof(AgentModule.UIModule), 0x8, typeof(UIModule*), sizeof(nint))
        && Field<AgentModule, byte>(nameof(AgentModule.Initialized), 0x10)
        && AgentArray()
        && Field<AgentInterface>(nameof(AgentInterface.UIModuleInterface), 0x10, typeof(UIModuleInterface*), sizeof(nint));

    private static readonly bool CraftingLayoutVerified = CommonLayoutVerified
        && Size<AgentRecipeNote>(0x570)
        && Field<AgentRecipeNote, AgentInterface>("AgentInterface", 0)
        && Field<AgentRecipeNote, uint>(nameof(AgentRecipeNote.ActiveCraftRecipeId), 0x3D4)
        && Field<AgentRecipeNote, bool>(nameof(AgentRecipeNote.RecipeSearchProcessing), 0x406)
        && (uint)AgentId.RecipeNote == 25;

    private static readonly bool GatheringLayoutVerified = CommonLayoutVerified
        && Size<AgentGatheringNote>(0x180)
        && Field<AgentGatheringNote, AgentInterface>("AgentInterface", 0)
        && (uint)AgentId.GatheringNote == 24;

    internal static bool Supports(NotebookKind kind) => kind switch
    {
        NotebookKind.Crafting => CraftingLayoutVerified,
        NotebookKind.Gathering => GatheringLayoutVerified,
        _ => false
    };

    internal static bool LayoutVerified => CraftingLayoutVerified && GatheringLayoutVerified;

    internal static bool TryAgent(nint ui, uint id, int size, out nint agent, GameMemoryCopy? copy = null)
    {
        agent = 0;
        if (!CommonLayoutVerified || id >= 509 || !Address(ui, sizeof(UIModule)))
            return false;
        var module = ui + 0xD2690 + 0x12428;
        var slot = module + 0x20 + (int)id * sizeof(nint);
        if (!Read(module + 8, out nint owner, copy) || owner != ui
            || !Read(module + 0x10, out byte initialized, copy) || initialized != 1
            || !Read(slot, out nint first, copy) || !Address(first, size)
            || !Read(first + 0x10, out nint agentOwner, copy) || agentOwner != ui
            || !Read(slot, out nint final, copy) || first != final
            || !Read(module + 0x10, out initialized, copy) || initialized != 1
            || !Read(module + 8, out owner, copy) || owner != ui)
            return false;
        agent = first;
        return true;
    }

    public static bool TryRead(nint ui, NotebookKind kind, out NotebookAgent result, GameMemoryCopy? copy = null)
    {
        result = default;
        if (!Supports(kind)
            || !Address(ui, sizeof(UIModule)))
            return false;
        var module = ui + 0xD2690 + 0x12428;
        var slot = module + 0x20 + (kind == NotebookKind.Crafting ? 25 : 24) * sizeof(nint);
        if (!Read(module + 8, out nint owner, copy) || owner != ui
            || !Read(module + 0x10, out byte initialized, copy) || initialized != 1
            || !Read(slot, out nint agent, copy)
            || !Address(agent, kind == NotebookKind.Crafting ? sizeof(AgentRecipeNote) : sizeof(AgentGatheringNote))
            || !Read(agent, out nint vtable, copy) || !Address(vtable, 9 * sizeof(nint))
            || !Read(agent + 0x10, out nint agentOwner, copy) || agentOwner != ui
            || !Read(vtable + 8 * sizeof(nint), out nint canActivate, copy) || !Address(canActivate, 1))
            return false;
        if (kind == NotebookKind.Crafting && (!Read(agent + 0x3D4, out uint active, copy) || active != 0
            || !Read(agent + 0x406, out byte searching, copy) || searching != 0))
            return false;
        // 第二次确认同一owner/slot/vtable，拒绝切换或尚未初始化的样本。
        if (!Read(module + 8, out nint ownerAfter, copy) || ownerAfter != owner
            || !Read(module + 0x10, out byte initializedAfter, copy) || initializedAfter != initialized
            || !Read(slot, out nint after, copy) || after != agent
            || !Read(agent, out nint tableAfter, copy) || tableAfter != vtable
            || !Read(agent + 0x10, out nint agentOwnerAfter, copy) || agentOwnerAfter != ui
            || !Read(vtable + 8 * sizeof(nint), out nint functionAfter, copy) || functionAfter != canActivate)
            return false;
        if (kind == NotebookKind.Crafting && (!Read(agent + 0x3D4, out uint activeAfter, copy) || activeAfter != 0
            || !Read(agent + 0x406, out byte searchingAfter, copy) || searchingAfter != 0))
            return false;
        result = new(agent, vtable, canActivate);
        return true;
    }

    private static bool Address(nint value, int bytes) => (nuint)value >= 0x10000
        && (nuint)value <= 0x7FFFFFFFFFFF - (nuint)bytes;

    // 检查实际页权限；非空指针不能证明它是可调用函数。该检查也不承诺隔离进程级故障。
    public static bool Executable(nint address)
        => OperatingSystem.IsWindows() && Address(address, 1)
        && VirtualQuery(address, out var memory, (nuint)sizeof(MemoryRegion)) != 0
        && memory.State == 0x1000 && (memory.Protect & 0x100) == 0
        && (memory.Protect & 0xFF) is 0x10 or 0x20 or 0x40 or 0x80;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryRegion
    {
        public nint BaseAddress, AllocationBase;
        public uint AllocationProtect;
        public nuint RegionSize;
        public uint State, Protect, Type;
    }
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nuint VirtualQuery(nint address, out MemoryRegion memory, nuint size);
}
