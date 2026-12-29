using System.Runtime.InteropServices;
using System.Security;

using Aetherfolio.Core;

using Microsoft.Win32.SafeHandles;

namespace Aetherfolio.Game;

/// <summary>
/// 可重建的公共静态游戏索引。数据库仅保存按游戏数据版本和语言隔离的配方产物反向计数，
/// 不保存角色、库存或用于最终展示的名称/图标；UI 展示始终从当前 Lumina 数据读取。
/// </summary>
public sealed class SqliteStaticGameIndex(string databasePath, string? dataFingerprint)
{
    private const int SchemaVersion = 1;
    private const int SqliteOk = 0;
    private const int SqliteRow = 100;
    private const int SqliteDone = 101;
    private const int SqliteOpenReadOnly = 0x00000001;
    private const int SqliteOpenReadWrite = 0x00000002;
    private const int SqliteOpenCreate = 0x00000004;
    private const int SqliteOpenFullMutex = 0x00010000;
    private const int SqliteTransient = -1;
    private const int MaximumOutputs = 100_000;
    private const int MaximumRecipes = 1_000_000;
    public bool IsEnabled => OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(databasePath)
        && !string.IsNullOrWhiteSpace(dataFingerprint) && dataFingerprint.Length <= 512;

    private static readonly string[] RebuildableTables =
    [
        "DROP TABLE IF EXISTS recipe_outputs;",
        "DROP TABLE IF EXISTS static_index_metadata;",
        "CREATE TABLE static_index_metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;",
        "CREATE TABLE recipe_outputs (item_id INTEGER PRIMARY KEY, recipe_count INTEGER NOT NULL CHECK(recipe_count > 0)) WITHOUT ROWID;",
        $"PRAGMA user_version={SchemaVersion};"
    ];

    public bool TryLoadRecipeOutputs(out RecipeOutputIndex? index, out string status)
    {
        index = null;
        status = "staticIndex.unavailable";
        if (!IsEnabled || !File.Exists(databasePath))
            return false;

        try
        {
            using var database = Open(databasePath, SqliteOpenReadOnly | SqliteOpenFullMutex);
            Execute(database, "BEGIN;");
            if (ScalarInt(database, "PRAGMA user_version;") != SchemaVersion)
            {
                status = "staticIndex.schemaMismatch";
                return false;
            }
            if (!string.Equals(ReadFingerprint(database), dataFingerprint, StringComparison.Ordinal))
            {
                status = "staticIndex.dataChanged";
                return false;
            }

            var counts = new List<KeyValuePair<uint, int>>();
            using (var statement = Prepare(database, "SELECT item_id, recipe_count FROM recipe_outputs ORDER BY item_id;"))
            {
                while (true)
                {
                    var result = Sqlite.sqlite3_step(statement);
                    if (result == SqliteDone)
                        break;
                    Check(database, result, SqliteRow);
                    var itemId = Sqlite.sqlite3_column_int64(statement, 0);
                    var count = Sqlite.sqlite3_column_int64(statement, 1);
                    if (counts.Count >= MaximumOutputs)
                    {
                        status = "staticIndex.invalidSize";
                        return false;
                    }
                    if (itemId is <= 0 or > uint.MaxValue || count is <= 0 or > MaximumRecipes)
                    {
                        status = "staticIndex.invalidRow";
                        return false;
                    }
                    counts.Add(new((uint)itemId, (int)count));
                }
            }
            index = RecipeOutputIndex.FromCounts(counts);
            status = "staticIndex.loaded";
            return true;
        }
        catch (Exception ex) when (IsLocalIndexFailure(ex))
        {
            status = "staticIndex.readFailed";
            return false;
        }
    }

    /// <summary>仅查询一个产物的关联配方数，避免为单次右键检索把整张索引复制到托管堆。</summary>
    public bool TryGetRecipeOutputCount(uint itemId, out int recipeCount, out string status,
        CancellationToken cancellationToken = default)
    {
        recipeCount = 0;
        if (!TryGetRecipeOutputCounts([itemId], cancellationToken, out var counts, out status))
            return false;
        recipeCount = counts.GetValueOrDefault(itemId);
        return true;
    }

