using AdminKit.Mcp.Tests.Pipeline;
using Microsoft.AspNetCore.Builder;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;

namespace AdminKit.Mcp.Tests;

/// <summary>
/// A host MCP server next to AdminKit in one process (ADR-0024, "Isolation from a host MCP server"): the
/// host endpoint never lists or runs the AdminKit tool, and the AdminKit endpoint never runs host code.
/// </summary>
public sealed class HostIsolationTests
{
    private static readonly string[] AdminKitToolsWithProbe = [.. new[] { "search_audit", "get_audit_entry", "whoami", "list_entities", "describe_entity", "search_rows", "get_row", "adminkit_probe" }.Order(StringComparer.Ordinal)];

    private const string HostPath = "/mcp";

    [Fact]
    public async Task The_host_endpoint_lists_and_runs_only_the_host_tool()
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe);

        await using var client = await host.McpClientAsync(HostPath, token: null);
        var tools = await client.ListToolsAsync();
        var result = await client.CallToolAsync("host_echo");
        await Assert.ThrowsAnyAsync<McpException>(() => client.CallToolAsync("adminkit_probe").AsTask());

        Assert.Equal(["host_echo"], tools.Select(t => t.Name));
        Assert.False(result.IsError ?? false);
        Assert.Equal(1, probe.HostTool);
        Assert.Equal(0, probe.AdminTool);
        Assert.True(probe.HostDelegate > 0);
        Assert.True(probe.HostRequestFilter > 0);
        Assert.True(probe.HostMessageFilter > 0);
        Assert.NotEqual("AdminKit", client.ServerInfo!.Name);
    }

    [Fact]
    public async Task The_admin_endpoint_lists_and_runs_only_the_AdminKit_tool_and_no_host_code()
    {
        var probe = new Probe();
        await using var host = await StartAsync(probe);

        await using var client = await host.McpClientAsync(McpHost.Endpoint);
        var tools = await client.ListToolsAsync();
        var result = await client.CallToolAsync("adminkit_probe");
        var refused = await Assert.ThrowsAnyAsync<McpException>(() => client.CallToolAsync("host_echo").AsTask());
        var prompts = await NamesOrEmptyAsync(async () => (await client.ListPromptsAsync()).Select(p => p.Name));
        var resources = await NamesOrEmptyAsync(async () => (await client.ListResourcesAsync()).Select(r => r.Name));

        Assert.Equal(AdminKitToolsWithProbe, tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.False(result.IsError ?? false);
        Assert.Contains("Unknown tool", refused.Message, StringComparison.Ordinal);
        Assert.Empty(prompts);
        Assert.Empty(resources);
        Assert.Equal(1, probe.AdminTool);
        Assert.Equal(0, probe.HostTool);
        Assert.Equal(0, probe.HostPrompt);
        Assert.Equal(0, probe.HostResource);
        Assert.Equal(0, probe.HostDelegate);
        Assert.Equal(0, probe.HostRequestFilter);
        Assert.Equal(0, probe.HostMessageFilter);
        Assert.Equal("AdminKit", client.ServerInfo!.Name);
        Assert.Equal(AdminMcpSessionIsolation.Instructions, client.ServerInstructions);
    }

    private static async Task<IReadOnlyList<string>> NamesOrEmptyAsync(Func<Task<IEnumerable<string>>> list)
    {
        try
        {
            return [.. await list()];
        }
        catch (HttpRequestException ex) when (ex.Message.Contains("is not available", StringComparison.Ordinal))
        {
            // The server has no prompts or resources handler: "Method 'prompts/list' is not available".
            return [];
        }
    }

    private static Task<McpHost> StartAsync(Probe probe) => McpHost.StartAsync(
        services: s =>
        {
            s.AddSingleton(probe);
            s.AddSingleton(TestTools.Probe(() =>
            {
                Interlocked.Increment(ref probe.AdminTool);
                return "admin";
            }));

            // The host server: a tool, a prompt, a resource, filters and a session delegate.
            s.AddSingleton(McpServerTool.Create(
                () =>
                {
                    Interlocked.Increment(ref probe.HostTool);
                    return "host";
                },
                new McpServerToolCreateOptions { Name = "host_echo" }));
            s.AddSingleton(McpServerPrompt.Create(
                () =>
                {
                    Interlocked.Increment(ref probe.HostPrompt);
                    return "prompt";
                },
                new McpServerPromptCreateOptions { Name = "host_prompt" }));
            s.AddSingleton(McpServerResource.Create(
                () =>
                {
                    Interlocked.Increment(ref probe.HostResource);
                    return "resource";
                },
                new McpServerResourceCreateOptions { Name = "host_resource", UriTemplate = "test://host" }));
            s.AddMcpServer()
                .WithHttpTransport(o => o.ConfigureSessionOptions = (_, _, _) =>
                {
                    Interlocked.Increment(ref probe.HostDelegate);
                    return Task.CompletedTask;
                })
                .WithRequestFilters(f => f
                    .AddListToolsFilter(next => (request, ct) =>
                    {
                        Interlocked.Increment(ref probe.HostRequestFilter);
                        return next(request, ct);
                    })
                    .AddCallToolFilter(next => (request, ct) =>
                    {
                        Interlocked.Increment(ref probe.HostRequestFilter);
                        return next(request, ct);
                    }))
                .WithMessageFilters(f => f.AddIncomingFilter(next => (context, ct) =>
                {
                    Interlocked.Increment(ref probe.HostMessageFilter);
                    return next(context, ct);
                }));
        },
        map: app => app.MapMcp(HostPath));
}
