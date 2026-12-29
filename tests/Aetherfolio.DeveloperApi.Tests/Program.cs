using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

using Aetherfolio.Infrastructure;

var tests = new (string Name, Func<Task> Run)[]
{
    ("absent configuration is disabled without creating a directory", AbsentConfiguration),
    ("missing enabled and enabled false never bind", ExplicitOptIn),
    ("non-development loading ignores enabled configuration", NonDevelopment),
    ("invalid configuration safely fails without private log data", InvalidConfiguration),
    ("all routes require fresh bearer authentication", Authentication),
    ("health identifies this instance and publishes no token", Health),
    ("route and method allowlist cannot execute arbitrary commands", Routes),
    ("MCP initialization and tool discovery use the negotiated protocol", McpProtocol),
    ("MCP tools read only the latest published projections", McpPublishedReads),
    ("MCP rejects invalid tool arguments without scheduling game work", McpInputValidation),
    ("snapshot is unavailable until Framework publishes immutable JSON", Snapshot),
    ("stalled Framework snapshots expire and recover only after publication", SnapshotExpiry),
    ("bad and oversized snapshots retain previous evidence", InvalidSnapshot),
    ("refresh is queued and coalesced until Framework consumes it", Refresh),
    ("request bodies and chunked transfer cannot enqueue refresh", RequestBodies),
    ("oversized request headers and URI are bounded", RequestBounds),
    ("concurrent requests stay bounded and do not lose refresh signal", ConcurrentRefresh),
    ("dispose releases port without waiting and restart rotates identity and token", Restart),
    ("occupied port fails safely without replacing active instance token", BindingFailure),
    ("throwing log sink cannot affect startup requests or shutdown", ThrowingLog),
};
var failed = 0;
foreach (var (name, run) in tests)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}");
    }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} passed.");
return failed == 0 ? 0 : 1;

static Task AbsentConfiguration()
{
    var directory = Path.Combine(Path.GetTempPath(), $"aetherfolio-api-absent-{Guid.NewGuid():N}");
    Check(DeveloperApi.TryStart(true, directory, (_, _) => { }) is null, "must stay disabled");
    Check(!Directory.Exists(directory), "disabled API must not create directory/token");
    return Task.CompletedTask;
}

static Task ExplicitOptIn()
{
    using var configuration = new Configuration();
    foreach (var json in new[] { $"{{\"port\":{configuration.Port}}}", $"{{\"enabled\":false,\"port\":{configuration.Port}}}" })
    {
        File.WriteAllText(configuration.OptionsPath, json);
        Check(DeveloperApi.TryStart(true, configuration.Directory, (_, _) => { }) is null, "explicit enabled true required");
        Check(!File.Exists(configuration.TokenPath), "disabled API must not write token");
        AssertPortFree(configuration.Port);
    }
    return Task.CompletedTask;
}

static Task NonDevelopment()
{
    using var configuration = new Configuration();
    configuration.Enable();
    Check(DeveloperApi.TryStart(false, configuration.Directory, (_, _) => throw new InvalidOperationException()) is null, "normal plugin cannot bind");
    Check(!File.Exists(configuration.TokenPath), "normal plugin cannot write token");
    AssertPortFree(configuration.Port);
    return Task.CompletedTask;
}

static Task InvalidConfiguration()
{
    using var configuration = new Configuration();
    List<string> messages = [];
    foreach (var json in new[]
    {
        "{private-character-name",
        "{\"enabled\":true,\"port\":1}",
        "{\"enabled\":true,\"port\":65536}",
        "{\"enabled\":true,\"host\":\"0.0.0.0\"}",
        "{\"enabled\":true,\"enabled\":false}",
        "{\"enabled\":\"true\"}",
        new string('x', 4097),
    })
    {
        File.WriteAllText(configuration.OptionsPath, json);
        Check(DeveloperApi.TryStart(true, configuration.Directory, (_, message) => messages.Add(message)) is null, "bad options must fail");
    }
    Check(messages.Count == 7 && messages.All(x => !x.Contains("private-character-name") && !x.Contains(configuration.Directory)), "logs only describe exception types");
    Check(!File.Exists(configuration.TokenPath), "bad options cannot write token");
    return Task.CompletedTask;
}

