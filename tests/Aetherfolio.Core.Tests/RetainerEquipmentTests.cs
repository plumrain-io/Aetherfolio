using Aetherfolio.Core;

static class RetainerEquipmentTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Retainer equipment assertion failed.");
    }
    public static RetainerEquipmentSnapshot Sample(DateTimeOffset at, int perception = 100, ulong token = 55,
        RetainerProfession? profession = null)
        => new(token, at, profession ?? new(16, 50),
            Enumerable.Range(0, 14).Select(i => new RetainerEquipmentSlot(i, i == 0 ? new(10, true) : null,
                Enumerable.Range(0, 5).Select(m => new RetainerMateria((ushort)(i == 0 && m == 0 ? 1 : 0), 0)).ToArray())).ToArray(),
            100, 200, perception);
    public static void Register(Action<string, Action> test)
    {
        test("A confirmed equipment owner removal survives restart and late cache writers", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var store = new CharacterDataPartition(root).OpenRetainerEquipment(1);
            store.Save([Sample(at), Sample(at, token: 56)]);
            store.Save(new RetainerEquipmentCacheState(at.AddSeconds(1), [Sample(at)],
                new(at.AddSeconds(1), [55, 57])));
            Check(store.Load().Select(x => x.Token).SequenceEqual([55ul]));
            store.Save([Sample(at.AddSeconds(2), token: 56)]);
            Check(store.Load().Select(x => x.Token).SequenceEqual([55ul]));
            store.Save([Sample(at.AddSeconds(3), token: 57)]);
            Check(store.Load().Select(x => x.Token).SequenceEqual([55ul, 57ul]));
        }));
        test("Equipment cache merges each owner by sample time without treating a partial save as a roster deletion", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenRetainerEquipment(1);
            old.Save([Sample(at), Sample(at, token: 56)]);
            var current = parts.OpenRetainerEquipment(1);
            current.Save([Sample(at.AddSeconds(2), perception: 500)]);
            old.Save([Sample(at.AddSeconds(3), token: 56)]);
            var restored = current.Load();
            Check(restored.Count == 2 && restored.Single(x => x.Token == 55).Perception == 500
                && restored.Single(x => x.Token == 56).CapturedAt == at.AddSeconds(3));
        }));
        test("Equipment schema1 keeps original samples during membership upgrade and protects future documents", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow.AddDays(-1);
            var store = new CharacterDataPartition(root).OpenRetainerEquipment(1);
            var sample = Sample(at);
            store.Save([sample]);
            var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            document["schema"] = 1;
            document.AsObject().Remove("membership");
            File.WriteAllText(store.FilePath, document.ToJsonString());
            var restored = store.LoadState()!;
            Check(store.RequiresUpgrade && restored.Membership is null
                && restored.Entries.Single().SameContents(sample));
            store.Save(restored);
            Check(!store.RequiresUpgrade && store.Load().Single().CapturedAt == at);
            document["schema"] = 99;
            File.WriteAllText(store.FilePath + ".bak", document.ToJsonString());
            try
            {
                store.Load();
                throw new Exception("Future backup was accepted.");
            }
            catch (UnsupportedSchemaVersionException)
            {
                Check(store.LastLoadFailure is { Code: RetainerCacheFailureCode.FutureSchema, RequiresReset: false });
            }
        }));
        test("Retainer equipment persists HQ materia profession and attributes and rejects late writes", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainerEquipment(1);
            store.Save([Sample(at)]);
            store.Save([Sample(at.AddSeconds(-1), 5)]);
            var read = parts.OpenRetainerEquipment(1).Load().Single();
            Check(read.SameContents(Sample(at)) && read.CapturedAt == at && read.Slots[0].Item!.Value.IsHQ
                && read.Slots[0].Materia[0].Id == 1);
            Check(parts.OpenRetainerEquipment(2).Load().Count == 0);
            parts.ClearInventoryCaches(1);
            Check(parts.OpenRetainerEquipment(1).Load().Count == 0);
            try
            {
                store.Save([Sample(at.AddSeconds(1))]);
                throw new Exception("Reset writer was accepted.");
            }
            catch (InvalidOperationException) { }
        }));
        test("Retainer equipment freezes materia arrays and rejects partial or duplicated slots", () =>
        {
            var sample = Sample(DateTimeOffset.UtcNow);
            var slots = sample.Slots.ToArray();
            var materia = slots[0].Materia.ToArray();
            slots[0] = slots[0] with
            {
                Materia = materia
            };
            var frozen = new RetainerEquipmentSnapshot(55, sample.CapturedAt, sample.Profession, slots);
            materia[0] = new(999, 1);
            Check(frozen.Slots[0].Materia[0].Id == 1);
            slots[1] = slots[0];
            try
            {
                _ = new RetainerEquipmentSnapshot(55, sample.CapturedAt, sample.Profession, slots);
                throw new Exception("Bad slots accepted.");
            }
            catch (InvalidDataException) { }
        });
        test("Venture yield uses perception thresholds inclusively and cannot turn unknown gear into zero", () =>
        {
            var task = new ItemVentureSource(1, 10, "矿工", 50, 1, 60, 0, 200, [5, 10, 15])
            {
                ClassJobIds = [16],
                JobRequirementsKnown = true,
                QuantityStat = RetainerVentureStat.Perception,
                YieldTiers = [new(0, 5), new(100, 10), new(150, 15)]
            };
            var profession = new RetainerProfession(16, 50);
            Check(RetainerVentureEligibility.Assess(task, profession, null) == new RetainerVentureAssessment(null, null));
            Check(RetainerVentureEligibility.Assess(task, profession, Sample(DateTimeOffset.UtcNow, 99)).ExpectedQuantity == 5);
            Check(RetainerVentureEligibility.Assess(task, profession, Sample(DateTimeOffset.UtcNow, 100)).ExpectedQuantity == 10);
            Check(RetainerVentureEligibility.Assess(task, profession, Sample(DateTimeOffset.UtcNow, 150)).ExpectedQuantity == 15);
            Check(RetainerVentureEligibility.Assess(task with
            {
                RequiredGathering = 201
            }, profession,
                Sample(DateTimeOffset.UtcNow)).GearMeetsMinimum == false);
            Check(RetainerVentureEligibility.Assess(task, new(17, 50), Sample(DateTimeOffset.UtcNow)).GearMeetsMinimum == false);
        });
        test("Venture combat and fisher thresholds remain distinct and profession changes invalidate gear", () =>
        {
            var task = new ItemVentureSource(1, 10, "战斗", 50, 1, 60, 100, 0, [5, 10])
            {
                ClassJobIds = [1, 18],
                JobRequirementsKnown = true,
                QuantityStat = RetainerVentureStat.ItemLevel,
                YieldTiers = [new(0, 5), new(100, 10)]
            };
            var gear = Sample(DateTimeOffset.UtcNow, 150, profession: new(1, 50));
            Check(RetainerVentureEligibility.Assess(task, new(1, 50), gear).ExpectedQuantity == 10);
            Check(RetainerVentureEligibility.Assess(task, new(1, 51), gear).GearMeetsMinimum is null);
            var fish = task with
            {
                RequiredItemLevel = 0,
                RequiredGathering = 200,
                QuantityStat = RetainerVentureStat.FishingPerception,
                YieldTiers = [new(0, 5), new(150, 10)]
            };
            Check(RetainerVentureEligibility.Assess(fish, new(18, 50),
                Sample(DateTimeOffset.UtcNow, 149, profession: new(18, 50))).ExpectedQuantity == 5);
            Check(RetainerVentureEligibility.Assess(fish, new(18, 50),
                Sample(DateTimeOffset.UtcNow, 150, profession: new(18, 50))).ExpectedQuantity == 10);
        });
    }
    private static void InDirectory(Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "af-equipment-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally { Directory.Delete(directory, true); }
    }
}
