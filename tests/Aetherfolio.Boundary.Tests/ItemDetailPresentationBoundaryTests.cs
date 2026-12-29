using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

internal static class ItemDetailPresentationBoundaryTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Identical vendor previews aggregate without discarding distinct shop routes or conditions", () =>
        {
            var first = new ItemVendorOffer(1, "NPC", 1, "Shop", VendorKind.Exchange,
                [new(new(10), 2)], [new(11, 1, "token")], [], true);
            var second = first with
            {
                ShopId = 2,
                Shop = "Another shop"
            };
            var third = first with
            {
                ShopId = 3,
                Costs = [new(11, 2, "token")]
            };
            var index = new ItemKnowledgeIndex([], [first, second, third]);
            var model = new ItemDetailViewModel();
            model.Update(new(10, "Item", "Material", false), new(10), index, false, false,
                new TextLocalizer(UiText.LoadAll()));
            if (model.VendorPreview.Count != 2 || model.Presentation!.Purchases.Count != 3
                || model.VendorPreview[0].Cost == model.VendorPreview[1].Cost)
                throw new Exception("Preview aggregation lost distinct business facts.");
            model.Reset();
            if (model.VendorPreview.Count != 0 || model.FishMethods != ItemFishingMethod.None)
                throw new Exception("Closed detail retained presentation data.");
        });
        test("Detail projection caches unchanged frames and invalidates only its own item quality or data", () =>
        {
            static void Check(bool value)
            {
                if (!value)
                    throw new Exception("Detail projection cache assertion failed.");
            }
            var model = new ItemDetailViewModel();
            var other = new ItemDetailViewModel();
            var item = new ItemFact(10, "Item", "Material", true, Definition:
                new("", 99999, 0, 99, new(0, 0, 1, 0, false, false, false, false)));
            var index = new ItemKnowledgeIndex([new(1, 10, 1, "CRP", 1, [], false)], [], achievementRewards: []);
            var first = model.Update(item, new(10), index, false, false);
            var otherFirst = other.Update(item, new(10), index, false, false);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (var frame = 0; frame < 10_000; frame++)
                Check(ReferenceEquals(first, model.Update(item, new(10), index, false, false)));
            timer.Stop();
            var stableAllocation = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Check(stableAllocation < 1024);
            Console.WriteLine($"PERF detail stableFrames=10000 projections={model.ProjectionCount} elapsedMs={timer.Elapsed.TotalMilliseconds:F3} allocatedBytes={stableAllocation}; standalone test process");
            Check(model.ProjectionCount == 1);
            var high = model.Update(item, new(10, true), index, false, false);
            Check(!high.CraftingSource.HasEvidence && first.CraftingSource.HasEvidence && other.ProjectionCount == 1);
            model.Update(item, new(10, true), null, true, false);
            Check(model.Presentation!.Purchase.State == ItemRelationState.Loading);
            model.Update(item, new(10, true), null, false, true);
            Check(model.Presentation!.Purchase.State == ItemRelationState.Unavailable);
            model.Update(item with
            {
                Definition = item.Definition! with
                {
                    NpcSellPrice = 1
                }
            }, new(10), index, false, false);
            Check(model.ProjectionCount == 5 && ReferenceEquals(other.Presentation, otherFirst));
            model.Reset();
            Check(model.Presentation is null && ReferenceEquals(other.Presentation, otherFirst));
        });
        test("Vendor rows retain confirmed offers when overall vendor coverage is unavailable", () =>
        {
            var offer = new ItemVendorOffer(1, "NPC", 1, "Shop", VendorKind.Exchange,
                [new(new(10), 2)], [new(11, 1, "token"), new(12, 3, "material")], [], true);
            var index = new ItemKnowledgeIndex([], [offer], vendorDataAvailable: false);
            var rows = VendorLocationRows.Build(index, new(10), new TextLocalizer(UiText.LoadAll()), _ => "Material");
            if (rows.Rows.Count != 1 || !rows.Rows[0].HasCondition || rows.Rows[0].Quantity != 2)
                throw new Exception("Partial vendor coverage lost its confirmed relationship.");
        });
    }
}
