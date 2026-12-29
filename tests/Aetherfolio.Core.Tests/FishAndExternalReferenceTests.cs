using Aetherfolio.Core;

internal static class FishAndExternalReferenceTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Fish methods use explicit native relationships and preserve both acquisition methods", () =>
        {
            var entries = new List<ItemFishingAcquisition>
            {
                new(4776, ItemFishingMethod.Rod, 1), new(4776, ItemFishingMethod.Rod, 1),
                new(20144, ItemFishingMethod.Spear, 20000), new(20144, ItemFishingMethod.Rod, 22)
            };
            var index = new ItemKnowledgeIndex([], [], fishAcquisitions: entries);
            entries.Clear();
            Check(index.FishAcquisitionDataAvailable && index.FishAcquisitions(4776).Count == 1);
            Check(index.FishMethods(4776) == ItemFishingMethod.Rod);
            Check(index.FishMethods(20144) == (ItemFishingMethod.Spear | ItemFishingMethod.Rod));
            Check(index.FishMethods(99) == ItemFishingMethod.None);
            Check(ItemDetailPresentation.Build(new(20144), null, index).Fishing.HasEvidence);
            Check(!new ItemKnowledgeIndex([], []).FishAcquisitionDataAvailable);
            Check(new ItemKnowledgeIndex([], [], fishAcquisitions: []).FishAcquisitionDataAvailable);
        });
        test("Invalid fish identities never become acquisition evidence", () =>
        {
            foreach (var entry in new ItemFishingAcquisition[]
            {
                new(0, ItemFishingMethod.Rod, 1), new(4776, ItemFishingMethod.Rod, 0),
                new(4776, ItemFishingMethod.None, 1), new(4776, ItemFishingMethod.Rod | ItemFishingMethod.Spear, 1)
            })
            {
                try
                {
                    _ = new ItemKnowledgeIndex([], [], fishAcquisitions: [entry]);
                }
                catch (InvalidDataException)
                {
                    continue;
                }
                throw new Exception("Invalid native relationship was accepted.");
            }
        });
        test("External references preserve the item identity and encode Chinese names as one path", () =>
        {
            Check(ItemExternalReferences.Url(ItemReferenceSite.Garland, 5106, null, 0)!.AbsoluteUri
                == "https://garlandtools.cn/db/#item/5106");
            var name = "名字 /?#%&: 铜矿";
            var wiki = ItemExternalReferences.Url(ItemReferenceSite.Huiji, 5106, name, 0)!;
            Check(wiki.Scheme == "https" && wiki.Host == "ff14.huijiwiki.com" && wiki.Query == "" && wiki.Fragment == "");
            Check(Uri.UnescapeDataString(wiki.AbsolutePath) == "/wiki/物品:" + name);
            foreach (var method in new[] { ItemFishingMethod.Rod, ItemFishingMethod.Spear, ItemFishingMethod.Rod | ItemFishingMethod.Spear })
                Check(ItemExternalReferences.Url(ItemReferenceSite.FishCake, 20144, null, method)!.AbsoluteUri
                    == "https://fish.ffmomola.com/#/wiki/fish/20144");
        });
        test("Unresolved external identity or fish mapping never produces a speculative reference", () =>
        {
            Check(ItemExternalReferences.Url(ItemReferenceSite.Huiji, 1, null, 0) is null);
            Check(ItemExternalReferences.Url(ItemReferenceSite.Huiji, 1, " ", 0) is null);
            Check(ItemExternalReferences.Url(ItemReferenceSite.FishCake, 1, "物品", 0) is null);
            Check(ItemExternalReferences.Url((ItemReferenceSite)999, 1, "物品", ItemFishingMethod.Rod) is null);
            foreach (var site in Enum.GetValues<ItemReferenceSite>())
                Check(ItemExternalReferences.Url(site, 0, "物品", ItemFishingMethod.Rod) is null);
        });
    }

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Fish acquisition or external reference assertion failed.");
    }
}
