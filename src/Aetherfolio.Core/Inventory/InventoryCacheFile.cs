using System.Text.Json;

namespace Aetherfolio.Core;

/// <summary>明确属于其他角色分区的缓存不可当作损坏文件恢复或覆盖。</summary>
public sealed class InventoryCacheScopeMismatchException()
    : InvalidOperationException("Inventory cache scope does not match.")
{
}

/// <summary>库存小文件共用的严格读取、未来schema保护及原子替换；不含角色发现逻辑。</summary>
internal sealed class InventoryCacheFile(string path, string scope, int supportedSchema = 1)
{
    internal static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    public string FilePath { get; } = Path.GetFullPath(path);
    private readonly Guid generation = ReadGeneration(Path.GetFullPath(path));
    private bool recovered;
    public bool RecoveredOnLoad
    {
        get; private set;
    }
    public bool CanRebuildAfterLoadFailure
    {
        get; private set;
    }
    private readonly int maximumSupportedSchema = supportedSchema is >= 1 and <= 16
        ? supportedSchema : throw new ArgumentOutOfRangeException(nameof(supportedSchema));

    public T? Load<T>(Func<JsonElement, T> decode) where T : class
    {
        recovered = false;
        RecoveredOnLoad = false;
        CanRebuildAfterLoadFailure = false;
        EnsureGeneration();
        T? result;
        try
        {
            result = LoadCore(decode);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            // 仅缓存内容损坏允许后续真实采样重建；作用域、未来格式、代次和IO失败不在此列。
            EnsureGeneration();
            CanRebuildAfterLoadFailure = true;
            throw;
        }
        EnsureGeneration();
        RecoveredOnLoad = recovered;
        return result;
    }
    private T? LoadCore<T>(Func<JsonElement, T> decode) where T : class
    {
        ProtectDocument(FilePath);
        ProtectDocument(FilePath + ".bak");
        if (!File.Exists(FilePath))
        {
            if (!File.Exists(FilePath + ".bak"))
                return null;
            var backup = Read(FilePath + ".bak", decode);
            recovered = true;
            return backup;
        }
        try
        {
            return Read(FilePath, decode);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            if (!File.Exists(FilePath + ".bak"))
                throw;
            var backup = Read(FilePath + ".bak", decode);
            recovered = true;
            return backup;
        }
    }
    public void Save<T>(T document, Func<JsonElement, T> reconcile) where T : class
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        // 文件锁覆盖不同插件加载实例；旧实例的晚写不能覆盖新实例已经落盘的较新采样。
        using var lease = new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        EnsureGeneration();
        ProtectDocument(FilePath);
        ProtectDocument(FilePath + ".bak");
        if (File.Exists(FilePath))
        {
            try
            {
                document = Read(FilePath, reconcile) ?? document;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                recovered = true;
            }
        }
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var json = new Utf8JsonWriter(file))
                {
                    json.WriteStartObject();
                    json.WriteString("generation", generation);
                    foreach (var field in JsonSerializer.SerializeToElement(document, Options).EnumerateObject())
                        field.WriteTo(json);
                    json.WriteEndObject();
                    json.Flush();
                }
                file.Flush(true);
            }
            // 恢复后不能将损坏的主文件轮换成唯一备份。
            if (File.Exists(FilePath))
                File.Replace(temporary, FilePath, recovered ? null : FilePath + ".bak");
            else
                File.Move(temporary, FilePath);
            recovered = false;
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
    private T? Read<T>(string file, Func<JsonElement, T> decode) where T : class
    {
        using var json = Parse(file);
        ProtectScope(json.RootElement);
        RejectDuplicates(json.RootElement);
        return DocumentGeneration(json.RootElement) == generation ? decode(json.RootElement) : null;
    }
    private void EnsureGeneration()
    {
        if (ReadGeneration(FilePath) != generation)
            throw new InvalidOperationException("Inventory cache instance was reset.");
    }
    private static Guid ReadGeneration(string file)
    {
        if (!File.Exists(file + ".generation"))
            return Guid.Empty;
        if (!Guid.TryParseExact(File.ReadAllText(file + ".generation"), "N", out var value))
            throw new InvalidDataException("Invalid inventory cache generation.");
        return value;
    }
    private static Guid DocumentGeneration(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("generation", out var field))
            return Guid.Empty;
        if (field.ValueKind != JsonValueKind.String || !field.TryGetGuid(out var value))
            throw new InvalidOperationException("Invalid cache generation.");
        return value;
    }
    /// <summary>显式清理先轮换持久代次，再删主文件/备份；旧实例即使晚到也不能写回。</summary>
    internal static void Reset(string path)
    {
        var file = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var lease = AcquireResetLease(file);
        var marker = file + ".generation";
        var temporary = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(System.Text.Encoding.ASCII.GetBytes(Guid.NewGuid().ToString("N")));
                stream.Flush(true);
            }
            File.Move(temporary, marker, overwrite: true);
            // 不删除锁文件或分区密钥，也不枚举任意目录。
            File.Delete(file);
            File.Delete(file + ".bak");
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
    private static FileStream AcquireResetLease(string file)
    {
        // 只在后台执行，给正在收尾的写入最多两秒；不在Framework等待磁盘锁。
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 100)
            {
                Thread.Sleep(20);
            }
        }
    }
    private static JsonDocument Parse(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 2_000_000)
            throw new InvalidDataException("Inventory cache too large.");
        return JsonDocument.Parse(stream, new()
        {
            MaxDepth = 16
        });
    }
    private void ProtectDocument(string file)
    {
        if (!File.Exists(file))
            return;
        try
        {
            using var json = Parse(file);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return;
            foreach (var field in json.RootElement.EnumerateObject())
                if (field.Name.Equals("schema", StringComparison.OrdinalIgnoreCase) && field.Value.ValueKind == JsonValueKind.Number
                    && field.Value.TryGetDouble(out var numericVersion) && numericVersion > maximumSupportedSchema)
                    throw new UnsupportedSchemaVersionException(field.Value.TryGetInt32(out var version) ? version : int.MaxValue);
            ProtectScope(json.RootElement);
            _ = DocumentGeneration(json.RootElement);
        }
        catch (JsonException) { }
    }
    private void ProtectScope(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return;
        foreach (var field in root.EnumerateObject())
            if (field.Name.Equals("scope", StringComparison.OrdinalIgnoreCase)
                && field.Value.ValueKind == JsonValueKind.String
                && field.Value.GetString() is { Length: > 0 } actual
                && !string.Equals(actual, scope, StringComparison.Ordinal))
                throw new InventoryCacheScopeMismatchException();
    }
    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in element.EnumerateObject())
            {
                if (!fields.Add(field.Name))
                    throw new InvalidDataException("Duplicate cache field.");
                RejectDuplicates(field.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
                RejectDuplicates(item);
    }
}
