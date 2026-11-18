using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Abstractions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

using Models.Snippets;

using Moq;

using SealCode.Hosting;

namespace SealCode.Tests;

public sealed class AdminMcpTests
{
    [Fact]
    public async Task OmittedLanguageUsesConfiguredSqlForHttpAndMcp()
    {
        using var source = CreateFactory();
        using var factory = source.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Languages:0"] = "sql",
                    ["Languages:1"] = "sql",
                    ["Languages:2"] = "sql"
                })));
        using var http = CreateHttpClient(factory, ROOT_TOKEN);
        await using var client = await ConnectAsync(http);
        var created = await client.CallToolAsync("create_room",
            new Dictionary<string, object?> { ["name"] = "Sql default" });
        Assert.NotEqual(true, created.IsError);
        Assert.Equal("sql", Payload(created).GetProperty("language").GetString());
    }

    [Fact]
    public async Task StatisticsToolRequiresSuperAdminAndPreservesBoundedFiltersAsync()
    {
        using var factory = CreateFactory();
        var statistics = (TestUsageStatisticsRepository)factory.Services.GetRequiredService<IUsageStatisticsRepository>();
        using var ordinaryHttp = CreateHttpClient(factory, ADMIN_TOKEN);
        await using var ordinary = await ConnectAsync(ordinaryHttp);
        Assert.True((await ordinary.CallToolAsync("get_usage_statistics")).IsError);
        Assert.Null(statistics.LastQuery);
        using var rootHttp = CreateHttpClient(factory, ROOT_TOKEN);
        await using var root = await ConnectAsync(rootHttp);
        var result = await root.CallToolAsync("get_usage_statistics", new Dictionary<string, object?>
        {
            ["from"] = "2020-01-01T00:00:00Z",
            ["to"] = "2020-01-08T00:00:00Z",
            ["userId"] = "ADMIN",
            ["search"] = "interview",
            ["kind"] = "code",
            ["sortBy"] = "room",
            ["descending"] = false,
            ["limit"] = 10,
            ["offset"] = 10
        });
        Assert.NotEqual(true, result.IsError);
        Assert.Equal("ADMIN", statistics.LastQuery!.UserId);
        Assert.Equal("interview", statistics.LastQuery.Search);
        Assert.Equal("room", statistics.LastQuery.SortBy);
        Assert.Equal(10, statistics.LastQuery.Limit);
        Assert.False(statistics.LastQuery.Descending);
    }

    [Fact]
    public async Task StatisticsToolRejectsOversizedPeriodsPagesAndUnknownSortsBeforeReadingAsync()
    {
        using var factory = CreateFactory();
        var statistics = (TestUsageStatisticsRepository)factory.Services.GetRequiredService<IUsageStatisticsRepository>();
        using var http = CreateHttpClient(factory, ROOT_TOKEN);
        await using var client = await ConnectAsync(http);
        foreach (var query in new[]
        {
            new Dictionary<string, object?> { ["from"] = "2020-01-01T00:00:00Z", ["to"] = "2020-02-02T00:00:00Z" },
            new Dictionary<string, object?> { ["limit"] = 101 },
            new Dictionary<string, object?> { ["offset"] = 10001 },
            new Dictionary<string, object?> { ["sortBy"] = "time; DROP TABLE statistics.events" }
        })
        {
            Assert.True((await client.CallToolAsync("get_usage_statistics", query)).IsError);
            Assert.Null(statistics.LastQuery);
        }
    }

    [Fact]
    public async Task McpAuthenticatesAndCreatesRoomsWithoutAStatisticsDatabase()
    {
        using var source = CreateFactory();
        using var factory = source.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:SealCode"] = "" }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IUsageStatisticsRepository>();
                services.AddSealCodeStatistics();
            });
        });
        using var http = CreateHttpClient(factory, ROOT_TOKEN);
        await using var client = await ConnectAsync(http);
        var created = await client.CallToolAsync("create_room", new Dictionary<string, object?> { ["name"] = "Without statistics" });
        Assert.NotEqual(true, created.IsError);
        Assert.Equal("Without statistics", Payload(created).GetProperty("name").GetString());
        var disabled = await client.CallToolAsync("get_usage_statistics");
        Assert.True(disabled.IsError);
        Assert.Contains("disabled", disabled.Content.OfType<TextContentBlock>().Single().Text, StringComparison.Ordinal);
        Assert.IsType<DisabledUsageStatisticsRepository>(factory.Services.GetRequiredService<IUsageStatisticsRepository>());
    }

    private const string ADMIN_TOKEN = "test-admin-mcp-token-0123456789abcdef";
    private const string ROOT_TOKEN = "test-root-mcp-token-0123456789abcdef";

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer wrong")]
    [InlineData("Basic invalid")]
    [InlineData("Bearer")]
    public async Task RequestsRequireBearerToken(string? authorization)
    {
        using var factory = CreateFactory();
        using var http = factory.CreateClient();
        if (authorization is not null)
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization);
        }
        using var response = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().Scheme);
    }

    [Fact]
    public async Task TokensAreCaseSensitiveAndCannotBeSuppliedThroughQueryStringsOrRepeatedHeaders()
    {
        using var factory = CreateFactory();
        using var http = CreateHttpClient(factory, ADMIN_TOKEN.ToUpperInvariant());
        using var wrongCase = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrongCase.StatusCode);

        http.DefaultRequestHeaders.Remove("Authorization");
        using var query = await http.PostAsJsonAsync($"/mcp?access_token={ADMIN_TOKEN}", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, query.StatusCode);

        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", [$"Bearer {ADMIN_TOKEN}", $"Bearer {ROOT_TOKEN}"]);
        using var repeated = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, repeated.StatusCode);
    }

    [Fact]
    public async Task ToolsManageRoomsWithTheSameOwnershipRulesAsTheAdminPanel()
    {
        using var factory = CreateFactory();
        using var adminHttp = CreateHttpClient(factory, ADMIN_TOKEN);
        using var rootHttp = CreateHttpClient(factory, ROOT_TOKEN);
        await using var admin = await ConnectAsync(adminHttp);
        await using var root = await ConnectAsync(rootHttp);

        var tools = await admin.ListToolsAsync();
        Assert.Equal(["create_room", "create_snippet_question", "delete_room", "delete_snippet_category", "delete_snippet_question", "get_usage_statistics", "list_languages", "list_rooms", "list_snippets", "save_snippet_category", "update_snippet"],
            [.. tools.Select(tool => tool.Name).Order(StringComparer.Ordinal)]);
        foreach (var name in new[] { "create_room", "delete_room", "list_rooms" })
        {
            var schema = tools.Single(tool => tool.Name == name).ProtocolTool.OutputSchema;
            Assert.NotNull(schema);
            Assert.Contains("roomId", schema.Value.GetRawText(), StringComparison.Ordinal);
        }
        var languages = await admin.CallToolAsync("list_languages");
        Assert.Contains("csharp", languages.Content.OfType<TextContentBlock>().Single().Text, StringComparison.Ordinal);

        var created = await admin.CallToolAsync("create_room", new Dictionary<string, object?> { ["name"] = "MCP room" });
        Assert.NotEqual(true, created.IsError);
        var statistics = (TestUsageStatisticsRepository)factory.Services.GetRequiredService<IUsageStatisticsRepository>();
        Assert.Contains(statistics.Logins, entry => entry.Provider == "mcp" && entry.User.Name == "Admin");
        Assert.Equal("MCP room", Assert.Single(statistics.Rooms).Name.Value);
        var ownId = Payload(created).GetProperty("roomId").GetString()!;
        Assert.Equal("csharp", Payload(created).GetProperty("language").GetString());
        Assert.Equal("Admin", Payload(created).GetProperty("createdBy").GetString());
        Assert.Equal($"/room/{ownId}", Payload(created).GetProperty("invitationPath").GetString());
        Assert.Equal(new Uri(adminHttp.BaseAddress!, $"/room/{ownId}").AbsoluteUri,
            Payload(created).GetProperty("invitationUrl").GetString());

        var rootCreated = await root.CallToolAsync("create_room", new Dictionary<string, object?> { ["name"] = "Root room", ["language"] = "sql" });
        var rootId = Payload(rootCreated).GetProperty("roomId").GetString()!;
        var listing = Payload(await admin.CallToolAsync("list_rooms"));
        Assert.Equal(2, listing.GetArrayLength());
        var own = listing.EnumerateArray().Single(room => room.GetProperty("room").GetProperty("roomId").GetString() == ownId);
        Assert.True(own.GetProperty("room").GetProperty("canDelete").GetBoolean());
        Assert.Equal(0, own.GetProperty("room").GetProperty("usersCount").GetInt32());
        var other = listing.EnumerateArray().Single(room => room.GetProperty("room").GetProperty("roomId").GetString() == rootId);
        Assert.False(other.GetProperty("room").GetProperty("canDelete").GetBoolean());

        var forbidden = await DeleteAsync(admin, rootId);
        Assert.True(forbidden.IsError);
        Assert.Contains("Forbidden", forbidden.Content.OfType<TextContentBlock>().Single().Text, StringComparison.Ordinal);
        Assert.NotEqual(true, (await DeleteAsync(root, ownId)).IsError);
        Assert.True((await DeleteAsync(admin, ownId)).IsError);
        Assert.NotEqual(true, (await DeleteAsync(root, rootId)).IsError);
        Assert.Empty(Payload(await root.CallToolAsync("list_rooms")).EnumerateArray());
    }

    [Theory]
    [InlineData("http://localhost:5454")]
    [InlineData("https://seal-code.com")]
    [InlineData("https://seal-code.com:8443")]
    public async Task InvitationsIncludeTheActualRequestDomainSchemeAndPort(string address)
    {
        using var factory = CreateFactory();
        using var http = CreateHttpClient(factory, ADMIN_TOKEN, new Uri(address));
        await using var client = await ConnectAsync(http);
        var created = Payload(await client.CallToolAsync("create_room", new Dictionary<string, object?>
        {
            ["name"] = "Absolute URL"
        }));
        var path = created.GetProperty("invitationPath").GetString()!;
        var expected = new Uri(http.BaseAddress!, path).AbsoluteUri;
        Assert.Equal(expected, created.GetProperty("invitationUrl").GetString());
        var listed = Assert.Single(Payload(await client.CallToolAsync("list_rooms")).EnumerateArray());
        Assert.Equal(path, listed.GetProperty("invitationPath").GetString());
        Assert.Equal(expected, listed.GetProperty("invitationUrl").GetString());
    }

    [Theory]
    [InlineData(true, "https")]
    [InlineData(false, "http")]
    public async Task InvitationsUseApplicationPathBaseAndOnlyTrustConfiguredProxies(bool trusted, string scheme)
    {
        using var original = CreateFactory();
        using var factory = original.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["TrustedProxies:0"] = trusted ? "127.0.0.1" : "127.0.0.2" }));
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new ProxyRequestStartupFilter()));
        });
        using var http = CreateHttpClient(factory, ADMIN_TOKEN, new Uri("http://seal-code.com"));
        http.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        http.DefaultRequestHeaders.Add("X-Forwarded-Host", "untrusted.example");
        await using var client = await ConnectAsync(http);
        var created = Payload(await client.CallToolAsync("create_room", new Dictionary<string, object?> { ["name"] = "Proxy URL" }));
        var expected = $"{scheme}://seal-code.com/seal{created.GetProperty("invitationPath").GetString()}";
        Assert.Equal(expected, created.GetProperty("invitationUrl").GetString());
        var listed = Assert.Single(Payload(await client.CallToolAsync("list_rooms")).EnumerateArray());
        Assert.Equal(expected, listed.GetProperty("invitationUrl").GetString());
    }

    [Theory]
    [InlineData("create_room", "name", " ")]
    [InlineData("create_room", "language", "unsupported")]
    [InlineData("delete_room", "roomId", "invalid")]
    public async Task InvalidInputReturnsMcpToolErrors(string tool, string argument, string value)
    {
        using var factory = CreateFactory();
        using var http = CreateHttpClient(factory, ADMIN_TOKEN);
        await using var client = await ConnectAsync(http);
        var arguments = new Dictionary<string, object?> { [argument] = value };
        if (argument == "language")
        {
            arguments["name"] = "Test room";
        }
        var result = await client.CallToolAsync(tool, arguments);
        Assert.True(result.IsError);
        Assert.Empty(Payload(await client.CallToolAsync("list_rooms")).EnumerateArray());
    }

    [Fact]
    public async Task BrowserCookiesCannotAuthenticateOrElevateMcpRequests()
    {
        using var factory = CreateFactory();
        using var http = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var token = await http.GetFromJsonAsync<JsonElement>("/admin/token");
        http.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("Token").GetString());
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["name"] = "Root",
            ["password"] = "pass2"
        });
        using var login = await http.PostAsync("/admin/login", form);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        using var browser = await http.GetAsync("/admin/rooms");
        Assert.Equal(HttpStatusCode.OK, browser.StatusCode);
        using var mcp = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, mcp.StatusCode);

        // Refresh antiforgery for the authenticated browser identity.
        token = await http.GetFromJsonAsync<JsonElement>("/admin/token");
        http.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        http.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token.GetProperty("Token").GetString());
        using var browserCreated = await http.PostAsJsonAsync("/admin/rooms", new { Name = "Browser root room", Language = (string?)null });
        Assert.Equal(HttpStatusCode.OK, browserCreated.StatusCode);
        var rootRoom = await browserCreated.Content.ReadFromJsonAsync<JsonElement>();
        var rootId = rootRoom.GetProperty("RoomId").GetString()!;

        // A super-admin cookie must not elevate the regular admin's bearer token.
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ADMIN_TOKEN);
        await using var client = await ConnectAsync(http);
        Assert.True((await DeleteAsync(client, rootId)).IsError);
        var created = Payload(await client.CallToolAsync("create_room", new Dictionary<string, object?>
        {
            ["name"] = "MCP regular room",
            ["language"] = null
        }));
        Assert.Equal("Admin", created.GetProperty("createdBy").GetString());
        Assert.Equal(rootRoom.GetProperty("Language").GetString(), created.GetProperty("language").GetString());
        var ownId = created.GetProperty("roomId").GetString()!;

        // The browser still operates as Root and can delete the room created through MCP.
        var listing = await http.GetFromJsonAsync<JsonElement[]>("/admin/rooms");
        Assert.Equal(2, listing!.Length);
        Assert.All(listing, room => Assert.True(room.GetProperty("CanDelete").GetBoolean()));
        using var removed = await http.DeleteAsync($"/admin/rooms/{ownId}");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var remaining = Assert.Single(Payload(await client.CallToolAsync("list_rooms")).EnumerateArray());
        Assert.Equal(rootId, remaining.GetProperty("room").GetProperty("roomId").GetString());
        Assert.False(remaining.GetProperty("room").GetProperty("canDelete").GetBoolean());
    }

    [Theory]
    [InlineData("https://untrusted.example")]
    [InlineData("null")]
    [InlineData("invalid origin")]
    [InlineData("http://user@localhost")]
    [InlineData("http://localhost/path")]
    public async Task UntrustedOriginsAreRejected(string origin)
    {
        using var factory = CreateFactory();
        using var http = CreateHttpClient(factory, ADMIN_TOKEN);
        http.DefaultRequestHeaders.TryAddWithoutValidation("Origin", origin);
        using var response = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        http.DefaultRequestHeaders.Remove("Authorization");
        using var anonymous = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Forbidden, anonymous.StatusCode);
    }

    [Fact]
    public async Task EarlierProtocolClientsCanConnectFromTheSameOrigin()
    {
        using var factory = CreateFactory();
        using var http = CreateHttpClient(factory, ADMIN_TOKEN);
        http.DefaultRequestHeaders.Add("Origin", http.BaseAddress!.GetLeftPart(UriPartial.Authority));
        await using var client = await ConnectAsync(http, "2025-11-25");
        Assert.Equal(11, (await client.ListToolsAsync()).Count);
    }

    [Fact]
    public async Task RoomCapacityLimitsAlsoApplyToMcp()
    {
        using var factory = CreateFactory();
        using var limited = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Limits:MaxRooms"] = "1" })));
        using var http = CreateHttpClient(limited, ADMIN_TOKEN);
        await using var client = await ConnectAsync(http);
        var arguments = new Dictionary<string, object?> { ["name"] = "Capacity test" };
        Assert.NotEqual(true, (await client.CallToolAsync("create_room", arguments)).IsError);
        var rejected = await client.CallToolAsync("create_room", arguments);
        Assert.True(rejected.IsError);
        Assert.Contains("capacity", rejected.Content.OfType<TextContentBlock>().Single().Text, StringComparison.Ordinal);
        Assert.Single(Payload(await client.CallToolAsync("list_rooms")).EnumerateArray());
    }

    [Fact]
    public async Task EmptyTokenDisablesMcpAccessAndBearerDoesNotGrantBrowserAccess()
    {
        using var factory = CreateFactory();
        using var disabled = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["AdminUsers:0:McpToken"] = "" })));
        using var http = CreateHttpClient(disabled, ADMIN_TOKEN);
        using var rejected = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

        using var enabledHttp = CreateHttpClient(factory, ADMIN_TOKEN);
        using var browser = await enabledHttp.GetAsync("/admin/rooms");
        Assert.Equal(HttpStatusCode.Unauthorized, browser.StatusCode);
    }

    [Fact]
    public async Task SnippetToolsEnforceRolesAndPublishThroughTheRealTransportAsync()
    {
        var repository = new Mock<IEditableSnippetRepository>();
        var revision = DateTimeOffset.UtcNow;
        var question = new SnippetQuestion(1, "Original topic", "Coverage", "original");
        repository.Setup(value => value.LoadIfChangedAsync(It.IsAny<DateTimeOffset?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new VersionedSnippetLibrary(revision,
                new SnippetLibrary([new SnippetCategory(new("general"), "General", [question])])));
        repository.Setup(value => value.UpdateQuestionAsync(It.IsAny<SnippetLanguage>(), It.IsAny<SnippetQuestion>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns<SnippetLanguage, SnippetQuestion, DateTimeOffset, CancellationToken>((_, edited, expected, _) =>
            {
                if (expected != revision)
                {
                    return Task.FromResult<DateTimeOffset?>(null);
                }

                question = edited;
                revision = revision.AddSeconds(1);
                return Task.FromResult<DateTimeOffset?>(revision);
            });
        using var baseFactory = CreateFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Snippets:Enabled"] = "true", ["Snippets:Provider"] = "PostgreSql" }));
            builder.ConfigureServices(services => services.AddSingleton<ISnippetRepository>(repository.Object));
        });
        using var regularHttp = CreateHttpClient(factory, ADMIN_TOKEN);
        using var rootHttp = CreateHttpClient(factory, ROOT_TOKEN);
        await using var regular = await ConnectAsync(regularHttp);
        await using var root = await ConnectAsync(rootHttp);
        Assert.True((await regular.CallToolAsync("list_snippets")).IsError);
        var listing = Payload(await root.CallToolAsync("list_snippets"));
        var expected = listing.GetProperty("version").GetDateTimeOffset();
        var args = new Dictionary<string, object?>
        {
            ["language"] = "general",
            ["number"] = 1,
            ["request"] = new
            {
                ExpectedVersion = expected,
                Topic = "MCP edit",
                Description = "Coverage",
                Steps = new[] { new { Title = "Example", Markdown = "MCP published" } }
            }
        };
        Assert.True((await regular.CallToolAsync("update_snippet", args)).IsError);
        Assert.NotEqual(true, (await root.CallToolAsync("update_snippet", args)).IsError);
        var catalog = factory.Services.GetRequiredService<ISnippetCatalog>();
        Assert.Equal("MCP published", catalog.GetSnapshot(new("Root", true)).Categories[0].Questions[0].Markdown);
        Assert.True((await root.CallToolAsync("update_snippet", args)).IsError);
        args["request"] = new { ExpectedVersion = revision, Topic = "Topic", Description = "Coverage", Steps = Array.Empty<object>() };
        var invalid = await root.CallToolAsync("update_snippet", args);
        Assert.True(invalid.IsError);
        Assert.Contains("Invalid snippet revision", invalid.Content.OfType<TextContentBlock>().Single().Text, StringComparison.Ordinal);

        repository.Setup(value => value.SaveCategoryAsync(It.IsAny<SnippetLanguage?>(), It.IsAny<SnippetCategory>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(DateTimeOffset.UtcNow);
        repository.Setup(value => value.DeleteCategoryAsync(It.IsAny<SnippetLanguage>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(DateTimeOffset.UtcNow);
        repository.Setup(value => value.CreateQuestionAsync(It.IsAny<SnippetLanguage>(), It.IsAny<SnippetQuestion>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(DateTimeOffset.UtcNow);
        repository.Setup(value => value.DeleteQuestionAsync(It.IsAny<SnippetLanguage>(), It.IsAny<int>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync(DateTimeOffset.UtcNow);
        var changes = new (string Tool, Dictionary<string, object?> Args)[]
        {
            ("save_snippet_category", new() { ["request"] = new { ExpectedVersion = revision, Language = "general", Title = "Renamed", OriginalLanguage = "general", SortOrder = -10 } }),
            ("delete_snippet_category", new() { ["language"] = "general", ["expectedVersion"] = revision }),
            ("create_snippet_question", new() { ["language"] = "general", ["number"] = 2, ["request"] = new { ExpectedVersion = revision, Topic = "New", Description = "Coverage", Steps = new[] { new { Title = "Example", Markdown = "Source" } } } }),
            ("delete_snippet_question", new() { ["language"] = "general", ["number"] = 2, ["expectedVersion"] = revision })
        };
        foreach (var change in changes)
        {
            Assert.True((await regular.CallToolAsync(change.Tool, change.Args)).IsError);
            Assert.NotEqual(true, (await root.CallToolAsync(change.Tool, change.Args)).IsError);
        }
        changes[0].Args["request"] = new { ExpectedVersion = revision, Language = "invalid/key", Title = "Title" };
        Assert.True((await root.CallToolAsync("save_snippet_category", changes[0].Args)).IsError);
        repository.Setup(value => value.DeleteCategoryAsync(It.IsAny<SnippetLanguage>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ReturnsAsync((DateTimeOffset?)null);
        Assert.True((await root.CallToolAsync("delete_snippet_category", changes[1].Args)).IsError);

    }

    private static Task<CallToolResult> DeleteAsync(McpClient client, string id)
        => client.CallToolAsync("delete_room", new Dictionary<string, object?> { ["roomId"] = id }).AsTask();

    private static JsonElement Payload(CallToolResult result)
        => JsonSerializer.Deserialize<JsonElement>(result.Content.OfType<TextContentBlock>().Single().Text);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "McpClient owns the transport on success; failure disposes it explicitly.")]
    private static async Task<McpClient> ConnectAsync(HttpClient http, string? protocolVersion = null)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp")
        }, http);
        try
        {
            return await McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = protocolVersion });
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }

    private static HttpClient CreateHttpClient(WebApplicationFactory<Program> factory, string token, Uri? baseAddress = null)
    {
        var http = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = baseAddress ?? new Uri("http://localhost")
        });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private static McpAppFactory CreateFactory() => new();

    private sealed class ProxyRequestStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
            => app =>
            {
                app.Use((context, proceed) =>
                {
                    context.Connection.RemoteIpAddress = IPAddress.Loopback;
                    context.Request.PathBase = new PathString("/seal");
                    return proceed(context);
                });
                next(app);
            };
    }

    private sealed class McpAppFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureServices(services => services.AddSingleton<IUsageStatisticsRepository>(new TestUsageStatisticsRepository()));
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["AdminUsers:0:Name"] = "Admin",
                    ["AdminUsers:0:Password"] = "pass1",
                    ["AdminUsers:0:PasswordHash"] = null,
                    ["AdminUsers:0:IsSuperAdmin"] = "false",
                    ["AdminUsers:0:McpToken"] = ADMIN_TOKEN,
                    ["AdminUsers:1:Name"] = "Root",
                    ["AdminUsers:1:Password"] = "pass2",
                    ["AdminUsers:1:PasswordHash"] = null,
                    ["AdminUsers:1:IsSuperAdmin"] = "true",
                    ["AdminUsers:1:McpToken"] = ROOT_TOKEN,
                    ["Languages:0"] = "csharp",
                    ["Languages:1"] = "sql",
                    ["MaxUsersPerRoom"] = "3"
                }));
        }
    }
}
