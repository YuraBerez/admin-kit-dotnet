using AdminKit.Audit;
using AdminKit.Authorization;
using AdminKit.Modules;
using AdminKit.Security;
using AdminKit.Tests.Modules;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Authorization;

public sealed class StartValidationTests
{
    [Fact]
    public void A_bad_module_permission_and_page_fail_the_options_validation_with_every_error()
    {
        // V18 (merged scanner) and V1/V4 (catalog) in one exception. Module "t" owns the /t/ pages of this assembly.
        var builder = AdminKit()
            .AddModule(new LambdaModule("test", b =>
            {
                foreach (var p in EvaluatorKit.TestPermissions)
                {
                    b.AddPermission(p.Name, p.Description, p.GrantTo, p.Sensitive);
                }
            }))
            .AddModule(new LambdaModule("t", b => b.AddPermission("Bad", "x", AdminBuiltInRoles.None).AddPages(typeof(ReadPage).Assembly)))
            .AddModule(new LambdaModule("login"));
        using var provider = builder.Services.BuildServiceProvider();

        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<AdminKitOptions>>().Value);

        Assert.Contains(ex.Failures, f => f.Contains("'Bad' is not valid", StringComparison.Ordinal));
        Assert.Contains(ex.Failures, f => f.Contains(typeof(NoRulePage).FullName!, StringComparison.Ordinal) && f.Contains("has no [AdminPermission", StringComparison.Ordinal));
        Assert.Contains(ex.Failures, f => f.Contains(typeof(ModuleAnyAdminPage).FullName!, StringComparison.Ordinal));
        Assert.Contains(ex.Failures, f => f.Contains("the module ID 'login' is reserved", StringComparison.Ordinal));
    }

    [Fact]
    public void The_registry_without_a_module_is_valid_and_the_services_resolve()
    {
        using var provider = AdminKit().Services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IOptions<AdminKitOptions>>().Value);
        Assert.Empty(provider.GetRequiredService<AdminPermissionRegistry>().Errors);
        Assert.Empty(provider.GetRequiredService<AdminModuleCatalog>().Errors);
        using var scope = provider.CreateScope();
        Assert.IsType<AdminAuthorization>(scope.ServiceProvider.GetRequiredService<IAdminAuthorization>());
    }

    [Fact]
    public async Task V19_the_AdminKit_registrations_pass()
    {
        using var provider = AdminKit().Services.BuildServiceProvider();

        Assert.Empty(await AdminSecurityServicesCheck.CheckAsync(provider));
    }

    [Fact]
    public async Task V19_a_module_that_replaces_a_security_service_fails_with_the_service_and_the_found_type()
    {
        var builder = AdminKit().AddModule(new LambdaModule("shop", b =>
        {
            b.Services.AddScoped<IAdminAuthorization, AllowAll>();
            b.Services.Replace(ServiceDescriptor.Scoped<IAdminAuditLog, NoAudit>());
            b.Services.AddScoped<IAdminContext>(sp => sp.GetRequiredService<FakeContext>());
            b.Services.AddScoped<FakeContext>();
        }));
        using var provider = builder.Services.BuildServiceProvider();

        var errors = await AdminSecurityServicesCheck.CheckAsync(provider);

        Assert.Contains(errors, e => e.Contains(typeof(IAdminAuthorization).FullName!, StringComparison.Ordinal) && e.Contains(typeof(AllowAll).FullName!, StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains(typeof(IAdminAuditLog).FullName!, StringComparison.Ordinal) && e.Contains(typeof(NoAudit).FullName!, StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains(typeof(IAdminContext).FullName!, StringComparison.Ordinal) && e.Contains(typeof(FakeContext).FullName!, StringComparison.Ordinal));
        Assert.Equal(3, errors.Count);
    }

    [Fact]
    public async Task V19_a_changed_AdminKit_policy_fails()
    {
        var builder = AdminKit().AddModule(new LambdaModule("shop", b =>
            b.Services.AddAuthorization(o => o.AddPolicy(AdminKitAuthentication.Policy, p => p.RequireAssertion(_ => true)))));
        using var provider = builder.Services.BuildServiceProvider();

        var error = Assert.Single(await AdminSecurityServicesCheck.CheckAsync(provider));

        Assert.Contains($"policy '{AdminKitAuthentication.Policy}' was changed", error, StringComparison.Ordinal);
    }

    private static AdminKitBuilder AdminKit()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        return services.AddAdminKit(o => { o.UsePostgreSql("Host=localhost;Database=unused"); o.TotpIssuer = "Example Admin"; });
    }

    private sealed class AllowAll : IAdminAuthorization
    {
        public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoAudit : IAdminAuditLog
    {
        public Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken = default) =>
            call(cancellationToken);

        public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> call, Func<T, AdminAuditResult> map, CancellationToken cancellationToken = default) =>
            call(cancellationToken);
    }

    private sealed class FakeContext : IAdminContext
    {
        public AdminActor Actor => AdminActor.System("test");

        public System.Net.IPAddress? RemoteIp => null;

        public bool IsMfaSession => true;

        public string CorrelationId => "test";
    }
}
