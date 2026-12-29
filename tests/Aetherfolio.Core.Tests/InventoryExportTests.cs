using System.IO.Compression;
using System.Text;

using Aetherfolio.Core;

static class InventoryExportTests
{
    private static readonly DateTimeOffset exportedAt = new(2026, 11, 15, 13, 24, 35, TimeSpan.FromHours(8));
    private static readonly string[] cacheNames =
    [
        "inventory.json", "retainer-inventory.json", "retainer-roster.json",
        "saddlebag-inventory.json", "retainer-market.json", "retainer-equipment.json"
    ];

    public static void Register(Action<string, Action> test)
    {
        test("Inventory ZIP contains only the current character's six original JSON files byte for byte", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(Path.Combine(root, "data"));
            var current = Path.GetDirectoryName(parts.OpenInventory(1).FilePath)!;
            var other = Path.GetDirectoryName(parts.OpenInventory(2).FilePath)!;
            Directory.CreateDirectory(current);
            Directory.CreateDirectory(other);
            var expected = new Dictionary<string, byte[]>();
            foreach (var name in cacheNames)
            {
                // 包括格式、换行与未知字段；导出不得以反序列化/重建的方式丢字段。
                var bytes = Encoding.UTF8.GetBytes("{\r\n  \"original\": \"" + name + "中文\", \"futureField\": 17\r\n}\n");
                expected.Add(name, bytes);
                File.WriteAllBytes(Path.Combine(current, name), bytes);
                File.WriteAllText(Path.Combine(other, name), "other character");
                File.WriteAllText(Path.Combine(current, name + ".bak"), "backup");
                File.WriteAllText(Path.Combine(current, name + ".generation"), "generation");
                File.WriteAllText(Path.Combine(current, name + ".lock"), "lease");
            }
            File.WriteAllText(Path.Combine(current, "personal-data.json"), "private settings");
            var result = parts.ExportInventoryCaches(1, Path.Combine(root, "downloads"), exportedAt);
            Check(result.FileCount == 6 && result.MissingFiles.Count == 0);
            Check(Path.GetFileName(result.FilePath) == "Aetherfolio_Inventory_2026-11-15_13-24-35.zip");
            using var zip = ZipFile.OpenRead(result.FilePath);
            Check(zip.Entries.Count == 6);
            foreach (var entry in zip.Entries)
            {
                using var content = entry.Open();
                using var copied = new MemoryStream();
                content.CopyTo(copied);
                Check(expected[entry.FullName].SequenceEqual(copied.ToArray()));
                Check(expected[entry.FullName].SequenceEqual(File.ReadAllBytes(Path.Combine(current, entry.FullName))));
            }
        }));
        test("Missing caches are reported without fabricating empty records or importing backups", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var source = parts.OpenInventory(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, "original inventory");
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(source)!, "retainer-market.json.bak"), "backup only");
            var result = parts.ExportInventoryCaches(1, Path.Combine(root, "downloads"), exportedAt);
            Check(result.FileCount == 1 && result.MissingFiles.Count == 5
                && result.MissingFiles.Contains("retainer-market.json"));
            using var zip = ZipFile.OpenRead(result.FilePath);
            Check(zip.Entries.Single().FullName == "inventory.json");
        }));
        test("No current-character cache or unavailable identity never exports another character or an empty ZIP", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var source = parts.OpenInventory(2).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, "other character");
            var destination = Path.Combine(root, "downloads");
            Reject<InventoryCacheExportEmptyException>(() => parts.ExportInventoryCaches(1, destination, exportedAt));
            Reject<InvalidOperationException>(() => parts.ExportInventoryCaches(0, destination, exportedAt));
            Check(!Directory.Exists(destination));
        }));
        test("Same-second ZIP exports preserve existing files and choose a distinct numbered name", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var source = parts.OpenInventory(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, "original inventory");
            var destination = Path.Combine(root, "downloads");
            var first = parts.ExportInventoryCaches(1, destination, exportedAt);
            var original = File.ReadAllBytes(first.FilePath);
            var second = parts.ExportInventoryCaches(1, destination, exportedAt);
            Check(second.FilePath != first.FilePath && Path.GetFileName(second.FilePath).EndsWith("_1.zip"));
            Check(original.SequenceEqual(File.ReadAllBytes(first.FilePath)));
            Check(Directory.GetFiles(destination).Length == 2);
        }));
        test("Cancellation and source or destination errors leave no partial ZIP and permit a retry", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var source = parts.OpenInventory(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            File.WriteAllText(source, "original inventory");
            var destination = Path.Combine(root, "downloads");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Reject<OperationCanceledException>(() => parts.ExportInventoryCaches(1, destination, exportedAt, cancellation.Token));
            Check(!Directory.Exists(destination));
            using (var locked = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Reject<IOException>(() => parts.ExportInventoryCaches(1, destination, exportedAt));
            File.WriteAllText(destination, "not a directory");
            Reject<IOException>(() => parts.ExportInventoryCaches(1, destination, exportedAt));
            Check(File.ReadAllText(destination) == "not a directory");
            File.Delete(destination);
            var result = parts.ExportInventoryCaches(1, destination, exportedAt);
            Check(Directory.GetFiles(destination).SequenceEqual([result.FilePath]));
            Check(File.ReadAllText(source) == "original inventory");
        }));
    }

    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Inventory export assertion failed.");
    }

    private static void Reject<T>(Action run) where T : Exception
    {
        try
        {
            run();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-inventory-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            run(root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
