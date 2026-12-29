using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aetherfolio.Core;

/// <summary>保存稳定列键、文本过滤、排序及显式列显示覆盖，不保存表格行。</summary>
public sealed record LocalTableStateSnapshot(
    string Key,
    IReadOnlyDictionary<string, string> Filters,
    IReadOnlyList<LocalTableSort> Sorts,
    int Page = 0,
    uint? SelectedId = null,
    IReadOnlyDictionary<string, bool>? Columns = null);

/// <summary>
/// 全局、有界的表头偏好。Capture 只更新托管快照，页面生命周期显式 Flush，
/// 避免每次按键在绘制回调内刷新磁盘。辅助偏好故障不传播到宿主。
/// </summary>
public sealed class LocalTableStateStore
{
    public const int CurrentSchemaVersion = 4;
    public const int MaximumBytes = 16 * 1024;
    public const int MaximumTables = 32;
    public const int MaximumFiltersPerTable = 32;
    public const int MaximumSortsPerTable = 16;
    public const int MaximumPageIndex = 100_000;
    public const int MaximumKeyLength = 96;
    public const int MaximumFilterLength = UserInputLimits.ColumnFilter;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 8,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private sealed record Envelope(int SchemaVersion, IReadOnlyList<LocalTableStateSnapshot> Tables);
    private enum ReadKind
    {
        Missing, Valid, Corrupt, Protected, Unavailable
    }
    private sealed record ReadResult(ReadKind Kind, IReadOnlyList<LocalTableStateSnapshot>? States = null);
    private readonly object sync = new();
    private readonly Dictionary<string, LocalTableStateSnapshot> states = new(StringComparer.Ordinal);
    private readonly Action<Exception>? report;
    private bool readOnly, dirty, failureReported;

    public string FilePath
    {
        get;
    }
    public string BackupPath => FilePath + ".bak";
    public bool IsReadOnly
    {
        get
        {
            lock (sync)
                return readOnly;
        }
    }

    public LocalTableStateStore(string path, Action<Exception>? report = null)
    {
        FilePath = Path.GetFullPath(path);
        this.report = report;
        var primary = Read(FilePath);
        var backup = Read(BackupPath);
        // 两份都预检；有效主文件不能绕过未来版本备份或超大文件保护。
        readOnly = primary.Kind is ReadKind.Protected or ReadKind.Unavailable
            || backup.Kind is ReadKind.Protected or ReadKind.Unavailable;
        var loaded = primary.Kind == ReadKind.Valid ? primary : backup;
        if (loaded.Kind == ReadKind.Valid)
            foreach (var state in loaded.States!)
                states.Add(state.Key, state);
        else if (primary.Kind != ReadKind.Missing || backup.Kind != ReadKind.Missing)
            readOnly = true;
        if (readOnly || primary.Kind == ReadKind.Corrupt || backup.Kind == ReadKind.Corrupt)
            Report(new InvalidDataException("Table preferences could not be fully loaded."));
    }

    public bool TryGet(string key, out LocalTableStateSnapshot state)
    {
        ValidateKey(key);
        lock (sync)
        {
            if (states.TryGetValue(key, out var existing))
            {
                state = Clone(existing);
                return true;
            }
        }
        state = new(key, new Dictionary<string, string>(), []);
        return false;
    }

    public IReadOnlyList<LocalTableStateSnapshot> Snapshot()
    {
        lock (sync)
            return states.Values.Select(Clone).ToArray();
    }

    public bool Capture(LocalTableStateSnapshot state)
    {
        var normalized = Normalize(state);
        lock (sync)
        {
            if (readOnly)
                return false;
            var exists = states.TryGetValue(normalized.Key, out var previous);
            var empty = normalized.Filters.Count == 0 && normalized.Sorts.Count == 0
                && normalized.Page == 0 && normalized.SelectedId is null && normalized.Columns!.Count == 0;
            if (empty && !exists || exists && Same(previous!, normalized))
                return false;
            if (!exists && states.Count >= MaximumTables)
            {
                Report(new InvalidDataException("Table preference capacity reached."));
                return false;
            }
            if (empty)
                states.Remove(normalized.Key);
            else
                states[normalized.Key] = normalized;
            // 拒收本次超限更新，不淘汰其他表，也不把内存推进到无法落盘的状态。
            if (Serialize().Length > MaximumBytes)
            {
                if (exists)
                    states[normalized.Key] = previous!;
                else
                    states.Remove(normalized.Key);
                Report(new InvalidDataException("Table preference byte capacity reached."));
                return false;
            }
            dirty = true;
            return true;
        }
    }