    /// <summary>单次连接和指纹快照读取一批产物，避免为每个列表按钮反复打开同一个数据库。</summary>
    public bool TryGetRecipeOutputCounts(IReadOnlyCollection<uint> itemIds, CancellationToken cancellationToken,
        out IReadOnlyDictionary<uint, int> recipeCounts, out string status)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        recipeCounts = new Dictionary<uint, int>();
        status = "staticIndex.unavailable";
        if (!IsEnabled || itemIds.Count == 0 || itemIds.Count > 256 || itemIds.Any(id => id == 0)
            || !File.Exists(databasePath))
            return false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var database = Open(databasePath, SqliteOpenReadOnly | SqliteOpenFullMutex);
            Execute(database, "BEGIN;");
            if (ScalarInt(database, "PRAGMA user_version;") != SchemaVersion)
            {
                status = "staticIndex.schemaMismatch";
                return false;
            }
            if (!string.Equals(ReadFingerprint(database), dataFingerprint, StringComparison.Ordinal))
            {
                status = "staticIndex.dataChanged";
                return false;
            }

            var counts = new Dictionary<uint, int>(itemIds.Count);
            using var statement = Prepare(database, "SELECT recipe_count FROM recipe_outputs WHERE item_id=?1 LIMIT 1;");
            foreach (var itemId in itemIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Check(database, Sqlite.sqlite3_bind_int64(statement, 1, itemId));
                var result = Sqlite.sqlite3_step(statement);
                if (result == SqliteDone)
                    counts[itemId] = 0;
                else
                {
                    Check(database, result, SqliteRow);
                    var count = Sqlite.sqlite3_column_int64(statement, 0);
                    if (count is <= 0 or > MaximumRecipes)
                    {
                        status = "staticIndex.invalidRow";
                        return false;
                    }
                    counts[itemId] = (int)count;
                }
                Check(database, Sqlite.sqlite3_reset(statement));
                Check(database, Sqlite.sqlite3_clear_bindings(statement));
            }
            cancellationToken.ThrowIfCancellationRequested();
            recipeCounts = counts;
            status = "staticIndex.loaded";
            return true;
        }
        catch (Exception ex) when (IsLocalIndexFailure(ex))
        {
            status = "staticIndex.readFailed";
            return false;
        }
    }

    public bool TryStoreRecipeOutputs(IEnumerable<uint> outputItemIds, CancellationToken cancellationToken,
        out int distinctOutputs, out string status)
    {
        ArgumentNullException.ThrowIfNull(outputItemIds);
        distinctOutputs = 0;
        status = "staticIndex.writeFailed";
        if (!IsEnabled)
        {
            status = "staticIndex.unavailable";
            return false;
        }

        string? temporaryPath = null;
        try
        {
            var counts = new Dictionary<uint, int>();
            var rows = 0;
            foreach (var itemId in outputItemIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++rows > MaximumRecipes)
                    throw new InvalidDataException("staticIndex.invalidSize");
                if (itemId != 0)
                    counts[itemId] = checked(counts.GetValueOrDefault(itemId) + 1);
                if (counts.Count > MaximumOutputs)
                    throw new InvalidDataException("staticIndex.invalidSize");
            }

            var directory = Path.GetDirectoryName(databasePath);
            if (string.IsNullOrEmpty(directory))
            {
                status = "staticIndex.invalidPath";
                return false;
            }
            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(directory, "game-index-" + Guid.NewGuid().ToString("N") + ".tmp");
            ReplaceRows(temporaryPath, counts, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            // 所有连接关闭后才原子发布。取消、损坏或锁冲突都不会先删除当前可用索引。
            if (File.Exists(databasePath))
                File.Replace(temporaryPath, databasePath, null);
            else
                File.Move(temporaryPath, databasePath);
            distinctOutputs = counts.Count;
            status = "staticIndex.saved";
            return true;
        }
        catch (Exception ex) when (IsLocalIndexFailure(ex))
        {
            status = "staticIndex.writeFailed";
            return false;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                TryDeleteTemporary(temporaryPath);
                TryDeleteTemporary(temporaryPath + "-journal");
            }
        }
    }

    private void ReplaceRows(string temporaryPath, Dictionary<uint, int> counts, CancellationToken cancellationToken)
    {
        using var database = Open(temporaryPath, SqliteOpenReadWrite | SqliteOpenCreate | SqliteOpenFullMutex);
        Execute(database, "PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; PRAGMA temp_store=MEMORY; PRAGMA cache_size=-256;");
        Execute(database, "BEGIN IMMEDIATE;");
        try
        {
            foreach (var sql in RebuildableTables)
                Execute(database, sql);
            using (var statement = Prepare(database, "INSERT INTO recipe_outputs(item_id, recipe_count) VALUES(?1, ?2);"))
            {
                foreach (var (itemId, count) in counts)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Check(database, Sqlite.sqlite3_bind_int64(statement, 1, itemId));
                    Check(database, Sqlite.sqlite3_bind_int64(statement, 2, count));
                    Check(database, Sqlite.sqlite3_step(statement), SqliteDone);
                    Check(database, Sqlite.sqlite3_reset(statement));
                    Check(database, Sqlite.sqlite3_clear_bindings(statement));
                }
            }

            using (var statement = Prepare(database,
                       "INSERT INTO static_index_metadata(key, value) VALUES('fingerprint', ?1) " +
                       "ON CONFLICT(key) DO UPDATE SET value=excluded.value;"))
            {
                Check(database, Sqlite.sqlite3_bind_text(statement, 1, dataFingerprint ?? "", -1, new IntPtr(SqliteTransient)));
                Check(database, Sqlite.sqlite3_step(statement), SqliteDone);
            }
            cancellationToken.ThrowIfCancellationRequested();
            Execute(database, "COMMIT;");
        }
        catch
        {
            TryRollback(database);
            throw;
        }
    }

    private static void TryDeleteTemporary(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (IsLocalIndexFailure(ex)) { }
    }

    private static string? ReadFingerprint(DatabaseHandle database)
    {
        using var statement = Prepare(database, "SELECT value FROM static_index_metadata WHERE key='fingerprint';");
        var result = Sqlite.sqlite3_step(statement);
        if (result == SqliteDone)
            return null;
        Check(database, result, SqliteRow);
        var pointer = Sqlite.sqlite3_column_text(statement, 0);
        var length = Sqlite.sqlite3_column_bytes(statement, 0);
        return pointer == IntPtr.Zero || length is <= 0 or > 512 ? null : Marshal.PtrToStringUTF8(pointer, length);
    }

    private static int ScalarInt(DatabaseHandle database, string sql)
    {
        using var statement = Prepare(database, sql);
        var result = Sqlite.sqlite3_step(statement);
        Check(database, result, SqliteRow);
        return checked((int)Sqlite.sqlite3_column_int64(statement, 0));
    }

    private static void Execute(DatabaseHandle database, string sql)
    {
        var result = Sqlite.sqlite3_exec(database, sql, IntPtr.Zero, IntPtr.Zero, out var error);
        if (result == SqliteOk)
            return;
        try
        {
            var message = error == IntPtr.Zero ? ErrorMessage(database) : Marshal.PtrToStringUTF8(error) ?? "sqlite.error";
            throw new SqliteException(result, message);
        }
        finally
        {
            if (error != IntPtr.Zero)
                Sqlite.sqlite3_free(error);
        }
    }

    private static StatementHandle Prepare(DatabaseHandle database, string sql)
    {
        var result = Sqlite.sqlite3_prepare_v2(database, sql, -1, out var rawStatement, IntPtr.Zero);
        if (result != SqliteOk)
        {
            // 先读取 prepare 的原始错误，再由同一释放路径清理可能返回的句柄。
            using var failedStatement = new StatementHandle(rawStatement);
            throw new SqliteException(result, ErrorMessage(database));
        }
        if (rawStatement == IntPtr.Zero)
            throw new SqliteException(result, "sqlite.emptyStatement");
        return new(rawStatement);
    }

    private static DatabaseHandle Open(string path, int flags)
    {
        var result = Sqlite.sqlite3_open_v2(path, out var rawDatabase, flags, IntPtr.Zero);
        var database = new DatabaseHandle(rawDatabase);
        try
        {
            if (result != SqliteOk)
                throw new SqliteException(result, rawDatabase == IntPtr.Zero ? "sqlite.openFailed" : ErrorMessage(database));
            Check(database, Sqlite.sqlite3_busy_timeout(database, 100));
            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    private static void Check(DatabaseHandle database, int result, int expected = SqliteOk)
    {
        if (result != expected)
            throw new SqliteException(result, ErrorMessage(database));
    }

    private static string ErrorMessage(DatabaseHandle database)
        => Marshal.PtrToStringUTF8(Sqlite.sqlite3_errmsg(database)) ?? "sqlite.error";

    private static void TryRollback(DatabaseHandle database)
    {
        try
        {
            Execute(database, "ROLLBACK;");
        }
        catch (Exception ex) when (IsLocalIndexFailure(ex)) { }
    }

    private static bool IsLocalIndexFailure(Exception exception)
        => exception is SqliteException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
            or IOException or InvalidDataException or OverflowException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or SecurityException;

    private sealed class SqliteException(int resultCode, string message) : Exception(message)
    {
        public int ResultCode { get; } = resultCode;
    }

    private sealed class DatabaseHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public DatabaseHandle(IntPtr value) : base(true) => SetHandle(value);
        protected override bool ReleaseHandle() => Sqlite.sqlite3_close_v2(handle) == SqliteOk;
    }

    private sealed class StatementHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public StatementHandle(IntPtr value) : base(true) => SetHandle(value);
        // step/reset 在调用点检查；finalize 也可能返回上次执行错误，不能在释放时覆盖它或重试。
        protected override bool ReleaseHandle() => Sqlite.sqlite3_finalize(handle) == SqliteOk;
    }

    [SuppressUnmanagedCodeSecurity]
    private static class Sqlite
    {
        private const string Library = "winsqlite3.dll";

        [DllImport(Library, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        internal static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
            out IntPtr database, int flags, IntPtr vfs);

        [DllImport(Library, EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_close_v2(IntPtr database);

        [DllImport(Library, EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        internal static extern int sqlite3_exec(DatabaseHandle database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
            IntPtr callback, IntPtr argument, out IntPtr errorMessage);

        [DllImport(Library, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        internal static extern int sqlite3_prepare_v2(DatabaseHandle database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
            int byteCount, out IntPtr statement, IntPtr tail);

        [DllImport(Library, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_step(StatementHandle statement);

        [DllImport(Library, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_finalize(IntPtr statement);

        [DllImport(Library, EntryPoint = "sqlite3_reset", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_reset(StatementHandle statement);

        [DllImport(Library, EntryPoint = "sqlite3_clear_bindings", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_clear_bindings(StatementHandle statement);

        [DllImport(Library, EntryPoint = "sqlite3_bind_int64", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_bind_int64(StatementHandle statement, int index, long value);

        [DllImport(Library, EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        internal static extern int sqlite3_bind_text(StatementHandle statement, int index,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int byteCount, IntPtr destructor);

        [DllImport(Library, EntryPoint = "sqlite3_column_int64", CallingConvention = CallingConvention.Cdecl)]
        internal static extern long sqlite3_column_int64(StatementHandle statement, int index);

        [DllImport(Library, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr sqlite3_column_text(StatementHandle statement, int index);

        [DllImport(Library, EntryPoint = "sqlite3_column_bytes", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_column_bytes(StatementHandle statement, int index);

        [DllImport(Library, EntryPoint = "sqlite3_errmsg", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr sqlite3_errmsg(DatabaseHandle database);

        [DllImport(Library, EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int sqlite3_busy_timeout(DatabaseHandle database, int milliseconds);

        [DllImport(Library, EntryPoint = "sqlite3_free", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void sqlite3_free(IntPtr pointer);
    }
}