static async Task Authentication()
{
    using var fixture = new Fixture();
    using var anonymous = fixture.NewClient(null);
    foreach (var path in new[] { "/health", "/snapshot", "/refresh", "/mcp", "/unknown" })
    {
        using var request = new HttpRequestMessage(path is "/refresh" or "/mcp" ? HttpMethod.Post : HttpMethod.Get, path);
        using var response = await anonymous.SendAsync(request);
        Check(response.StatusCode == HttpStatusCode.Unauthorized, "anonymous endpoint access must fail");
        Check(response.Headers.WwwAuthenticate.Any(x => x.Scheme == "Bearer"), "401 must identify authentication scheme");
    }
    foreach (var invalid in new[] { "wrong", new string('0', 64), fixture.Token.ToLowerInvariant() })
    {
        if (invalid == fixture.Token)
            continue;
        using var bad = fixture.NewClient(invalid);
        using var response = await bad.GetAsync("/health");
        Check(response.StatusCode == HttpStatusCode.Unauthorized, "wrong token must fail");
    }
    Check(!fixture.Api.TakeRefreshRequest(), "unauthenticated requests cannot queue refresh");
}

static async Task Health()
{
    using var fixture = new Fixture();
    using var response = await fixture.Client.GetAsync("/health");
    var body = await response.Content.ReadAsStringAsync();
    using var json = JsonDocument.Parse(body);
    Check(response.StatusCode == HttpStatusCode.OK, "health should succeed");
    Check(json.RootElement.GetProperty("instanceId").GetGuid() == fixture.Api.InstanceId, "health instance must match");
    Check(!json.RootElement.GetProperty("snapshotAvailable").GetBoolean(), "initial snapshot is unavailable");
    Check(!body.Contains(fixture.Token), "health must not leak token");
    Check(response.Headers.CacheControl?.NoStore == true, "responses cannot be cached");
    Check(response.Headers.GetValues("X-Aetherfolio-Instance").Single() == fixture.Api.InstanceId.ToString("N"), "header identifies instance");
    Check(fixture.Token.Length == 64 && fixture.Token.All(Uri.IsHexDigit), "cryptographic token is 256 bits");
    Check(fixture.Logs.All(x => !x.Contains(fixture.Token)), "token must not appear in log");
}

static async Task Routes()
{
    using var fixture = new Fixture();
    foreach (var path in new[] { "/reload", "/command", "/health?command=reload", "/health/" })
    {
        using var response = await fixture.Client.GetAsync(path);
        Check(response.StatusCode == HttpStatusCode.NotFound, $"only literal routes are supported: {path}");
    }
    // HttpClient/System.Uri 会把编码字母规范化，原始 TCP 才能验证服务器收到的路径。
    using (var connection = new TcpClient())
    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
    {
        await connection.ConnectAsync(IPAddress.Loopback, fixture.Api.Port);
        var raw = Encoding.ASCII.GetBytes($"GET /%68ealth HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Api.Port}\r\nAuthorization: Bearer {fixture.Token}\r\nConnection: close\r\n\r\n");
        await connection.GetStream().WriteAsync(raw, timeout.Token);
        var buffer = new byte[1024];
        var length = await connection.GetStream().ReadAsync(buffer, timeout.Token);
        Check(Encoding.ASCII.GetString(buffer, 0, length).Contains("404"), "encoded raw route cannot bypass literal path allowlist");
    }
    foreach (var (method, path, allow) in new[]
    {
        (HttpMethod.Get, "/refresh", "POST"),
        (HttpMethod.Get, "/mcp", "POST"),
        (HttpMethod.Post, "/health", "GET"),
        (HttpMethod.Delete, "/snapshot", "GET"),
        (HttpMethod.Options, "/health", "GET"),
    })
    {
        using var request = new HttpRequestMessage(method, path);
        using var response = await fixture.Client.SendAsync(request);
        Check(response.StatusCode == HttpStatusCode.MethodNotAllowed, "method allowlist must be enforced");
        Check(response.Content.Headers.Allow.Contains(allow), "405 includes correct Allow");
    }
    Check(!fixture.Api.TakeRefreshRequest(), "wrong methods cannot queue refresh");
}

