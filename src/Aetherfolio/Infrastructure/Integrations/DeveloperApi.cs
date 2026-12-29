using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Aetherfolio.Infrastructure;

/// <summary>
/// 默认关闭的本机开发探针。网络线程只处理已脱敏的不可变快照和刷新标志，不能访问游戏服务。
/// </summary>
public sealed class DeveloperApi : IDisposable
{
    private const int DefaultPort = 39218;
    private const int MaxConfigurationBytes = 4096;
    private const int MaxSnapshotBytes = 256 * 1024;
    private const int MaxMcpRequestBytes = 64 * 1024;
    private const int MaxMcpResponseBytes = 256 * 1024;
    private const int MaxMcpRecipes = 50_000;
    private const int MaxMcpRecipeIngredients = 500_000;
    private const int MaxHeaderCharacters = 8192;
    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromSeconds(5);
    private sealed record PublishedSnapshot(string Json, DateTimeOffset PublishedAt, long Timestamp);
    private sealed record PublishedMcpModel(DeveloperMcpReadModel Model, long Timestamp);
    private readonly HttpListener listener;
    private readonly Action<string, string> trace;
    private readonly string token;
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource stopping = new();
    private readonly CancellationToken stopToken;
    private readonly Channel<HttpListenerContext> pending = Channel.CreateBounded<HttpListenerContext>(
        new BoundedChannelOptions(8) { SingleWriter = true, SingleReader = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly Task lifetime;
    private PublishedSnapshot? snapshot;
    private PublishedMcpModel? mcpModel;
    private IReadOnlyList<DeveloperMcpItem>? mcpItemsSource;
    private IReadOnlyList<DeveloperMcpItem> frozenMcpItems = [];
    private IReadOnlyList<DeveloperMcpHolding>? mcpHoldingsSource;
    private IReadOnlyList<DeveloperMcpHolding> frozenMcpHoldings = [];
    private IReadOnlyList<DeveloperMcpRecipe>? mcpRecipesSource;
    private IReadOnlyList<DeveloperMcpRecipe> frozenMcpRecipes = [];
    private int refreshRequested;
    private int disposed;

    public Guid InstanceId { get; } = Guid.NewGuid();
    public int Port
    {
        get;
    }

    private DeveloperApi(HttpListener listener, int port, string token, Action<string, string> trace, TimeProvider clock)
    {
        this.listener = listener;
        this.trace = trace;
        this.token = token;
        this.clock = clock;
        Port = port;
        stopToken = stopping.Token;
        // 固定两个消费者与八个待处理请求；网络流量不能无限创建后台任务。
        lifetime = Task.WhenAll(Task.Run(AcceptAsync), Task.Run(ConsumeAsync), Task.Run(ConsumeAsync));
    }

    /// <summary>没有显式 enabled=true 或非开发插件时不绑定、不创建配置/令牌；失败仅记录异常类型。</summary>
    public static DeveloperApi? TryStart(bool isDev, string configDirectory, Action<string, string> trace)
        => TryStart(isDev, configDirectory, trace, TimeProvider.System);

    // 仅供独立生产源链接测试推进时钟，不提供HTTP/用户可调的保鲜时间。
    internal static DeveloperApi? TryStart(bool isDev, string configDirectory, Action<string, string> trace, TimeProvider clock)
    {
        if (!isDev)
            return null;
        HttpListener? listener = null;
        try
        {
            var optionsPath = Path.Combine(configDirectory, "developer-api.json");
            if (!File.Exists(optionsPath))
                return null;
            using var input = new FileStream(optionsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > MaxConfigurationBytes)
                throw new InvalidDataException();
            using var options = JsonDocument.Parse(input, new JsonDocumentOptions { MaxDepth = 4 });
            if (options.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in options.RootElement.EnumerateObject())
                if (!names.Add(property.Name) || property.Name is not ("enabled" or "port"))
                    throw new JsonException();
            if (!options.RootElement.TryGetProperty("enabled", out var enabled) || !enabled.GetBoolean())
                return null;
            var port = options.RootElement.TryGetProperty("port", out var configuredPort) ? configuredPort.GetInt32() : DefaultPort;
            if (port is < 1024 or > 65535)
                throw new InvalidDataException("Invalid developer API port.");

            listener = new HttpListener { IgnoreWriteExceptions = false };
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            if (OperatingSystem.IsWindows())
            {
                // HTTP.sys 负责尚未进入托管队列的慢请求头和空闲连接。
                listener.TimeoutManager.HeaderWait = TimeSpan.FromSeconds(5);
                listener.TimeoutManager.IdleConnection = TimeSpan.FromSeconds(5);
                listener.TimeoutManager.RequestQueue = TimeSpan.FromSeconds(5);
                listener.TimeoutManager.EntityBody = TimeSpan.FromSeconds(3);
                listener.TimeoutManager.DrainEntityBody = TimeSpan.FromSeconds(1);
            }
            // Windows URL ACL 不可用或端口冲突时安全降级；绝不自动提权或修改 ACL。
            listener.Start();
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            WriteToken(configDirectory, token);
            var api = new DeveloperApi(listener, port, token, trace, clock);
            SafeTrace(trace, "Info", $"DeveloperApi listening on 127.0.0.1:{port}; instance {api.InstanceId:N}");
            return api;
        }
        catch (Exception ex)
        {
            try
            {
                listener?.Close();
            }
            catch (Exception) { }
            SafeTrace(trace, "Warning", $"DeveloperApi disabled ({ex.GetType().Name})");
            return null;
        }
    }

    private static void WriteToken(string directory, string token)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".dev-api.{Guid.NewGuid():N}.tmp");
        try
        {
            var fileOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
                fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var output = new FileStream(temporary, fileOptions))
            {
                var bytes = Encoding.UTF8.GetBytes(token);
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, Path.Combine(directory, "dev-api.token"), overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception) { }
        }
    }

    /// <summary>仅由 Framework 发布预先脱敏的 JSON object；无效/过大输入保留上一个快照。</summary>
    public void PublishSnapshot(string json)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        try
        {
            if (string.IsNullOrEmpty(json) || json.Length > MaxSnapshotBytes || Encoding.UTF8.GetByteCount(json) > MaxSnapshotBytes)
                throw new InvalidDataException();
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException();
            // JSON与采样时间作为单一不可变对象发布，避免读到新正文配旧时间的竞争。
            Volatile.Write(ref snapshot, new PublishedSnapshot(json, clock.GetUtcNow(), clock.GetTimestamp()));
        }
        catch (Exception ex)
        {
            SafeTrace(trace, "Warning", $"DeveloperApi snapshot rejected ({ex.GetType().Name})");
        }
    }

    /// <summary>Publishes a bounded immutable projection prepared by Framework for read-only MCP tools.</summary>
    internal void PublishMcpModel(DeveloperMcpReadModel model)
    {
        if (Volatile.Read(ref disposed) != 0)
            return;
        ArgumentNullException.ThrowIfNull(model);
        if (model.Items.Count > 100_000 || model.Inventory.Holdings.Count > 10_000
            || model.RecipeCatalog.Recipes.Count > MaxMcpRecipes
            || model.RecipeCatalog.Recipes.Sum(recipe => (long)recipe.Ingredients.Count) > MaxMcpRecipeIngredients)
        {
            SafeTrace(trace, "Warning", "DeveloperApi MCP model rejected (limit exceeded)");
            return;
        }
        if (!ReferenceEquals(mcpItemsSource, model.Items))
        {
            mcpItemsSource = model.Items;
            frozenMcpItems = Array.AsReadOnly(model.Items.ToArray());
        }
        if (!ReferenceEquals(mcpHoldingsSource, model.Inventory.Holdings))
        {
            mcpHoldingsSource = model.Inventory.Holdings;
            frozenMcpHoldings = Array.AsReadOnly(model.Inventory.Holdings.ToArray());
        }
        if (!ReferenceEquals(mcpRecipesSource, model.RecipeCatalog.Recipes))
        {
            mcpRecipesSource = model.RecipeCatalog.Recipes;
            frozenMcpRecipes = Array.AsReadOnly(model.RecipeCatalog.Recipes
                .Select(recipe => recipe with
                {
                    Ingredients = Array.AsReadOnly(recipe.Ingredients.ToArray())
                })
                .ToArray());
        }
        var frozen = model with
        {
            Items = frozenMcpItems,
            Inventory = model.Inventory with
            {
                Holdings = frozenMcpHoldings
            },
            RecipeCatalog = model.RecipeCatalog with
            {
                Recipes = frozenMcpRecipes
            }
        };
        Volatile.Write(ref mcpModel, new(frozen, clock.GetTimestamp()));
    }

    /// <summary>Immediately discards character-scoped MCP data during logout or owner transitions.</summary>
    internal void ClearMcpModel() => Volatile.Write(ref mcpModel, null);

    /// <summary>Framework 消费一个合并请求；HTTP 接受不代表刷新完成。</summary>
    public bool TakeRefreshRequest()
        => Volatile.Read(ref disposed) == 0 && Interlocked.Exchange(ref refreshRequested, 0) != 0;

    private async Task AcceptAsync()
    {
        try
        {
            while (!stopToken.IsCancellationRequested)
            {
                var context = await listener.GetContextAsync().ConfigureAwait(false);
                if (!pending.Writer.TryWrite(context))
                    CloseBusy(context);
            }
        }
        catch (Exception ex)
        {
            if (!stopToken.IsCancellationRequested)
                SafeTrace(trace, "Warning", $"DeveloperApi accept stopped ({ex.GetType().Name})");
        }
        finally
        {
            pending.Writer.TryComplete();
        }
    }

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (var context in pending.Reader.ReadAllAsync(stopToken).ConfigureAwait(false))
                await HandleAsync(context).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!stopToken.IsCancellationRequested)
                SafeTrace(trace, "Warning", $"DeveloperApi worker stopped ({ex.GetType().Name})");
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var request = context.Request;
            if (request.RemoteEndPoint is null || !IPAddress.IsLoopback(request.RemoteEndPoint.Address))
            {
                await ReplyAsync(context, 403, "{\"error\":\"loopback_required\"}", deadline.Token).ConfigureAwait(false);
                return;
            }
            var headerCharacters = 0;
            foreach (var key in request.Headers.AllKeys)
            {
                headerCharacters += (key?.Length ?? 0) + (request.Headers[key!]?.Length ?? 0);
                if (headerCharacters > MaxHeaderCharacters)
                {
                    await ReplyAsync(context, 431, "{\"error\":\"headers_too_large\"}", deadline.Token).ConfigureAwait(false);
                    return;
                }
            }
            var authorization = request.Headers["Authorization"];
            if (!HasToken(authorization))
            {
                context.Response.Headers["WWW-Authenticate"] = "Bearer";
                await ReplyAsync(context, 401, "{\"error\":\"unauthorized\"}", deadline.Token).ConfigureAwait(false);
                return;
            }
            var path = request.RawUrl ?? "";
            if (path.Length > 256)
            {
                await ReplyAsync(context, 414, "{\"error\":\"uri_too_long\"}", deadline.Token).ConfigureAwait(false);
                return;
            }
            var requiredMethod = path switch
            {
                "/health" or "/snapshot" => "GET",
                "/refresh" or "/mcp" => "POST",
                _ => null
            };
            if (requiredMethod is null)
            {
                await ReplyAsync(context, 404, "{\"error\":\"not_found\"}", deadline.Token).ConfigureAwait(false);
                return;
            }
            if (request.HttpMethod != requiredMethod)
            {
                context.Response.Headers["Allow"] = requiredMethod;
                await ReplyAsync(context, 405, "{\"error\":\"method_not_allowed\"}", deadline.Token).ConfigureAwait(false);
                return;
            }
            if (request.Headers["Transfer-Encoding"] is not null
                || path == "/mcp" && (request.ContentLength64 is <= 0 or > MaxMcpRequestBytes)
                || path != "/mcp" && request.ContentLength64 > 0)
            {
                await ReplyAsync(context, 413, "{\"error\":\"body_not_supported\"}", deadline.Token).ConfigureAwait(false);
                return;
            }
            if (path == "/mcp")
            {
                if (!string.Equals(request.ContentType, "application/json", StringComparison.OrdinalIgnoreCase)
                    && !(request.ContentType?.StartsWith("application/json;", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    await ReplyAsync(context, 415, "{\"error\":\"application_json_required\"}", deadline.Token).ConfigureAwait(false);
                    return;
                }
                var accepted = request.AcceptTypes ?? [];
                if (!accepted.Any(x => x.Equals("application/json", StringComparison.OrdinalIgnoreCase))
                    || !accepted.Any(x => x.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase)))
                {
                    await ReplyAsync(context, 406, "{\"error\":\"mcp_accept_required\"}", deadline.Token).ConfigureAwait(false);
                    return;
                }
                if (request.Headers["Origin"] is { } origin && !IsAllowedMcpOrigin(origin))
                {
                    await ReplyAsync(context, 403, "{\"error\":\"origin_not_allowed\"}", deadline.Token).ConfigureAwait(false);
                    return;
                }
                await HandleMcpAsync(context, deadline.Token).ConfigureAwait(false);
                return;
            }
            switch (path)
            {
                case "/health":
                    var sampled = Volatile.Read(ref snapshot);
                    var sampleAge = sampled is null ? (TimeSpan?)null : clock.GetElapsedTime(sampled.Timestamp);
                    var sampleStale = sampleAge > SnapshotLifetime;
                    await ReplyAsync(context, 200, JsonSerializer.Serialize(new
                    {
                        status = "ok",
                        instanceId = InstanceId,
                        snapshotAvailable = sampled is not null && !sampleStale,
                        snapshotState = sampled is null ? "unavailable" : sampleStale ? "stale" : "ready",
                        snapshotPublishedAt = sampled?.PublishedAt,
                        snapshotAgeMs = sampleAge is null ? (double?)null : Math.Max(0, sampleAge.Value.TotalMilliseconds),
                    }), deadline.Token).ConfigureAwait(false);
                    break;
                case "/snapshot":
                    var current = Volatile.Read(ref snapshot);
                    if (current is not null)
                        context.Response.Headers["X-Aetherfolio-Snapshot-At"] = current.PublishedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
                    var stale = current is not null && clock.GetElapsedTime(current.Timestamp) > SnapshotLifetime;
                    await ReplyAsync(context, current is null || stale ? 503 : 200,
                        current is null ? "{\"error\":\"snapshot_unavailable\"}" : stale ? "{\"error\":\"snapshot_stale\"}" : current.Json,
                        deadline.Token).ConfigureAwait(false);
                    break;
                case "/refresh":
                    Interlocked.Exchange(ref refreshRequested, 1);
                    await ReplyAsync(context, 202, JsonSerializer.Serialize(new
                    {
                        status = "queued",
                        instanceId = InstanceId
                    }), deadline.Token).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            if (!stopToken.IsCancellationRequested && ex is not OperationCanceledException)
            {
                SafeTrace(trace, "Warning", $"DeveloperApi request failed ({ex.GetType().Name})");
                try
                {
                    await ReplyAsync(context, 500, JsonSerializer.Serialize(new
                    {
                        error = ex.GetType().Name
                    }), deadline.Token).ConfigureAwait(false);
                }
                catch (Exception) { }
            }
        }
        finally
        {
            try
            {
                context.Response.Close();
            }
            catch (Exception) { }
        }
    }

    private async Task HandleMcpAsync(HttpListenerContext context, CancellationToken cancellation)
    {
        var body = new byte[checked((int)context.Request.ContentLength64)];
        var read = 0;
        while (read < body.Length)
        {
            var count = await context.Request.InputStream.ReadAsync(body.AsMemory(read), cancellation).ConfigureAwait(false);
            if (count == 0)
                break;
            read += count;
        }
        if (read != body.Length)
        {
            await ReplyAsync(context, 200, JsonRpcError(null, -32600, "Invalid Request"), cancellation).ConfigureAwait(false);
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !DeveloperMcpTools.HasOnlyProperties(root, "jsonrpc", "id", "method", "params")
                || !root.TryGetProperty("jsonrpc", out var version)
                || version.ValueKind != JsonValueKind.String
                || version.GetString() != "2.0"
                || !root.TryGetProperty("method", out var method)
                || method.ValueKind != JsonValueKind.String
                || DeveloperMcpTools.HasDuplicateProperties(root))
            {
                await ReplyAsync(context, 200, JsonRpcError(null, -32600, "Invalid Request"), cancellation).ConfigureAwait(false);
                return;
            }

            var methodName = method.GetString()!;
            if (methodName != "initialize"
                && !string.Equals(context.Request.Headers["MCP-Protocol-Version"], DeveloperMcpTools.ProtocolVersion, StringComparison.Ordinal))
            {
                await ReplyAsync(context, 400, "{\"error\":\"protocol_version_required\"}", cancellation).ConfigureAwait(false);
                return;
            }
            if (!root.TryGetProperty("id", out var id))
            {
                if (methodName.StartsWith("notifications/", StringComparison.Ordinal))
                    await ReplyAsync(context, 202, "", cancellation).ConfigureAwait(false);
                else
                    await ReplyAsync(context, 200, JsonRpcError(null, -32600, "Invalid Request"), cancellation).ConfigureAwait(false);
                return;
            }
            if (id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Null))
            {
                await ReplyAsync(context, 200, JsonRpcError(null, -32600, "Invalid Request"), cancellation).ConfigureAwait(false);
                return;
            }

            var response = methodName switch
            {
                "initialize" => HandleMcpInitialize(id, root),
                "ping" => JsonRpcResult(id, new { }),
                "tools/list" => JsonRpcResult(id, DeveloperMcpTools.List()),
                "tools/call" => HandleMcpToolCall(id, root),
                _ => JsonRpcError(id, -32601, "Method not found")
            };
            if (methodName != "initialize")
                context.Response.Headers["MCP-Protocol-Version"] = DeveloperMcpTools.ProtocolVersion;
            await ReplyAsync(context, 200, response, cancellation).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            await ReplyAsync(context, 200, JsonRpcError(null, -32700, "Parse error"), cancellation).ConfigureAwait(false);
        }
    }

    private bool IsAllowedMcpOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || uri.Port != Port
            || uri.UserInfo.Length != 0
            || uri.AbsolutePath != "/"
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0)
            return false;

        return string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static string HandleMcpInitialize(JsonElement id, JsonElement root)
    {
        if (!root.TryGetProperty("params", out var parameters)
            || !DeveloperMcpTools.HasOnlyProperties(parameters, "protocolVersion", "capabilities", "clientInfo")
            || !parameters.TryGetProperty("protocolVersion", out var requestedVersion)
            || requestedVersion.ValueKind != JsonValueKind.String
            || !parameters.TryGetProperty("capabilities", out var clientCapabilities)
            || clientCapabilities.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("clientInfo", out var clientInfo)
            || clientInfo.ValueKind != JsonValueKind.Object
            || !clientInfo.TryGetProperty("name", out var clientName)
            || clientName.ValueKind != JsonValueKind.String
            || !clientInfo.TryGetProperty("version", out var clientVersion)
            || clientVersion.ValueKind != JsonValueKind.String)
            return JsonRpcError(id, -32602, "Invalid params");

        return JsonRpcResult(id, new
        {
            protocolVersion = DeveloperMcpTools.ProtocolVersion,
            capabilities = new
            {
                tools = new
                {
                    listChanged = false
                }
            },
            serverInfo = new
            {
                name = "aetherfolio",
                version = typeof(DeveloperApi).Assembly.GetName().Version?.ToString() ?? "0.0.0"
            }
        });
    }

    private string HandleMcpToolCall(JsonElement id, JsonElement root)
    {
        if (!root.TryGetProperty("params", out var parameters)
            || parameters.ValueKind != JsonValueKind.Object
            || !parameters.TryGetProperty("name", out var name)
            || name.ValueKind != JsonValueKind.String
            || !DeveloperMcpTools.HasOnlyProperties(parameters, "name", "arguments"))
            return JsonRpcError(id, -32602, "Invalid params");

        using var emptyArguments = JsonDocument.Parse("{}");
        var arguments = parameters.TryGetProperty("arguments", out var suppliedArguments)
            ? suppliedArguments
            : emptyArguments.RootElement;
        if (arguments.ValueKind != JsonValueKind.Object || DeveloperMcpTools.HasDuplicateProperties(arguments))
            return JsonRpcError(id, -32602, "Invalid params");
        var published = Volatile.Read(ref mcpModel);
        var toolName = name.GetString()!;
        if (toolName == "list_inventory"
            && (published is null || clock.GetElapsedTime(published.Timestamp) > SnapshotLifetime))
            return JsonRpcResult(id, DeveloperMcpTools.ToolError(published is null ? "inventory_unavailable" : "inventory_snapshot_stale"));
        if (toolName == "list_recipes"
            && (published is null || clock.GetElapsedTime(published.Timestamp) > SnapshotLifetime))
            return JsonRpcResult(id, DeveloperMcpTools.ToolError(published is null ? "recipe_catalog_unavailable" : "recipe_snapshot_stale"));

        var result = DeveloperMcpTools.Call(toolName, arguments, published?.Model);
        var serialized = DeveloperMcpTools.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            result
        });
        return Encoding.UTF8.GetByteCount(serialized) <= MaxMcpResponseBytes
            ? serialized
            : JsonRpcResult(id, DeveloperMcpTools.ToolError("response_too_large"));
    }

    private static string JsonRpcResult(JsonElement id, object result)
        => DeveloperMcpTools.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            result
        });

    private static string JsonRpcError(JsonElement? id, int code, string message)
        => DeveloperMcpTools.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            error = new
            {
                code,
                message
            }
        });

    private bool HasToken(string? authorization)
    {
        if (authorization is null || authorization.Length != token.Length + 7
            || !authorization.AsSpan(0, 7).Equals("Bearer ", StringComparison.OrdinalIgnoreCase))
            return false;
        Span<byte> actual = stackalloc byte[64];
        Span<byte> expected = stackalloc byte[64];
        Encoding.ASCII.GetBytes(authorization.AsSpan(7), actual);
        Encoding.ASCII.GetBytes(token, expected);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private async Task ReplyAsync(HttpListenerContext context, int status, string json, CancellationToken cancellation)
    {
        var response = context.Response;
        response.StatusCode = status;
        response.KeepAlive = false;
        response.ContentType = "application/json; charset=utf-8";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Aetherfolio-Instance"] = InstanceId.ToString("N");
        var bytes = Encoding.UTF8.GetBytes(json);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, cancellation).ConfigureAwait(false);
    }

    private static void CloseBusy(HttpListenerContext context)
    {
        try
        {
            context.Response.StatusCode = 503;
            context.Response.KeepAlive = false;
            context.Response.ContentLength64 = 0;
            context.Response.Close();
        }
        catch (Exception) { }
    }

    private static void SafeTrace(Action<string, string>? trace, string level, string message)
    {
        try
        {
            trace?.Invoke(level, message);
        }
        catch (Exception) { }
    }

    /// <summary>关闭 listener 并取消后台任务；不在 Framework 等待网络任务结束。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        Interlocked.Exchange(ref refreshRequested, 0);
        Volatile.Write(ref snapshot, null);
        Volatile.Write(ref mcpModel, null);
        mcpItemsSource = null;
        frozenMcpItems = [];
        mcpHoldingsSource = null;
        frozenMcpHoldings = [];
        mcpRecipesSource = null;
        frozenMcpRecipes = [];
        try
        {
            stopping.Cancel();
        }
        catch (Exception) { }
        try
        {
            listener.Close();
        }
        catch (Exception) { }
        pending.Writer.TryComplete();
        while (pending.Reader.TryRead(out var context))
            try
            {
                context.Response.Abort();
            }
            catch (Exception) { }
        _ = lifetime.ContinueWith(task =>
        {
            _ = task.Exception;
            stopping.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
