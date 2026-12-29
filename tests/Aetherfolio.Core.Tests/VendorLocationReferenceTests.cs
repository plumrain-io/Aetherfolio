using System.Text;

using Aetherfolio.Core;

static class VendorLocationReferenceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Vendor location reference assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Embedded vendor positions retain pinned coordinates with valid map projections", () =>
        {
            var rows = VendorNpcLocationReferences.ReadEmbedded(default);
            Check(rows.Count is > 0 and <= 2000 && rows.Select(x => x.NpcId).Distinct().Count() == rows.Count);
            Check(rows.Any(x => x.NpcId == 1006004 && x.MapId == 3 && x.MapX == 10.02f && x.MapY == 8.42f));
            Check(rows.Any(x => x.NpcId == 1006005 && x.MapId == 11 && x.MapX == 11.35f && x.MapY == 14.35f));
            Check(rows.Any(x => x.NpcId == 1001616 && x.MapId == 14 && x.MapX == 14.28f && x.MapY == 10.9f));
            Check(rows.Any(x => x.NpcId == 1036722 && x.MapId == 665 && x.MapX == 34.74f && x.MapY == 35.18f));
            Check(rows.All(x => VendorNpcLocationReferences.TryToWorldCoordinates(
                x.MapX, x.MapY, 100, 0, 0, out _, out _)));
        });
        test("Vendor LGB positions require one explicit map for the same territory and never guess a floor", () =>
        {
            Check(VendorNpcLocationReferences.ResolveSingleMap(128, [(11, 128)]) == 11);
            Check(VendorNpcLocationReferences.ResolveSingleMap(128, [(11, 129)]) is null);
            Check(VendorNpcLocationReferences.ResolveSingleMap(128, [(11, 128), (12, 128)]) is null);
            Check(VendorNpcLocationReferences.ResolveSingleMap(128, []) is null);
            Check(VendorNpcLocationReferences.ResolveSingleMap(0, [(11, 0)]) is null);
            Check(VendorNpcLocationReferences.ResolveSingleMap(128, [(0, 128)]) is null);
        });
        test("Vendor references reject duplicates invalid coordinates budgets and cancellation before returning partial data", () =>
        {
            const string entry = """{"npc":10,"map":11,"x":10,"y":12}""";
            static string Document(string locations, int schema = 1, string source = "f2918cca2b159d05f569e24b5828b5af38444d0a")
                => $$"""{"schema":{{schema}},"source":"{{source}}","locations":[{{locations}}]}""";
            static void Reject(string text)
            {
                using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
                try
                {
                    VendorNpcLocationReferences.Read(input, default);
                }
                catch (InvalidDataException)
                {
                    return;
                }
                throw new Exception("Invalid vendor references were accepted.");
            }
            Reject(Document(entry + "," + entry));
            Reject(Document(entry, schema: 2));
            Reject(Document(entry, source: "unknown"));
            Reject(Document(entry.Replace("\"npc\":10", "\"npc\":0")));
            Reject(Document(entry.Replace("\"map\":11", "\"map\":0")));
            Reject(Document(entry.Replace("\"x\":10", "\"x\":101")));
            Reject(Document(entry.Replace("\"y\":12", "\"y\":0")));
            Reject(Document(string.Join(",", Enumerable.Repeat(entry, 2001))));
            Reject(new string(' ', 500_001));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(Document(entry)));
            try
            {
                VendorNpcLocationReferences.Read(input, cancelled.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            throw new Exception("Cancelled vendor references were read.");
        });
    }
}
