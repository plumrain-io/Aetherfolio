using System.Globalization;
using System.IO.Compression;

namespace Aetherfolio.Core;

public sealed record InventoryCacheExportResult(string FilePath, int FileCount, IReadOnlyList<string> MissingFiles);

public sealed class InventoryCacheExportEmptyException() : InvalidOperationException("No saved inventory caches are available.");

public sealed partial class CharacterDataPartition
{
    private static readonly string[] inventoryExportFiles =
    [
        "inventory.json",
        "retainer-inventory.json",
        "retainer-roster.json",
        "saddlebag-inventory.json",
        "retainer-market.json",
        "retainer-equipment.json"
    ];

    /// <summary>仅流式复制当前角色的原始采集文件，不序列化模型、不枚举角色或复制设置与密钥。</summary>
    public InventoryCacheExportResult ExportInventoryCaches(ulong currentCharacter, string outputDirectory,
        DateTimeOffset exportedAt, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = CurrentDirectory(currentCharacter);
        var destination = Path.GetFullPath(outputDirectory);
        var sources = new List<(string Name, FileStream Stream)>();
        var missing = new List<string>();
        string? temporary = null;
        try
        {
            foreach (var name in inventoryExportFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // 写入端原子替换文件；允许替换但禁止原地改写，句柄始终读取打开时的完整版本。
                    var source = new FileStream(Path.Combine(directory, name), FileMode.Open, FileAccess.Read,
                        FileShare.Read | FileShare.Delete, 65536, FileOptions.SequentialScan);
                    sources.Add((name, source));
                }
                catch (FileNotFoundException)
                {
                    missing.Add(name);
                }
                catch (DirectoryNotFoundException)
                {
                    missing.Add(name);
                }
            }
            if (sources.Count == 0)
                throw new InventoryCacheExportEmptyException();

            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(destination);
            var temporaryPath = Path.Combine(destination, ".Aetherfolio_Inventory_" + Guid.NewGuid().ToString("N") + ".tmp");
            temporary = temporaryPath;
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var buffer = new byte[65536];
                    foreach (var source in sources)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = zip.CreateEntry(source.Name, CompressionLevel.Fastest);
                        using var content = entry.Open();
                        int count;
                        while ((count = source.Stream.Read(buffer)) != 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            content.Write(buffer, 0, count);
                        }
                    }
                }
                file.Flush(true);
            }

            // ZIP 完整关闭后才发布最终文件名；同秒多次导出追加序号，不覆盖已有导出。
            var prefix = "Aetherfolio_Inventory_" + exportedAt.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            for (var suffix = 0; ; suffix++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = prefix + (suffix == 0 ? "" : "_" + suffix.ToString(CultureInfo.InvariantCulture)) + ".zip";
                var path = Path.Combine(destination, name);
                try
                {
                    File.Move(temporaryPath, path);
                    temporary = null;
                    return new(path, sources.Count, missing.ToArray());
                }
                catch (IOException) when (File.Exists(path))
                {
                    // 另一实例或同秒导出先占用了文件名，使用下一序号。
                }
            }
        }
        finally
        {
            foreach (var source in sources)
                source.Stream.Dispose();
            if (temporary is not null && File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
