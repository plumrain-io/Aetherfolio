using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Aetherfolio.Core;
using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static unsafe class InputControlImGuiTests
{
    private static byte* clipboard;

    public static void Register(Action<string, Action> test)
    {
        test("Real text inputs accept the full Chinese and ASCII character limit and bound pasted content", () =>
        {
            foreach (var sample in new[] { new string('签', UserInputLimits.TagName), new string('a', UserInputLimits.TagName) })
                WithContext(() =>
                {
                    var input = new Field { Limit = UserInputLimits.TagName };
                    Focus(input);
                    Paste(input, sample);
                    Require(input.Text == sample, $"Character limit changed: {input.Text.Length} / {input.Limit}.");
                    Require(TagRegistry.IsValidName(input.Text), "UI accepted a name rejected by the tag contract.");
                    Paste(input, "多余extra");
                    Require(input.Text == sample, "A full field accepted extra characters.");
                });
        });

        test("Real multiline and Enter submitted fields share Unicode limits without splitting characters", () =>
        {
            foreach (var multiline in new[] { false, true })
                WithContext(() =>
                {
                    var input = new Field { Limit = 5, Multiline = multiline };
                    Focus(input);
                    Paste(input, "甲乙丙丁戊");
                    Require(input.Text == "甲乙丙丁戊", "Multiline limit was treated as UTF-8 byte count.");
                    Paste(input, "己");
                    Require(input.Text == "甲乙丙丁戊", "A full Unicode field accepted extra input.");
                });
            WithContext(() =>
            {
                var input = new Field { Limit = 5, Enter = true };
                Focus(input);
                Paste(input, "甲乙丙丁戊");
                Require(input.Text == "甲乙丙丁戊" && input.Submissions == 0, "Typing submitted the field.");
                Key(input, ImGuiKey.Enter);
                Require(input.Submissions == 1, "Enter did not submit exactly once.");
            });
        });

        test("Real text input preserves longer persisted values on draw and focus", () => WithContext(() =>
        {
            var input = new Field { Limit = 32, Text = new string('旧', 48) };
            Frame(input);
            Focus(input);
            Require(input.Text.Length == 48, "Drawing silently truncated existing data.");
            SelectAll(input);
            Paste(input, "新标签");
            Require(input.Text == "新标签", "A legacy value could not be replaced.");
        }));

        test("Real text edits enforce a character limit even when ASCII fits the larger UTF-8 buffer", () => WithContext(() =>
        {
            var input = new Field { Limit = 32 };
            Focus(input);
            Paste(input, new string('a', 40));
            Require(input.Text == new string('a', 32), "UTF-8 buffer capacity became the character limit.");
            Key(input, ImGuiKey.Home);
            Paste(input, "XY");
            Require(input.Text == new string('a', 32), "An over-limit insertion erased the existing suffix.");
        }));

        test("Real level range drafts publish on Enter and reset an empty bound on blur", () => WithContext(() =>
        {
            var input = new Field { Range = true, Value = 20, Upper = 80, Maximum = 100 };
            Focus(input);
            SelectAll(input);
            Paste(input, "50");
            Require(input.Value == 20 && input.RangeDraft.LowerText == "50", "Typing prematurely published a range.");
            Key(input, ImGuiKey.Enter);
            Require(input.Value == 50, "Range did not commit on Enter.");
            Focus(input);
            SelectAll(input);
            Key(input, ImGuiKey.Backspace);
            Require(input.Value == 50, "Clearing an active draft immediately replaced its bound.");
            ImGui.GetIO().AddMousePosEvent(400, 300);
            ImGui.GetIO().AddMouseButtonEvent(0, true);
            Frame(input);
            ImGui.GetIO().AddMouseButtonEvent(0, false);
            Frame(input);
            Require(input.Value == 1, "Empty bound did not commit to the minimum on blur.");
        }));

        test("Real crafting quantity drafts keep filtered rows until Enter or blur commits", () => WithContext(() =>
        {
            var entries = new[] { new CraftingListEntry(7, 1) };
            var table = new LocalTableStateModel();
            table.SetFilter("crafts", "1");
            var projection = new LocalTableProjection<CraftingListEntry>();
            IReadOnlyList<LocalTableColumn<CraftingListEntry>> Columns()
                => [new("crafts", x => x.Crafts.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    (a, b) => a.Crafts.CompareTo(b.Crafts))];

            var input = new Field { CommitOnSubmit = true, Value = 1, Maximum = UserInputLimits.MaximumCrafts };
            Require(projection.Get(entries, table, Columns).Count == 1, "Initial filtered recipe row is missing.");
            Focus(input);
            SelectAll(input);
            Paste(input, "25");
            Require(input.Value == 1 && input.Submissions == 0, "Typing changed the saved crafting quantity.");
            Require(projection.Get(entries, table, Columns).Count == 1, "Typing removed the still-matching recipe row.");

            Key(input, ImGuiKey.Enter);
            Require(input.Value == 25 && input.Submissions == 1, "Enter did not commit the quantity exactly once.");
            entries = [entries[0] with { Crafts = input.Value }];
            Require(projection.Get(entries, table, Columns).Count == 0,
                "The recipe row did not leave its old filter after an explicit Enter commit.");
            table.SetFilter("crafts", "25");
            Require(projection.Get(entries, table, Columns).Count == 1,
                "The edited row did not appear under a filter matching its committed quantity.");

            Focus(input);
            SelectAll(input);
            Paste(input, "30");
            Require(input.Value == 25 && input.Submissions == 1, "The second edit published before losing focus.");
            ImGui.GetIO().AddMousePosEvent(400, 300);
            ImGui.GetIO().AddMouseButtonEvent(0, true);
            Frame(input);
            ImGui.GetIO().AddMouseButtonEvent(0, false);
            Frame(input);
            Require(input.Value == 30 && input.Submissions == 2,
                $"Blur did not commit the quantity exactly once: value={input.Value}, submissions={input.Submissions}, draft={input.SubmitDraft.Text}, wasActive={input.SubmitDraft.WasActive}.");
            entries = [entries[0] with { Crafts = input.Value }];
            Require(projection.Get(entries, table, Columns).Count == 0,
                "The recipe row did not leave its old filter after the blur commit.");
        }));

        test("Real numeric inputs bound maximum digits reject expressions and clamp business ranges", () =>
        {
            foreach (var maximum in new[] { 5, 13, 100, 795, 999, 9999, 999999, UserInputLimits.MaximumGil })
                WithContext(() =>
                {
                    var input = new Field { Number = true, Value = 1, Maximum = maximum };
                    Focus(input);
                    SelectAll(input);
                    Paste(input, new string('9', NumberInput.Digits(maximum) + 3));
                    // Native paste can reject an entire over-capacity insertion; it may never overflow or publish it.
                    Require(input.Value >= 1 && input.Value <= maximum, "Pasted quantity escaped its business range.");
                    SelectAll(input);
                    Paste(input, maximum.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Require(input.Value == maximum, $"Maximum {maximum} cannot be entered.");
                    SelectAll(input);
                    Paste(input, "-+2.5e*/");
                    Require(input.Value <= maximum && input.Value >= 1, "Numeric expressions were accepted.");
                });
        });

        test("Real optional numeric filters keep empty distinct from explicit zero", () => WithContext(() =>
        {
            var input = new Field { Optional = true, Maximum = 5 };
            Focus(input);
            Require(input.OptionalValue is null, "Empty input became zero.");
            Paste(input, "0");
            Require(input.OptionalValue == 0, "Explicit zero became unlimited.");
            SelectAll(input);
            Key(input, ImGuiKey.Backspace);
            Require(input.OptionalValue is null, "Clearing the filter did not restore unlimited.");
            Paste(input, "9");
            Require(input.OptionalValue == 5, "One-digit input did not clamp to the actual maximum.");
        }));

        test("Real numeric filters preserve older out-of-range values on draw and remain clearable", () => WithContext(() =>
        {
            var input = new Field { Optional = true, OptionalValue = 1000, Maximum = 795 };
            Frame(input);
            Focus(input);
            Require(input.OptionalValue == 1000, "Drawing rewrote a saved filter.");
            SelectAll(input);
            Key(input, ImGuiKey.Backspace);
            Require(input.OptionalValue is null, "An old out-of-range filter could not be cleared.");
            Paste(input, "795");
            Require(input.OptionalValue == 795, "The current client maximum could not replace a saved filter.");
        }));

        test("Real aggregate quantity fields accept Int64 maximum and retain invalid overflow drafts", () => WithContext(() =>
        {
            var input = new Field { Aggregate = true, OriginalQuantity = long.MaxValue };
            Focus(input);
            Paste(input, long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Require(input.Text == "9223372036854775807", "Aggregate quantities lost valid persisted range.");
            SelectAll(input);
            Paste(input, "9999999999999999999");
            Require(input.Text == "9999999999999999999", "Invalid draft was silently rewritten.");
            Require(!PolicyQuantityInput.TryParseEdit(input.Text, input.OriginalQuantity, out _), "Overflow draft became a valid quantity.");
        }));

        test("Real ordinary inventory quantity inputs use nine digits rather than the Int64 storage width", () => WithContext(() =>
        {
            var input = new Field { Aggregate = true };
            Focus(input);
            Paste(input, "999999999");
            Require(input.Text == "999999999" && PolicyQuantityInput.TryParseEdit(input.Text, null, out _), "Nine-digit quantity cannot be entered.");
            Paste(input, "9");
            Require(input.Text == "999999999", "Ordinary quantity accepted a tenth digit.");
        }));

        test("Real numeric editor widths follow digits across font scale and available widths", () => WithContext(() =>
        {
            foreach (var scale in new[] { .8f, 1f, 1.5f, 2f })
                foreach (var width in new[] { 180f, 360f, 1000f })
                    foreach (var maximum in new[] { 5, 100, 9999, 999999, UserInputLimits.MaximumGil })
                    {
                        ImGui.GetIO().FontGlobalScale = scale;
                        var input = new Field { Number = true, Value = maximum, Maximum = maximum, Width = width };
                        Frame(input);
                        var required = ImGui.CalcTextSize(maximum.ToString(System.Globalization.CultureInfo.InvariantCulture)).X
                            + ImGui.GetStyle().FramePadding.X * 2;
                        Require(input.Size.X + 1 >= Math.Min(required, input.Available), "Legal value is clipped unnecessarily.");
                        Require(input.Size.X <= input.Available + 1 && input.Size.X <= NumberInput.Width(maximum) + 1,
                            "A numeric input stretched with its container.");
                    }
        }));
    }

    private sealed class Field
    {
        public string Text = "";
        public int Limit = 32;
        public bool Number, Optional, Aggregate, Multiline, Enter, Range, CommitOnSubmit;
        public int Value = 1, Maximum = 9999, Submissions, Upper = 100;
        public readonly IntegerRangeDraft RangeDraft = new();
        public readonly IntegerInputDraft SubmitDraft = new();
        public int? OptionalValue;
        public long? OriginalQuantity;
        public float Width = 500, Available;
        public Vector2 Size;
        public bool Focus;
    }

    private static void Focus(Field input)
    {
        input.Focus = true;
        Frame(input);
        Frame(input);
        Require(ImGui.IsAnyItemActive(), "Cannot activate input.");
    }

    private static void SelectAll(Field input)
    {
        ImGui.GetIO().AddKeyEvent(ImGuiKey.ModCtrl, true);
        Key(input, ImGuiKey.A);
        ImGui.GetIO().AddKeyEvent(ImGuiKey.ModCtrl, false);
        Frame(input);
    }

    private static void Paste(Field input, string value)
    {
        clipboard = (byte*)Marshal.StringToCoTaskMemUTF8(value);
        try
        {
            ImGui.GetIO().AddKeyEvent(ImGuiKey.ModCtrl, true);
            Key(input, ImGuiKey.V);
            ImGui.GetIO().AddKeyEvent(ImGuiKey.ModCtrl, false);
            Frame(input);
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)clipboard);
            clipboard = null;
        }
    }

    private static void Key(Field input, ImGuiKey key)
    {
        ImGui.GetIO().AddKeyEvent(key, true);
        Frame(input);
        ImGui.GetIO().AddKeyEvent(key, false);
        Frame(input);
    }

    private static void Frame(Field input)
    {
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(Vector2.Zero, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new(input.Width, 400), ImGuiCond.Always);
        ImGui.Begin("input verification", ImGuiWindowFlags.NoSavedSettings);
        try
        {
            input.Available = ImGui.GetContentRegionAvail().X;
            if (input.Focus)
            {
                ImGui.SetKeyboardFocusHere();
                input.Focus = false;
            }
            if (input.Range)
                IntegerRangeInput.Draw("range", "等级", "最低", "最高", input.RangeDraft,
                    ref input.Value, ref input.Upper, 1, input.Maximum);
            else if (input.Number)
                NumberInput.DrawInt("###number", ref input.Value, 1, input.Maximum);
            else if (input.CommitOnSubmit
                && NumberInput.DrawIntOnSubmit("###crafts", input.SubmitDraft, ref input.Value, 1, input.Maximum))
                input.Submissions++;
            else if (input.Optional)
                OptionalNumberInput.Draw("###optional", "不限", ref input.OptionalValue, 0, input.Maximum);
            else if (input.Aggregate)
            {
                var maximum = PolicyQuantityInput.EditorMaximum(input.OriginalQuantity);
                NumberInput.SetWidth(maximum);
                NumberInput.Text("###aggregate", "", ref input.Text, maximum);
            }
            else
            {
                ImGui.SetNextItemWidth(-1);
                var changed = input.Multiline
                    ? TextInput.Multiline("###text", ref input.Text, input.Limit, new(-1, 80))
                    : TextInput.WithHint("###text", "名称", ref input.Text, input.Limit,
                        input.Enter ? ImGuiInputTextFlags.EnterReturnsTrue : ImGuiInputTextFlags.None);
                if (changed && input.Enter)
                    input.Submissions++;
            }
            input.Size = ImGui.GetItemRectSize();
        }
        finally
        {
            ImGui.End();
            ImGui.Render();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte* GetClipboard(void* context) => clipboard;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SetClipboard(void* context, byte* text)
    {
    }

    private static void WithContext(Action run)
    {
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.DisplaySize = new(2400, 1800);
            io.DeltaTime = 1f / 60;
            io.GetClipboardTextFn = (void*)(delegate* unmanaged[Cdecl]<void*, byte*>)&GetClipboard;
            io.SetClipboardTextFn = (void*)(delegate* unmanaged[Cdecl]<void*, byte*, void>)&SetClipboard;
            io.Fonts.AddFontDefault();
            byte* pixels;
            int width, height;
            io.Fonts.GetTexDataAsRGBA32(0, &pixels, &width, &height);
            run();
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    private static void Require(bool value, string message)
    {
        if (!value)
            throw new InvalidOperationException(message);
    }
}
