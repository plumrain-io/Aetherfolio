using System.Runtime.InteropServices;

using Aetherfolio.Core;
using Aetherfolio.Game;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

internal static unsafe class NotebookAgentReaderTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Notebook native boundary assertion failed.");
    }
    [UnmanagedCallersOnly]
    private static byte Function(nint _) => 1;
    private static bool Copy(nint address, Span<byte> target)
    {
        new ReadOnlySpan<byte>((void*)address, target.Length).CopyTo(target);
        return true;
    }

    private sealed class Sample : IDisposable
    {
        public nint Ui { get; } = (nint)NativeMemory.AllocZeroed((nuint)sizeof(UIModule));
        public nint Agent { get; } = (nint)NativeMemory.AllocZeroed((nuint)sizeof(AgentRecipeNote));
        public nint Table { get; } = (nint)NativeMemory.AllocZeroed(9 * (nuint)sizeof(nint));
        public nint Module => Ui + 0xD2690 + 0x12428;
        public Sample()
        {
            Marshal.WriteIntPtr(Module + 8, Ui);
            Marshal.WriteByte(Module + 0x10, 1);
            Marshal.WriteIntPtr(Module + 0x20 + 24 * sizeof(nint), Agent);
            Marshal.WriteIntPtr(Module + 0x20 + 25 * sizeof(nint), Agent);
            Marshal.WriteIntPtr(Agent, Table);
            Marshal.WriteIntPtr(Agent + 0x10, Ui);
            Marshal.WriteIntPtr(Table + 8 * sizeof(nint), (nint)(delegate* unmanaged<nint, byte>)&Function);
        }
        public void Dispose()
        {
            NativeMemory.Free((void*)Table);
            NativeMemory.Free((void*)Agent);
            NativeMemory.Free((void*)Ui);
        }
    }
    public static void Register(Action<string, Action> test)
    {
        test("Notebook layout and stable checked copies resolve the exact current agent without invoking it", () =>
        {
            using var sample = new Sample();
            Check(NotebookAgentReader.LayoutVerified);
            // 生成的首基类布局也必须为0，agent owner才能与UIModule地址比较。
            var inherited = typeof(UIModule).GetField("UIModuleInterface");
            Check(inherited?.GetCustomAttributes(typeof(FieldOffsetAttribute), false).OfType<FieldOffsetAttribute>().Single().Value == 0);
            foreach (var kind in Enum.GetValues<NotebookKind>())
            {
                Check(NotebookAgentReader.TryRead(sample.Ui, kind, out var agent, Copy));
                Check(agent.Address == sample.Agent && agent.Vtable == sample.Table && agent.CanActivate != 0);
            }
        });
        test("Notebook reader rejects missing unreadable uninitialized and wrong owner samples", () =>
        {
            using var sample = new Sample();
            Check(!NotebookAgentReader.TryRead(0, NotebookKind.Crafting, out _, Copy));
            Check(!NotebookAgentReader.TryRead(sample.Ui, (NotebookKind)99, out _, Copy));
            Check(!NotebookAgentReader.TryRead(sample.Ui, NotebookKind.Crafting, out _, (_, _) => false));
            foreach (var location in new[] { sample.Module + 8, sample.Agent + 0x10, sample.Agent, sample.Table + 8 * sizeof(nint) })
            {
                var before = Marshal.ReadIntPtr(location);
                Marshal.WriteIntPtr(location, 0);
                Check(!NotebookAgentReader.TryRead(sample.Ui, NotebookKind.Crafting, out _, Copy));
                Marshal.WriteIntPtr(location, before);
            }
            Marshal.WriteByte(sample.Module + 0x10, 0);
            Check(!NotebookAgentReader.TryRead(sample.Ui, NotebookKind.Gathering, out _, Copy));
        });
        test("Notebook double samples reject owner slot vtable function and initialization changes", () =>
        {
            using var sample = new Sample();
            foreach (var location in new[] { sample.Module + 8, sample.Module + 0x10, sample.Module + 0x20 + 25 * sizeof(nint),
                sample.Agent, sample.Agent + 0x10, sample.Table + 8 * sizeof(nint) })
            {
                var previous = Marshal.ReadIntPtr(location);
                var reads = 0;
                bool Mutate(nint address, Span<byte> target)
                {
                    if (address == location && ++reads == 2)
                        Marshal.WriteIntPtr(location, 0);
                    return Copy(address, target);
                }
                Check(!NotebookAgentReader.TryRead(sample.Ui, NotebookKind.Crafting, out _, Mutate));
                Marshal.WriteIntPtr(location, previous);
            }
        });
        test("Crafting agent rejects active recipe and search processing in either checked sample", () =>
        {
            using var sample = new Sample();
            foreach (var offset in new[] { 0x3D4, 0x406 })
            {
                Marshal.WriteByte(sample.Agent + offset, 1);
                Check(!NotebookAgentReader.TryRead(sample.Ui, NotebookKind.Crafting, out _, Copy));
                Marshal.WriteByte(sample.Agent + offset, 0);
                var reads = 0;
                bool Mutate(nint address, Span<byte> target)
                {
                    if (address == sample.Agent + offset && ++reads == 2)
                        Marshal.WriteByte(address, 1);
                    return Copy(address, target);
                }
                Check(!NotebookAgentReader.TryRead(sample.Ui, NotebookKind.Crafting, out _, Mutate));
                Marshal.WriteByte(sample.Agent + offset, 0);
            }
        });
        test("Notebook executable preflight rejects null and data pages and accepts a CLR unmanaged entrypoint", () =>
        {
            using var sample = new Sample();
            Check(!NotebookAgentReader.Executable(0) && !NotebookAgentReader.Executable(sample.Agent));
            Check(NotebookAgentReader.Executable((nint)(delegate* unmanaged<nint, byte>)&Function));
        });
    }
}
