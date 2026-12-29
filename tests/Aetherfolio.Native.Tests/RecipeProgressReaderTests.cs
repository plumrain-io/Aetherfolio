using Aetherfolio.Game;

internal static class RecipeProgressReaderTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Recipe progress assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Single item first craft reads do not require unlock or current crafter level", () =>
        {
            var ordinary = new RecipeProgressFacts(123, 0, 90, 1, true, false, 0, 0, 0);
            Check(RecipeProgressReader.ReadFirstCraft(ordinary, id => id == 123) is true);
            Check(RecipeProgressReader.ReadFirstCraft(ordinary, _ => false) is false);
            Check(RecipeProgressReader.ReadFirstCraft(ordinary with { IsExpert = true }, _ => false) is null);
            Check(RecipeProgressReader.ReadFirstCraft(ordinary with { SecretBook = 1 }, _ => true) is true);
            Check(RecipeProgressReader.ReadFirstCraft(ordinary with { Id = 0 }, _ => throw new Exception()) is null);
        });
        // 本机表的枫木长弓/革装枫木长弓；两者IsSecondary=true且不在旧规划候选中，仍有真实制作记录。
        RecipeProgressFacts[] bows = [new(1018, 0, 7, 3, true, false, 0, 0, 0), new(1034, 0, 15, 3, true, false, 0, 0, 0)];
        test("Completed maple bows query exact recipe row ids despite exclusion from first-craft planning", () =>
        {
            var queried = new List<uint>();
            foreach (var bow in bows)
                Check(RecipeProgressReader.Read(bow, 100, id =>
{
    queried.Add(id);
    return true;
},
                    _ => throw new Exception("A completed recipe must not depend on current unlock state.")) == RecipeCompletion.Complete);
            Check(queried.SequenceEqual([1018u, 1034u]));
        });
        test("Uncrafted ordinary recipes distinguish unlocked sufficient level from locked requirements", () =>
        {
            var bow = bows[0];
            Check(RecipeProgressReader.Read(bow, 7, _ => false, _ => true) == RecipeCompletion.Incomplete);
            Check(RecipeProgressReader.Read(bow, 6, _ => false, _ => true) == RecipeCompletion.Locked);
            Check(RecipeProgressReader.Read(bow, 100, _ => false, _ => false) == RecipeCompletion.Locked);
        });
        test("Unavailable unlock data cannot turn an uncrafted ordinary recipe into locked", () =>
        {
            Check(RecipeProgressReader.Read(bows[0], 100, _ => false, _ => null) == RecipeCompletion.Unknown);
            Check(RecipeProgressReader.Read(bows[0], 100, _ => true, _ => null) == RecipeCompletion.Complete);
        });
        test("Special recipe false results remain unknown while positive completion evidence is accepted", () =>
        {
            foreach (var special in new[] { bows[0] with { SecretBook = 1 }, bows[0] with { Quest = 1 },
                bows[0] with { Collectable = 1 }, bows[0] with { IsExpert = true }, bows[0] with { ExpRewarded = false } })
            {
                Check(RecipeProgressReader.Read(special, 100, _ => false, _ => throw new Exception("Untracked recipe availability")) == RecipeCompletion.Unknown);
                Check(RecipeProgressReader.Read(special, 100, _ => true, _ => null) == RecipeCompletion.Complete);
            }
        });
        test("Invalid or unnumbered static definitions never invoke game callbacks", () =>
        {
            foreach (var invalid in new[] { bows[0] with { Id = 0 }, bows[0] with { CraftType = 8 },
                bows[0] with { Level = 0 }, bows[0] with { Number = 0 } })
                Check(RecipeProgressReader.Read(invalid, 100, _ => throw new Exception("Invalid completion query"),
                    _ => throw new Exception("Invalid unlock query")) == RecipeCompletion.Unknown);
            Check(RecipeProgressReader.Read(bows[0], -1, _ => throw new Exception("Invalid crafter level"), _ => null) == RecipeCompletion.Unknown);
        });
    }
}