static async Task McpProtocol()
{
    using var fixture = new Fixture();
    using (var initialized = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"test-client","version":"1"}}}""",
        includeProtocolVersion: false))
    {
        Check(initialized.StatusCode == HttpStatusCode.OK, "initialize should succeed");
        using var response = JsonDocument.Parse(await initialized.Content.ReadAsStringAsync());
        Check(response.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-03-26", "server negotiates supported protocol");
        Check(response.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString() == "aetherfolio", "MCP server identity is stable");
        Check(response.RootElement.GetProperty("result").GetProperty("capabilities").TryGetProperty("tools", out _), "server advertises tools");
    }

    using (var notification = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","method":"notifications/initialized"}"""))
        Check(notification.StatusCode == HttpStatusCode.Accepted, "initialized notification has no JSON-RPC response");

    using (var list = await fixture.PostMcpAsync("""{"jsonrpc":"2.0","id":"tools","method":"tools/list"}"""))
    {
        Check(list.StatusCode == HttpStatusCode.OK, "tools/list should succeed");
        using var response = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var tools = response.RootElement.GetProperty("result").GetProperty("tools");
        Check(tools.GetArrayLength() == 3, "only the bounded read-only tool set is advertised");
        Check(tools.EnumerateArray().All(x => x.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()), "all tools declare read-only intent");
    }

    using (var wrongVersion = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":3,"method":"tools/list"}""",
        includeProtocolVersion: false))
        Check(wrongVersion.StatusCode == HttpStatusCode.BadRequest, "post-initialize calls require the negotiated protocol header");

    using (var disallowedOrigin = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":4,"method":"tools/list"}""",
        origin: "http://example.invalid"))
        Check(disallowedOrigin.StatusCode == HttpStatusCode.Forbidden, "MCP rejects cross-origin browser requests");

    using (var allowedOrigin = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":5,"method":"tools/list"}""",
        origin: $"http://127.0.0.1:{fixture.Api.Port}"))
        Check(allowedOrigin.StatusCode == HttpStatusCode.OK, "loopback browser origins remain usable");

    using (var missingAccept = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":6,"method":"tools/list"}""",
        includeAccept: false))
        Check(missingAccept.StatusCode == HttpStatusCode.NotAcceptable, "MCP requires JSON and event-stream accept types");

    Check(!fixture.Api.TakeRefreshRequest(), "MCP protocol operations cannot request a refresh");
}

