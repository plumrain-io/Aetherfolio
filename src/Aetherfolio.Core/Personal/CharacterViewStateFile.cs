using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aetherfolio.Core;

public sealed class UnsupportedViewSchemaException(int version) : Exception("Unsupported view schema.")
{
    public int Version { get; } = version;
}
public sealed class ViewStateScopeException() : Exception("View belongs to a different character partition.");
public sealed record ViewStateLoadResult<T>(T? Filter, bool RecoveredFromBackup = false, ViewPageCursor? Cursor = null) where T : class;

/// <summary>小型角色视图共用有界、作用域保护与原子写入；不保存目录或数组。</summary>
internal sealed class CharacterViewStateFile<T> where T : class
{
    internal const int CurrentSchemaVersion = 1;
    internal const int MaximumBytes = 16 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 8,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private sealed record Envelope(int SchemaVersion, string Scope, T Filter,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ViewPageCursor? Cursor);
    private readonly string scope;
    private readonly Action<T> validate;
    public string FilePath
    {
        get;
    }
    public string BackupPath => FilePath + ".bak";

    internal CharacterViewStateFile(string path, string scope, Action<T> validate)
    {
        if (scope.Length != 64 || scope.Any(x => !char.IsAsciiHexDigit(x)))
            throw new ArgumentException("Invalid view partition.", nameof(scope));
        FilePath = Path.GetFullPath(path);
        this.scope = scope;
        this.validate = validate;
    }
    internal ViewStateLoadResult<T> Load()
    {
        ProtectMetadata();
        if (!File.Exists(FilePath))
            return File.Exists(BackupPath) ? Read(BackupPath) with
            {
                RecoveredFromBackup = true
            } : new(null);
        try
        {
            return Read(FilePath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            if (!File.Exists(BackupPath))
                throw;
            return Read(BackupPath) with
            {
                RecoveredFromBackup = true
            };
        }
    }
    internal void Save(T filter, ViewPageCursor? cursor = null)
    {
        if (cursor is { IsValid: false })
            throw new InvalidDataException("Invalid view cursor.");
        validate(filter);
        ProtectMetadata();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(CurrentSchemaVersion, scope, filter, cursor), JsonOptions);
        if (bytes.Length > MaximumBytes)
            throw new InvalidDataException("View exceeds the file size limit.");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            ProtectMetadata();
            if (File.Exists(FilePath))
            {
                // 从备份恢复后修复坏主时，不能再把坏主覆盖到唯一有效备份。
                string? backup = BackupPath;
                try
                {
                    Read(FilePath);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    backup = null;
                }
                File.Replace(temporary, FilePath, backup);
            }
            else
                File.Move(temporary, FilePath);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
    private ViewStateLoadResult<T> Read(string path)
    {
        using var document = ReadDocument(path);
        CheckMetadata(document.RootElement);
        RejectDuplicateFields(document.RootElement);
        if (!document.RootElement.TryGetProperty("filter", out var value) || value.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Missing view filter.");
        var filter = value.Deserialize<T>(JsonOptions) ?? throw new InvalidDataException("Missing view filter.");
        validate(filter);
        ViewPageCursor? cursor = null;
        if (document.RootElement.TryGetProperty("cursor", out var savedCursor))
        {
            // 可选导航损坏只退回第一页，不丢弃仍有效的角色筛选。
            try
            {
                cursor = savedCursor.Deserialize<ViewPageCursor>(JsonOptions);
            }
            catch (JsonException) { }
            if (cursor is { IsValid: false })
                cursor = null;
        }
        return new(filter, Cursor: cursor);
    }
    private void ProtectMetadata()
    {
        foreach (var path in new[] { FilePath, BackupPath })
        {
            if (!File.Exists(path))
                continue;
            try
            {
                using var document = ReadDocument(path);
                CheckMetadata(document.RootElement);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
        }
    }
    private void CheckMetadata(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid view root.");
        var schemas = root.EnumerateObject().Where(x => string.Equals(x.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var field in schemas)
            if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var version)
                && version > CurrentSchemaVersion)
                throw new UnsupportedViewSchemaException(version);
        var scopes = root.EnumerateObject().Where(x => string.Equals(x.Name, "scope", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var field in scopes)
            if (field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is { } value && value != scope)
                throw new ViewStateScopeException();
        if (schemas.Length != 1 || schemas[0].Name != "schemaVersion"
            || schemas[0].Value.ValueKind != JsonValueKind.Number || !schemas[0].Value.TryGetInt32(out var schema)
            || schema != CurrentSchemaVersion || scopes.Length != 1 || scopes[0].Name != "scope"
            || scopes[0].Value.ValueKind != JsonValueKind.String || scopes[0].Value.GetString() != scope)
            throw new InvalidDataException("Missing or duplicate view metadata.");
    }
    private static JsonDocument ReadDocument(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > MaximumBytes)
            throw new IOException("View exceeds the file size limit.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new InvalidDataException("View changed while reading.");
        return JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
    }
    private static void RejectDuplicateFields(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in value.EnumerateObject())
            {
                if (!names.Add(field.Name))
                    throw new InvalidDataException("Duplicate view field.");
                RejectDuplicateFields(field.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            throw new InvalidDataException("View arrays are not supported.");
    }
}