    public bool Flush()
    {
        lock (sync)
        {
            if (readOnly || !dirty)
                return false;
            string? temporary = null;
            try
            {
                ProtectFiles();
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(Serialize());
                    output.Flush(true);
                }
                ProtectFiles();
                if (File.Exists(FilePath))
                {
                    // 主文件损坏时用原子替换修复它，保留已验证的备份。
                    var backup = Read(FilePath).Kind == ReadKind.Valid ? BackupPath : null;
                    File.Replace(temporary, FilePath, backup);
                }
                else
                    File.Move(temporary, FilePath);
                dirty = false;
                failureReported = false;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Report(ex);
                return false;
            }
            finally
            {
                if (temporary is not null)
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private void ProtectFiles()
    {
        var primary = Read(FilePath).Kind;
        var backup = Read(BackupPath).Kind;
        if (primary == ReadKind.Protected || backup == ReadKind.Protected)
        {
            readOnly = true;
            throw new IOException("Table preferences are protected.");
        }
        if (primary == ReadKind.Unavailable || backup == ReadKind.Unavailable)
            throw new IOException("Table preferences are unavailable.");
    }

    private byte[] Serialize() => JsonSerializer.SerializeToUtf8Bytes(new Envelope(CurrentSchemaVersion,
        states.Values.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray()), Options);

    private static ReadResult Read(string path)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > MaximumBytes)
                return new(ReadKind.Protected);
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (input.ReadByte() != -1)
                return new(ReadKind.Protected);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(ReadKind.Corrupt);
            var schemas = root.EnumerateObject()
                .Where(x => string.Equals(x.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (schemas.Any(x => Integer(x.Value, out var version) && version > CurrentSchemaVersion))
                return new(ReadKind.Protected);
            if (schemas.Length != 1 || schemas[0].Name != "schemaVersion"
                || !Integer(schemas[0].Value, out var schema) || schema is not (1 or 2 or 3 or CurrentSchemaVersion))
                return new(ReadKind.Corrupt);
            RejectDuplicates(root);
            if (!root.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Array
                || tables.GetArrayLength() > MaximumTables)
                return new(ReadKind.Corrupt);
            var envelope = root.Deserialize<Envelope>(Options) ?? throw new InvalidDataException("Missing table state.");
            var loaded = envelope.Tables.Select(Normalize).ToArray();
            if (loaded.DistinctBy(x => x.Key, StringComparer.Ordinal).Count() != loaded.Length)
                return new(ReadKind.Corrupt);
            return new(ReadKind.Valid, loaded);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(ReadKind.Missing);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return new(ReadKind.Unavailable);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
        {
            return new(ReadKind.Corrupt);
        }
    }

    private static bool Integer(JsonElement value, out int number)
    {
        number = 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out number);
    }
    private static void RejectDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in value.EnumerateObject())
            {
                if (!names.Add(field.Name))
                    throw new InvalidDataException("Duplicate table field.");
                RejectDuplicates(field.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray())
                RejectDuplicates(item);
    }

    private static LocalTableStateSnapshot Normalize(LocalTableStateSnapshot value)
    {
        if (value is null || value.Filters is null || value.Sorts is null)
            throw new InvalidDataException("Missing table state fields.");
        ValidateKey(value.Key);
        if (value.Filters.Count > MaximumFiltersPerTable || value.Sorts.Count > MaximumSortsPerTable)
            throw new InvalidDataException("Too many table columns.");
        if (value.Page is < 0 or > MaximumPageIndex)
            throw new InvalidDataException("Invalid table page.");
        if (value.SelectedId == 0)
            throw new InvalidDataException("Invalid table selection.");
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, text) in value.Filters)
        {
            ValidateKey(key);
            if (text is null || text.Length > MaximumFilterLength)
                throw new InvalidDataException("Invalid table filter.");
            if (!string.IsNullOrWhiteSpace(text))
                filters.Add(key, text);
        }
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var sorts = new List<LocalTableSort>();
        foreach (var sort in value.Sorts.OrderBy(x => x?.Order ?? 0))
        {
            if (sort is null)
                throw new InvalidDataException("Missing table sort.");
            ValidateKey(sort.Key);
            if (sort.Order < 0 || !keys.Add(sort.Key))
                throw new InvalidDataException("Invalid table sort.");
            sorts.Add(sort with
            {
                Order = sorts.Count
            });
        }
        var columns = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (value.Columns is { } preferences)
        {
            if (preferences.Count > MaximumFiltersPerTable)
                throw new InvalidDataException("Too many column preferences.");
            foreach (var (key, visible) in preferences)
            {
                ValidateKey(key);
                columns.Add(key, visible);
            }
        }
        return new(value.Key, filters, sorts.ToArray(), value.Page, value.SelectedId, columns);
    }

    private static void ValidateKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumKeyLength
            || value.Any(x => !(char.IsAsciiLetterOrDigit(x) || x is '.' or '-' or '_')))
            throw new InvalidDataException("Invalid table state key.");
    }
    private static LocalTableStateSnapshot Clone(LocalTableStateSnapshot value)
        => new(value.Key, new Dictionary<string, string>(value.Filters, StringComparer.Ordinal),
            value.Sorts.ToArray(), value.Page, value.SelectedId,
            new Dictionary<string, bool>(value.Columns ?? new Dictionary<string, bool>(), StringComparer.Ordinal));
    private static bool Same(LocalTableStateSnapshot left, LocalTableStateSnapshot right)
        => left.Page == right.Page
            && left.SelectedId == right.SelectedId
            && left.Filters.Count == right.Filters.Count
            && left.Filters.All(x => right.Filters.TryGetValue(x.Key, out var text) && x.Value == text)
            && left.Sorts.SequenceEqual(right.Sorts)
            && left.Columns!.Count == right.Columns!.Count
            && left.Columns.All(x => right.Columns.TryGetValue(x.Key, out var visible) && x.Value == visible);
    private void Report(Exception error)
    {
        if (failureReported)
            return;
        failureReported = true;
        try
        {
            report?.Invoke(error);
        }
        catch { /* 诊断接收者故障同样不能影响表格偏好。 */ }
    }
}
