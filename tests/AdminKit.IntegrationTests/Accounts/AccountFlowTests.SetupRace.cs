using System.Net;
using AdminKit.Auth;
using AdminKit.Data;
using AdminKit.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AdminKit.IntegrationTests.Accounts;

public sealed partial class AccountFlowTests
{
    [Fact]
    public async Task Setup_is_404_also_when_the_super_admin_check_completes_at_once()
    {
        // The check of an active SuperAdmin usually waits for the database, so the page renders
        // before it calls NotFound. Here it completes at once (an outer unit and an answer that
        // does not wait): NotFound runs in the first render, and the page must still answer 404.
        await using var host = await SignInHost.CreateAsync(postgres, services: s =>
        {
            s.RemoveAll<IAdminSuperAdminRole>();
            s.AddSingleton<IAdminSuperAdminRole, ActiveSuperAdmin>();
            s.AddSingleton<IStartupFilter, RequestInOneUnit>();
        });
        using var browser = host.NewBrowser();

        using var get = await browser.GetAsync("/admin/setup");

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
    }

    [Fact]
    public async Task Setup_is_404_when_a_super_admin_appears_between_the_page_check_and_the_setup()
    {
        // The page finds no SuperAdmin, the setup in its locked unit finds one: the submit calls
        // NotFound after the form changed to the hidden one, and the answer is still 404.
        await using var host = await SignInHost.CreateAsync(postgres, services: s =>
        {
            s.RemoveAll<IAdminSuperAdminRole>();
            s.AddSingleton<IAdminSuperAdminRole, SuperAdminAfterTheLock>();
        });
        using var browser = host.NewBrowser();

        using var post = await browser.SubmitAsync(
            "/admin/setup",
            ("Token", AdminSecrets.CreateToken().Token),
            ("Email", "first@example.com"),
            ("DisplayName", "First"),
            ("Password", NewPassword),
            ("PasswordAgain", NewPassword));

        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    [Fact]
    public async Task Setup_is_404_when_a_super_admin_appears_and_the_setup_completes_at_once()
    {
        // As above, but the setup completes at once (an outer unit and answers that do not wait),
        // so the submit handler and its NotFound run inside the batch of the event dispatch. The
        // page render and the NotFound render then share one batch: the page must not add a named
        // form there, else the renderer throws for the disposed page.
        await using var host = await SignInHost.CreateAsync(postgres, services: s =>
        {
            s.RemoveAll<IAdminSuperAdminRole>();
            s.AddSingleton<IAdminSuperAdminRole, SuperAdminAfterTheLock>();
            s.AddSingleton<IStartupFilter, RequestInOneUnit>();
        });
        using var browser = host.NewBrowser();

        using var post = await browser.SubmitAsync(
            "/admin/setup",
            ("Token", AdminSecrets.CreateToken().Token),
            ("Email", "first@example.com"),
            ("DisplayName", "First"),
            ("Password", NewPassword),
            ("PasswordAgain", NewPassword));

        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
    }

    /// <summary>No active SuperAdmin until the setup locks the role row; then one exists.</summary>
    private sealed class SuperAdminAfterTheLock : IAdminSuperAdminRole
    {
        private volatile bool _locked;

        public Task AssignAsync(Guid adminId, string assignedBy, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> AnyActiveAsync(CancellationToken cancellationToken) => Task.FromResult(_locked);

        public Task LockAsync(CancellationToken cancellationToken)
        {
            _locked = true;
            return Task.CompletedTask;
        }
    }

    /// <summary>An active SuperAdmin exists; the answer does not wait.</summary>
    private sealed class ActiveSuperAdmin : IAdminSuperAdminRole
    {
        public Task AssignAsync(Guid adminId, string assignedBy, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> AnyActiveAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public Task LockAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Runs each request in one unit of work, so a unit in the page joins it and does not wait.</summary>
    private sealed class RequestInOneUnit(AdminUnitOfWork unitOfWork) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, request) => unitOfWork.ExecuteAsync(async _ =>
            {
                await request(context);
                return true;
            }, context.RequestAborted));
            next(app);
        };
    }
}
