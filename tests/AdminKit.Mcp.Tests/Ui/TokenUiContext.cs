using AdminKit.Authorization;
using AdminKit.Components;
using AdminKit.Mcp.Tokens;
using AdminKit.Roles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MudBlazor;
using MudBlazor.Services;

namespace AdminKit.Mcp.Tests.Ui;

/// <summary>A token service in memory: the tests read what the UI asked for and answer as the real service would.</summary>
internal sealed class FakeTokenService : IMcpTokenService
{
    public const string TokenText = "akmcp_TESTTOKENTEXT0123456789abcdefghijklmnop";

    public List<McpTokenSummary> Rows { get; } = [];

    public List<McpTokenRequest> Issued { get; } = [];

    public List<Guid> Revoked { get; } = [];

    public List<Guid?> Listed { get; } = [];

    public IReadOnlyList<McpTokenLifetime> Lifetimes { get; set; } = [McpTokenLifetime.OneDay, McpTokenLifetime.SevenDays, McpTokenLifetime.ThirtyDays];

    public bool Mfa { get; set; } = true;

    public TimeSpan SessionLimit { get; set; } = TimeSpan.FromHours(8);

    public DateTimeOffset Now { get; set; } = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    public string? FailWith { get; set; }

    public DateTimeOffset? MfaUntilFor(McpTokenLifetime lifetime) =>
        Mfa ? Min(Now + SessionLimit, Now + TimeSpan.FromDays((int)lifetime)) : null;

    public McpProofKind ProofKind { get; set; } = McpProofKind.Totp;

    /// <summary>The proofs the UI sent, in order (the tests check them; the real service never keeps them).</summary>
    public List<string?> Proofs { get; } = [];

    /// <summary>When set, the proof kind arrives only when the test completes it (the dialog is still loading).</summary>
    public TaskCompletionSource<McpProofKind>? ProofKindGate { get; set; }

    public Task<McpProofKind> ProofKindAsync(CancellationToken cancellationToken) => ProofKindGate?.Task ?? Task.FromResult(ProofKind);

    public Task<McpTokenIssued> IssueAsync(McpTokenRequest request, string? proof, CancellationToken cancellationToken)
    {
        Proofs.Add(proof);
        if (FailWith is { } code)
        {
            throw new McpTokenException(code);
        }

        Issued.Add(request);
        var expires = Now + TimeSpan.FromDays((int)request.Lifetime);
        var id = Guid.NewGuid();
        var mfaUntil = MfaUntilFor(request.Lifetime);
        Rows.Add(new McpTokenSummary(id, request.Name, "akmcp_TESTTO", request.ReadOnly, mfaUntil, Now, expires, null, null));
        return Task.FromResult(new McpTokenIssued(id, TokenText, "akmcp_TESTTO", expires, mfaUntil, request.ReadOnly));
    }

    public Task<IReadOnlyList<McpTokenSummary>> ListAsync(Guid? adminId, CancellationToken cancellationToken)
    {
        Listed.Add(adminId);
        return Task.FromResult<IReadOnlyList<McpTokenSummary>>([.. Rows]);
    }

    public Task RevokeAsync(Guid tokenId, CancellationToken cancellationToken)
    {
        Revoked.Add(tokenId);
        Rows.RemoveAll(r => r.Id == tokenId);
        return Task.CompletedTask;
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
}

/// <summary>An authorization that grants a fixed set of permissions.</summary>
internal sealed class FixedAuthorization(params string[] granted) : IAdminAuthorization
{
    public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.FromResult(granted.Contains(permission));

    public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default) =>
        granted.Contains(permission) ? Task.CompletedTask : throw new AdminForbiddenException(permission, AdminForbiddenReason.MissingPermission);
}

/// <summary>A bUnit context with the services of the admin shell that the token section uses.</summary>
public abstract class TokenUiContext : BunitContext, IAsyncLifetime
{
    internal FakeTokenService Tokens { get; } = new();

    internal ManualTime Time { get; } = new(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));

    protected IRenderedComponent<MudDialogProvider> Dialogs { get; private set; } = default!;

    internal void Setup(params string[] permissions)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton<TimeProvider>(Time);
        Services.AddSingleton(Options.Create(new AdminKitOptions()));
        Services.AddSingleton(new AdminPermissionsChanged(new AdminPermissionCache(Time), NullLogger<AdminPermissionsChanged>.Instance));
        Services.AddSingleton<IAdminAuthorization>(new FixedAuthorization(permissions));
        Services.AddSingleton<IMcpTokenService>(Tokens);
        Services.AddScoped<AdminDashboardTimeZone>();
        Services.AddScoped(sp => new AdminFormat(sp.GetRequiredService<AdminDashboardTimeZone>()));
        Services.AddScoped(sp => new AdminToast(sp.GetRequiredService<ISnackbar>(), sp.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<AdminKitStrings>>()));
        Services.AddScoped(sp => new AdminConfirmDialog(sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizer<AdminKitStrings>>()));
        Render<MudPopoverProvider>();
        Dialogs = Render<MudDialogProvider>();
    }

    internal McpTokenSummary Row(string name, bool readOnly = true) =>
        new(Guid.NewGuid(), name, "akmcp_ABCDEF", readOnly, Tokens.Now.AddHours(8), Tokens.Now.AddDays(-1), Tokens.Now.AddDays(6), null, "203.0.113.7");

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    // The MudBlazor services are only IAsyncDisposable.
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}