static async Task McpPublishedReads()
{
    using var fixture = new Fixture();
    var catalog = Array.AsReadOnly(new[]
    {
        new DeveloperMcpItem(2, "火之碎晶", "水晶", true, 25, 9999),
        new DeveloperMcpItem(3, "冰之碎晶", "水晶", true, 26, 9999)
    });
    var holdings = Array.AsReadOnly(new[]
    {
        new DeveloperMcpHolding("current", null, "bags", 2, "火之碎晶", "水晶", false, 17, "Fresh", true, DateTimeOffset.Parse("2026-11-16T11:00:00Z")),
        new DeveloperMcpHolding("retainer", 1, "inventory", 2, "火之碎晶", "水晶", true, 3, "Stale", true, DateTimeOffset.Parse("2026-11-15T11:00:00Z"))
    });
    var ingredients = new List<DeveloperMcpIngredient> { new(2, "铜矿", 3) };
    var recipes = new List<DeveloperMcpRecipe>
    {
        new DeveloperMcpRecipe(100, 500, "铜锭", false, 1, 8, "锻铁匠", 5, 3, "Standard",
            "LevelBased", "", true, "Incomplete",
            ingredients),
        new DeveloperMcpRecipe(101, 501, "铜扣", false, 1, 9, "雕金匠", 8, 5, "Master",
            "Master", "金匠秘传书：第1卷", false, "Unknown",
            new[] { new DeveloperMcpIngredient(500, "铜锭", 1) })
    };
    fixture.Api.PublishMcpModel(new(catalog, new(
        "Fresh", true, DateTimeOffset.Parse("2026-11-16T11:00:00Z"), false,
        "Captured", 1, DateTimeOffset.Parse("2026-11-15T11:00:00Z"),
        "Captured", DateTimeOffset.Parse("2026-11-16T10:00:00Z"),
        "Unknown", null, holdings),
        new(true, "ready", true, false, recipes.Count, recipes)));

    const string search = """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"search_items","arguments":{"query":"碎晶","limit":1}}}""";
    using (var searched = await fixture.PostMcpAsync(search))
    {
        using var response = JsonDocument.Parse(await searched.Content.ReadAsStringAsync());
        var result = response.RootElement.GetProperty("result");
        Check(!result.GetProperty("isError").GetBoolean(), "catalog query should be a successful tool result");
        using var content = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        Check(content.RootElement.GetProperty("total").GetInt32() == 2, "search reports full filtered count");
        Check(content.RootElement.GetProperty("items").GetArrayLength() == 1, "search applies bounded pagination");
    }

    const string inventory = """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"list_inventory","arguments":{"itemId":2,"limit":10}}}""";
    using (var listed = await fixture.PostMcpAsync(inventory))
    {
        using var response = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        var result = response.RootElement.GetProperty("result");
        using var content = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        var root = content.RootElement;
        Check(root.GetProperty("total").GetInt32() == 2, "inventory query returns current and historical known locations");
        Check(root.GetProperty("holdings")[1].GetProperty("quality").GetString() == "Stale", "historical inventory quality stays explicit");
        Check(root.GetProperty("holdings")[1].GetProperty("ownerIndex").GetInt32() == 1, "retainers are represented only by a session-local index");
        Check(!content.RootElement.ToString().Contains("retainerName", StringComparison.OrdinalIgnoreCase), "personal owner names are not published");
    }

    const string recipeSearch = """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"list_recipes","arguments":{"query":"铜矿","completion":"incomplete","firstCraftCandidate":true,"limit":10}}}""";
    using (var searched = await fixture.PostMcpAsync(recipeSearch))
    {
        using var response = JsonDocument.Parse(await searched.Content.ReadAsStringAsync());
        var result = response.RootElement.GetProperty("result");
        Check(!result.GetProperty("isError").GetBoolean(), "loaded recipe catalog is readable");
        using var content = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        var root = content.RootElement;
        Check(root.GetProperty("progressReady").GetBoolean(), "recipe progress readiness is explicit");
        Check(root.GetProperty("total").GetInt32() == 1, "recipe search filters by ingredient, completion and first-craft eligibility");
        var recipe = root.GetProperty("recipes")[0];
        Check(recipe.GetProperty("recipeId").GetUInt32() == 100, "matching recipe identity is preserved");
        Check(recipe.GetProperty("ingredients")[0].GetProperty("quantity").GetInt64() == 3, "direct ingredient quantities are published");
    }

    ingredients[0] = new(2, "改写后的材料", 999);
    recipes.Add(new DeveloperMcpRecipe(102, 502, "后来添加", false, 1, 8, "锻铁匠", 1, null, "Standard",
        "LevelBased", "", true, "Incomplete", Array.Empty<DeveloperMcpIngredient>()));
    using (var frozen = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"list_recipes","arguments":{"recipeId":100}}}"""))
    {
        using var response = JsonDocument.Parse(await frozen.Content.ReadAsStringAsync());
        using var content = JsonDocument.Parse(response.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
        var recipe = content.RootElement.GetProperty("recipes")[0];
        Check(content.RootElement.GetProperty("total").GetInt32() == 1, "published recipe list is detached from mutable caller collections");
        Check(recipe.GetProperty("ingredients")[0].GetProperty("quantity").GetInt64() == 3, "nested ingredients are frozen with the published recipe");
    }

    const string unknownRecipes = """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"list_recipes","arguments":{"completion":"unknown"}}}""";
    using (var listed = await fixture.PostMcpAsync(unknownRecipes))
    {
        using var response = JsonDocument.Parse(await listed.Content.ReadAsStringAsync());
        using var content = JsonDocument.Parse(response.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!);
        Check(content.RootElement.GetProperty("total").GetInt32() == 1, "unknown recipe completion remains queryable as its own state");
        Check(content.RootElement.GetProperty("recipes")[0].GetProperty("completion").GetString() == "Unknown", "unknown never becomes incomplete");
    }
}

static async Task McpInputValidation()
{
    var clock = new ControlledClock();
    using var fixture = new Fixture(clock: clock);
    using (var invalidArguments = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"search_items","arguments":{"query":"x","extra":true}}}"""))
    {
        using var response = JsonDocument.Parse(await invalidArguments.Content.ReadAsStringAsync());
        Check(response.RootElement.GetProperty("result").GetProperty("isError").GetBoolean(), "unknown tool arguments fail as a tool error");
    }

    using (var invalidRecipeFilter = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"list_recipes","arguments":{"completion":"uncrafted"}}}"""))
    {
        using var response = JsonDocument.Parse(await invalidRecipeFilter.Content.ReadAsStringAsync());
        Check(response.RootElement.GetProperty("result").GetProperty("isError").GetBoolean(), "recipe completion filters reject ambiguous uncrafted state");
    }

    using (var duplicateArguments = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"search_items","arguments":{"query":"x","query":"y"}}}"""))
    {
        using var response = JsonDocument.Parse(await duplicateArguments.Content.ReadAsStringAsync());
        Check(response.RootElement.GetProperty("error").GetProperty("code").GetInt32() == -32602, "duplicate arguments are rejected");
    }

    using (var parseError = await fixture.PostMcpAsync("{"))
    {
        using var response = JsonDocument.Parse(await parseError.Content.ReadAsStringAsync());
        Check(response.RootElement.GetProperty("error").GetProperty("code").GetInt32() == -32700, "malformed JSON receives a protocol parse error");
    }

    using (var oversized = await fixture.PostMcpAsync(new string('x', 65 * 1024)))
        Check(oversized.StatusCode == HttpStatusCode.RequestEntityTooLarge, "MCP request bodies have a hard size cap");

    fixture.Api.PublishMcpModel(new(Array.Empty<DeveloperMcpItem>(), new(
        "Fresh", true, clock.GetUtcNow(), false, "Unknown", 0, null,
        "Unknown", null, "Unknown", null, Array.Empty<DeveloperMcpHolding>()),
        new(false, "notLoaded", false, false, 0, Array.Empty<DeveloperMcpRecipe>())));
    clock.Advance(TimeSpan.FromSeconds(6));
    using (var stale = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"list_inventory","arguments":{}}}"""))
    {
        using var response = JsonDocument.Parse(await stale.Content.ReadAsStringAsync());
        var tool = response.RootElement.GetProperty("result");
        Check(tool.GetProperty("isError").GetBoolean(), "stale MCP inventory is an explicit tool error");
        Check(tool.GetProperty("content")[0].GetProperty("text").GetString()!.Contains("inventory_snapshot_stale", StringComparison.Ordinal), "stale snapshot cannot be mistaken for current inventory");
    }

    using (var staleRecipes = await fixture.PostMcpAsync(
        """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"list_recipes","arguments":{}}}"""))
    {
        using var response = JsonDocument.Parse(await staleRecipes.Content.ReadAsStringAsync());
        var tool = response.RootElement.GetProperty("result");
        Check(tool.GetProperty("isError").GetBoolean(), "stale recipe projection is an explicit tool error");
        Check(tool.GetProperty("content")[0].GetProperty("text").GetString()!.Contains("recipe_snapshot_stale", StringComparison.Ordinal), "stale recipe completion cannot be mistaken for current progress");
    }

    Check(!fixture.Api.TakeRefreshRequest(), "invalid MCP calls cannot schedule game work");
}

static async Task Snapshot()
{
    using var fixture = new Fixture();
    using (var unavailable = await fixture.Client.GetAsync("/snapshot"))
        Check(unavailable.StatusCode == HttpStatusCode.ServiceUnavailable, "missing snapshot cannot become zero inventory");
    const string published = "{\"scope\":\"主包与水晶\",\"inventoryQuality\":\"Unknown\",\"quantity\":null}";
    fixture.Api.PublishSnapshot(published);
    Check(await fixture.Client.GetStringAsync("/snapshot") == published, "HTTP returns exactly prepublished immutable JSON");
    using var health = JsonDocument.Parse(await fixture.Client.GetStringAsync("/health"));
    Check(health.RootElement.GetProperty("snapshotAvailable").GetBoolean(), "health observes snapshot publication");
}

static async Task InvalidSnapshot()
{
    using var fixture = new Fixture();
    const string valid = "{\"quality\":\"Unknown\"}";
    fixture.Api.PublishSnapshot(valid);
    foreach (var input in new[] { null!, "", "{private-character-name", "[]", "null", "{\"value\":\"" + new string('x', 256 * 1024) + "\"}" })
    {
        fixture.Api.PublishSnapshot(input);
        Check(await fixture.Client.GetStringAsync("/snapshot") == valid, "invalid publication preserves previous snapshot");
    }
    Check(fixture.Logs.All(x => !x.Contains("private-character-name")), "invalid publication must not expose content");
}

static async Task SnapshotExpiry()
{
    var clock = new ControlledClock();
    using var fixture = new Fixture(clock: clock);
    fixture.Api.PublishSnapshot("{\"quality\":\"Fresh\",\"revision\":1}");
    using (var initial = await fixture.Client.GetAsync("/snapshot"))
    {
        Check(initial.StatusCode == HttpStatusCode.OK, "new publication is available");
        Check(DateTimeOffset.Parse(initial.Headers.GetValues("X-Aetherfolio-Snapshot-At").Single()) == clock.GetUtcNow(), "sampling timestamp is published");
    }
    clock.Advance(TimeSpan.FromSeconds(6));
    using (var stale = await fixture.Client.GetAsync("/snapshot"))
    {
        Check(stale.StatusCode == HttpStatusCode.ServiceUnavailable, "stalled Framework must not expose old Fresh as current");
        Check(await stale.Content.ReadAsStringAsync() == "{\"error\":\"snapshot_stale\"}", "stale body cannot masquerade as Fresh data");
        Check(stale.Headers.Contains("X-Aetherfolio-Snapshot-At"), "stale response preserves evidence timestamp");
    }
    using (var health = JsonDocument.Parse(await fixture.Client.GetStringAsync("/health")))
    {
        Check(!health.RootElement.GetProperty("snapshotAvailable").GetBoolean(), "health liveness is distinct from data freshness");
        Check(health.RootElement.GetProperty("snapshotState").GetString() == "stale", "health reports expired sample");
        Check(health.RootElement.GetProperty("snapshotAgeMs").GetDouble() == 6000, "sample age uses the monotonic clock");
    }
    using (var accepted = await fixture.Client.PostAsync("/refresh", null))
        Check(accepted.StatusCode == HttpStatusCode.Accepted, "refresh is still only queued");
    fixture.Api.TakeRefreshRequest();
    fixture.Api.PublishSnapshot("invalid");
    using (var stillStale = await fixture.Client.GetAsync("/snapshot"))
        Check(stillStale.StatusCode == HttpStatusCode.ServiceUnavailable, "refresh request or invalid JSON cannot extend sample lifetime");
    fixture.Api.PublishSnapshot("{\"quality\":\"Unavailable\",\"revision\":2}");
    using var restored = await fixture.Client.GetAsync("/snapshot");
    Check(restored.StatusCode == HttpStatusCode.OK, "later Framework publication restores availability");
    Check((await restored.Content.ReadAsStringAsync()).Contains("Unavailable"), "new degraded evidence is served honestly");
}

static async Task Refresh()
{
    using var fixture = new Fixture();
    const string before = "{\"revision\":1}";
    fixture.Api.PublishSnapshot(before);
    Check(!fixture.Api.TakeRefreshRequest(), "no refresh before request");
    for (var index = 0; index < 6; index++)
    {
        using var response = await fixture.Client.PostAsync("/refresh", null);
        Check(response.StatusCode == HttpStatusCode.Accepted, "HTTP only accepts queued refresh");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Check(json.RootElement.GetProperty("status").GetString() == "queued", "accepted cannot mean completed");
    }
    Check(await fixture.Client.GetStringAsync("/snapshot") == before, "HTTP cannot refresh game data directly");
    Check(fixture.Api.TakeRefreshRequest() && !fixture.Api.TakeRefreshRequest(), "requests coalesce and are consumed exactly once");
    fixture.Api.PublishSnapshot("{\"revision\":2}");
    Check(await fixture.Client.GetStringAsync("/snapshot") == "{\"revision\":2}", "only later Framework publication changes snapshot");
}

static async Task RequestBodies()
{
    using var fixture = new Fixture();
    using (var content = new ByteArrayContent([1]))
    using (var response = await fixture.Client.PostAsync("/refresh", content))
        Check(response.StatusCode == HttpStatusCode.RequestEntityTooLarge, "request body is not supported");
    using var connection = new TcpClient();
    await connection.ConnectAsync(IPAddress.Loopback, fixture.Api.Port);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var raw = Encoding.ASCII.GetBytes($"POST /refresh HTTP/1.1\r\nHost: 127.0.0.1:{fixture.Api.Port}\r\nAuthorization: Bearer {fixture.Token}\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n");
    await connection.GetStream().WriteAsync(raw, timeout.Token);
    var buffer = new byte[1024];
    var length = await connection.GetStream().ReadAsync(buffer, timeout.Token);
    Check(Encoding.ASCII.GetString(buffer, 0, length).Contains("413"), "chunked request is rejected without waiting for body");
    Check(!fixture.Api.TakeRefreshRequest(), "rejected request body cannot queue refresh");
}

static async Task RequestBounds()
{
    using var fixture = new Fixture();
    using (var request = new HttpRequestMessage(HttpMethod.Get, "/health"))
    {
        request.Headers.Add("X-Large", new string('x', 8300));
        using var response = await fixture.Client.SendAsync(request);
        Check((int)response.StatusCode == 431, "managed header bound must reject oversized headers");
    }
    using var longUri = await fixture.Client.GetAsync("/" + new string('x', 256));
    Check(longUri.StatusCode == HttpStatusCode.RequestUriTooLong, "URI bound must reject oversized URI");
}

static async Task ConcurrentRefresh()
{
    using var fixture = new Fixture();
    var statuses = await Task.WhenAll(Enumerable.Range(0, 40).Select(async _ =>
    {
        using var response = await fixture.Client.PostAsync("/refresh", null);
        return response.StatusCode;
    }));
    Check(statuses.All(x => x is HttpStatusCode.Accepted or HttpStatusCode.ServiceUnavailable), "overload either queues or refuses request");
    Check(statuses.Contains(HttpStatusCode.Accepted), "at least one valid request should be accepted");
    Check(fixture.Api.TakeRefreshRequest() && !fixture.Api.TakeRefreshRequest(), "concurrent requests coalesce into one pending flag");
    Check(await fixture.Client.GetStringAsync("/health") is not null, "listener remains responsive after burst");
}

static async Task Restart()
{
    using var fixture = new Fixture();
    var firstId = fixture.Api.InstanceId;
    var firstToken = fixture.Token;
    var watch = Stopwatch.StartNew();
    fixture.Api.Dispose();
    fixture.Api.Dispose();
    Check(watch.Elapsed < TimeSpan.FromSeconds(1), "Dispose must not wait on network completion");
    Check(!fixture.Api.TakeRefreshRequest(), "disposed API cannot request work");
    using var replacement = DeveloperApi.TryStart(true, fixture.Configuration.Directory, (_, _) => { });
    Check(replacement is not null, "same loopback port must be immediately reusable");
    Check(replacement!.InstanceId != firstId, "reload creates a new instance ID");
    var replacementToken = File.ReadAllText(fixture.Configuration.TokenPath);
    Check(replacementToken != firstToken, "reload rotates authentication token");
    using (var stale = await fixture.Client.GetAsync("/health"))
        Check(stale.StatusCode == HttpStatusCode.Unauthorized, "old connection credentials cannot access new instance");
    using var client = fixture.NewClient(replacementToken);
    using var health = JsonDocument.Parse(await client.GetStringAsync("/health"));
    Check(health.RootElement.GetProperty("instanceId").GetGuid() == replacement.InstanceId, "reconnected client can identify replacement");
}

static async Task BindingFailure()
{
    using var fixture = new Fixture();
    List<string> errors = [];
    using var collision = DeveloperApi.TryStart(true, fixture.Configuration.Directory, (_, message) => errors.Add(message));
    Check(collision is null, "occupied prefix cannot replace active listener");
    Check(errors.Count == 1 && errors.All(x => !x.Contains(fixture.Token)), "bind failure only logs safe diagnostic");
    Check(File.ReadAllText(fixture.Configuration.TokenPath) == fixture.Token, "failed binding cannot rotate active token");
    using var response = await fixture.Client.GetAsync("/health");
    Check(response.StatusCode == HttpStatusCode.OK, "original listener survives binding failure");
}

static async Task ThrowingLog()
{
    using var fixture = new Fixture((_, _) => throw new InvalidOperationException("private-log-sink-message"));
    fixture.Api.PublishSnapshot("bad private data");
    using var response = await fixture.Client.GetAsync("/health");
    Check(response.StatusCode == HttpStatusCode.OK, "log sink exceptions cannot escape into endpoint");
    using var collision = DeveloperApi.TryStart(true, fixture.Configuration.Directory, (_, _) => throw new InvalidOperationException());
    Check(collision is null, "log sink exception cannot escape failed startup");
}

static void AssertPortFree(int port)
{
    using var probe = new TcpListener(IPAddress.Loopback, port);
    probe.Start();
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

sealed class Configuration : IDisposable
{
    public string Directory { get; } = Path.Combine(Path.GetTempPath(), $"aetherfolio-api-tests-{Guid.NewGuid():N}");
    public int Port
    {
        get;
    }
    public string OptionsPath => Path.Combine(Directory, "developer-api.json");
    public string TokenPath => Path.Combine(Directory, "dev-api.token");
    public Configuration()
    {
        System.IO.Directory.CreateDirectory(Directory);
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
    }
    public void Enable() => File.WriteAllText(OptionsPath, $"{{\"enabled\":true,\"port\":{Port}}}");
    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException) { }
    }
}

sealed class Fixture : IDisposable
{
    public Configuration Configuration { get; } = new();
    public DeveloperApi Api
    {
        get;
    }
    public HttpClient Client
    {
        get;
    }
    public string Token
    {
        get;
    }
    public List<string> Logs { get; } = [];
    public Fixture(Action<string, string>? trace = null, TimeProvider? clock = null)
    {
        Configuration.Enable();
        Api = DeveloperApi.TryStart(true, Configuration.Directory, trace ?? ((_, message) => Logs.Add(message)), clock ?? TimeProvider.System)
            ?? throw new InvalidOperationException("loopback test listener could not start");
        Token = File.ReadAllText(Configuration.TokenPath);
        Client = NewClient(Token);
    }
    public HttpClient NewClient(string? token)
    {
        var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{Api.Port}"),
            Timeout = TimeSpan.FromSeconds(5),
        };
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
    public async Task<HttpResponseMessage> PostMcpAsync(
        string body,
        bool includeProtocolVersion = true,
        string contentType = "application/json",
        string? origin = null,
        bool includeAccept = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(body, Encoding.UTF8, contentType)
        };
        if (includeAccept)
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        }
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        if (includeProtocolVersion)
            request.Headers.Add("MCP-Protocol-Version", "2025-03-26");
        return await Client.SendAsync(request);
    }
    public void Dispose()
    {
        Client.Dispose();
        Api.Dispose();
        Configuration.Dispose();
    }
}

sealed class ControlledClock : TimeProvider
{
    private readonly DateTimeOffset started = DateTimeOffset.Parse("2026-10-18T00:00:00Z");
    private long elapsedTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override DateTimeOffset GetUtcNow() => started + TimeSpan.FromTicks(Interlocked.Read(ref elapsedTicks));
    public override long GetTimestamp() => Interlocked.Read(ref elapsedTicks);
    public void Advance(TimeSpan amount) => Interlocked.Add(ref elapsedTicks, amount.Ticks);
}
