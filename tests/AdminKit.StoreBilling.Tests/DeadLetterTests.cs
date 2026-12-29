using AdminKit.StoreBilling.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MudBlazor.Services;
using StoreBilling;

namespace AdminKit.StoreBilling.Tests;

/// <summary>A dead-letter store for the tests: it records each query and returns <see cref="Result"/>.</summary>
internal sealed class FakeDeadLetterStore(FakeDeadLetterSource source) : IAdminBillingDeadLetterStore
{
    public Task<AdminBillingDeadLetterList> ListAsync(AdminBillingDeadLetterQuery query, CancellationToken cancellationToken)
    {
        source.Queries.Add(query);
        return source.Result(query, cancellationToken);
    }
}

/// <summary>The shared state of the <see cref="FakeDeadLetterStore"/> instances of one test.</summary>
internal sealed class FakeDeadLetterSource
{
    public List<AdminBillingDeadLetterQuery> Queries { get; } = [];

    public Func<AdminBillingDeadLetterQuery, CancellationToken, Task<AdminBillingDeadLetterList>> Result { get; set; } =
        (q, _) => Task.FromResult(new AdminBillingDeadLetterList { Items = [.. Enumerable.Range(1, Math.Min(q.PageSize, 3)).Select(Letter)], TotalCount = 3 });

    public static AdminBillingDeadLetter Letter(int i) => new()
    {
        Id = $"dl-{i}",
        Store = i % 2 == 0 ? Store.GooglePlay : Store.AppStore,
        Environment = i == 1 ? StoreEnvironment.Sandbox : StoreEnvironment.Production,
        NotificationId = $"n-{i}",
        Kind = NotificationKind.SubscriptionRenewed,
        ReceivedAt = new DateTimeOffset(2026, 12, 1, 8, i, 0, TimeSpan.Zero),
        DeadLetteredAt = new DateTimeOffset(2026, 12, 1, 9, i, 0, TimeSpan.Zero),
        Attempts = 5,
        LastError = $"Timeout {i}",
    };
}

/// <summary>The dead-letter contract, the options, the module, the service and the page (docs/plans/subscriptions.md, sections 3, 6 and 9).</summary>
public sealed class DeadLetterTests : IAsyncDisposable
{
    private readonly FakeDeadLetterSource _source = new();
    private readonly FakeAuthorization _access = new("billing.read");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));
    private readonly ListLogger<BillingService> _logger = new();
    private ServiceProvider? _provider;

    [Fact]
    public void The_query_defaults_to_all_stores_and_25_rows()
    {
        var query = new AdminBillingDeadLetterQuery();

        Assert.Null(query.Store);
        Assert.Equal(0, query.PageIndex);
        Assert.Equal(25, query.PageSize);
    }

    [Fact]
    public void Without_UseDeadLetters_the_module_has_no_dead_letter_menu_item_and_no_store()
    {
        var builder = Configure(new AdminStoreBillingOptions().Build());

        Assert.DoesNotContain(builder.MenuItems, m => m.Page == typeof(DeadLettersPage));
        Assert.DoesNotContain(builder.Services, d => d.ServiceType == typeof(IAdminBillingDeadLetterStore));
    }

    [Fact]
    public void UseDeadLetters_registers_the_store_scoped_and_adds_the_menu_item()
    {
        var builder = Configure(new AdminStoreBillingOptions().UseDeadLetters<FakeDeadLetterStore>().Build());

        Assert.Contains(builder.Services, d => d.ServiceType == typeof(IAdminBillingDeadLetterStore) && d.ImplementationType == typeof(FakeDeadLetterStore) && d.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains((typeof(DeadLettersPage), "BillingDeadLettersTitle", (string?)"billing", 2), builder.MenuItems);
    }

    [Fact]
    public void UseDeadLetters_twice_is_refused()
    {
        var options = new AdminStoreBillingOptions().UseDeadLetters<FakeDeadLetterStore>();

        Assert.Throws<InvalidOperationException>(() => options.UseDeadLetters<FakeDeadLetterStore>());
    }

    [Fact]
    public async Task ListDeadLettersAsync_passes_the_filter_and_page_and_returns_the_rows()
    {
        var page = await Service().ListDeadLettersAsync(Store.AppStore, 2, 50, CancellationToken.None);

        var query = Assert.Single(_source.Queries);
        Assert.Equal(Store.AppStore, query.Store);
        Assert.Equal(2, query.PageIndex);
        Assert.Equal(50, query.PageSize);
        Assert.NotNull(page);
        Assert.Equal(["dl-1", "dl-2", "dl-3"], page.Items.Select(i => i.Id));
        Assert.Equal(3, page.TotalCount);
        Assert.Equal("Timeout 1", page.Items[0].LastError);
        Assert.Equal(["billing.read"], _access.Checks);
    }

    [Fact]
    public async Task Without_a_dead_letter_store_the_result_is_null()
    {
        Assert.Null(await Service(store: false).ListDeadLettersAsync(null, 0, 25, CancellationToken.None));
        Assert.Equal(["billing.read"], _access.Checks);
    }

    [Fact]
    public async Task Without_billing_read_the_store_is_not_called()
    {
        _access.Granted.Clear();

        await Assert.ThrowsAsync<AdminForbiddenException>(() => Service().ListDeadLettersAsync(null, 0, 25, CancellationToken.None));

        Assert.Empty(_source.Queries);
    }

    [Theory]
    [InlineData(-1, 25)]
    [InlineData(0, 0)]
    [InlineData(0, 101)]
    public async Task A_bad_page_is_refused(int pageIndex, int pageSize)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Service().ListDeadLettersAsync(null, pageIndex, pageSize, CancellationToken.None));

        Assert.Empty(_source.Queries);
    }

    [Fact]
    public async Task Items_without_a_valid_ID_are_skipped_and_extra_items_are_dropped_with_a_warning()
    {
        _source.Result = (_, _) => Task.FromResult(new AdminBillingDeadLetterList
        {
            Items =
            [
                FakeDeadLetterSource.Letter(1),
                new AdminBillingDeadLetter { Id = string.Empty, Store = Store.AppStore, ReceivedAt = _time.GetUtcNow() },
                null!,
                new AdminBillingDeadLetter { Id = new string('x', 201), Store = Store.AppStore, ReceivedAt = _time.GetUtcNow() },
                FakeDeadLetterSource.Letter(2),
                FakeDeadLetterSource.Letter(3),
            ],
            TotalCount = -1,
            HasMore = true,
        });

        var page = await Service().ListDeadLettersAsync(null, 0, 1, CancellationToken.None);

        Assert.NotNull(page);
        Assert.Equal(["dl-1"], page.Items.Select(i => i.Id));
        Assert.Null(page.TotalCount);
        Assert.True(page.HasMore);
        Assert.Contains(_logger.Entries, e => e.Id.Id == 1220 && e.Level == LogLevel.Warning);
        Assert.Contains(_logger.Entries, e => e.Id.Id == 1221 && e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task A_long_error_text_is_cut_to_2000_characters_and_never_logged()
    {
        var secret = new string('e', 2500);
        _source.Result = (_, _) => Task.FromResult(new AdminBillingDeadLetterList
        {
            Items = [new AdminBillingDeadLetter { Id = "dl-1", Store = Store.AppStore, ReceivedAt = _time.GetUtcNow(), LastError = secret }],
        });

        var page = await Service().ListDeadLettersAsync(null, 0, 25, CancellationToken.None);

        Assert.Equal(2000, page!.Items[0].LastError!.Length);
        Assert.DoesNotContain(_logger.Entries, e => e.Message.Contains("eeee", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_long_notification_ID_is_cut_to_200_characters()
    {
        _source.Result = (_, _) => Task.FromResult(new AdminBillingDeadLetterList
        {
            Items = [new AdminBillingDeadLetter { Id = "dl-1", Store = Store.AppStore, ReceivedAt = _time.GetUtcNow(), NotificationId = new string('n', 5000) }],
        });

        var page = await Service().ListDeadLettersAsync(null, 0, 25, CancellationToken.None);

        Assert.Equal(new string('n', AdminBillingDeadLetter.MaxIdLength), page!.Items[0].NotificationId);
    }

    [Fact]
    public async Task A_store_that_does_not_answer_in_time_fails_as_a_timeout()
    {
        var never = new TaskCompletionSource<AdminBillingDeadLetterList>();
        _source.Result = (_, _) => never.Task;
        var call = Service().ListDeadLettersAsync(null, 0, 25, CancellationToken.None);

        _time.Advance(TimeSpan.FromSeconds(5));

        var ex = await Assert.ThrowsAsync<BillingException>(() => call);
        Assert.True(ex.TimedOut);
        Assert.Equal("dead_letters.read", ex.Operation);
    }

    [Fact]
    public async Task A_store_failure_is_logged_and_thrown_as_a_billing_error()
    {
        _source.Result = (_, _) => Task.FromException<AdminBillingDeadLetterList>(new InvalidOperationException("boom"));

        var ex = await Assert.ThrowsAsync<BillingException>(() => Service().ListDeadLettersAsync(null, 0, 25, CancellationToken.None));

        Assert.False(ex.TimedOut);
        Assert.Contains(_logger.Entries, e => e.Id.Id == 1210 && e.Level == LogLevel.Error);
    }

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }
    }

    private static RecordingModuleBuilder Configure(BillingSettings settings)
    {
        var builder = new RecordingModuleBuilder("billing");
        new BillingModule(settings).Configure(builder);
        return builder;
    }

    private BillingService Service(bool store = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_source);
        if (store)
        {
            services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        }

        _provider = services.BuildServiceProvider();
        return new BillingService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _access,
            BillingTestKit.Settings(TimeSpan.FromSeconds(5)),
            _provider.GetRequiredService<IServiceProviderIsService>(),
            new FakeUnitOfWork(),
            new FakeAuditLog(),
            new FakeAdminContext(),
            _time,
            _logger);
    }
}

/// <summary>The dead-letter page: table, filter, paging, not-set-up and error states (plan section 6).</summary>
public sealed class DeadLettersPageTests : BunitContext, IAsyncLifetime
{
    private readonly FakeDeadLetterSource _source = new();

    public DeadLettersPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton(_source);
        Services.AddSingleton<IAdminAuthorization>(new FakeAuthorization("billing.read"));
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero)));
        Services.AddSingleton(BillingTestKit.Settings(TimeSpan.FromSeconds(5)));
        Services.AddSingleton<IAdminUnitOfWork>(new FakeUnitOfWork());
        Services.AddSingleton<IAdminAuditLog>(new FakeAuditLog());
        Services.AddSingleton<IAdminContext>(new FakeAdminContext());
        Services.AddScoped<BillingService>();
    }

    [Fact]
    public void The_page_shows_one_row_per_dead_letter_with_its_columns()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();

        var page = Render<DeadLettersPage>();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".adminkit-billing-dead-letter").Count));
        var first = page.FindAll(".adminkit-billing-dead-letters tbody tr")[0];
        Assert.Equal("dl-1", first.QuerySelector(".adminkit-billing-dead-letter")!.GetAttribute("data-id"));
        Assert.Contains("AppStore", first.TextContent, StringComparison.Ordinal);
        Assert.Contains("Sandbox", first.TextContent, StringComparison.Ordinal);
        Assert.Contains("SubscriptionRenewed", first.TextContent, StringComparison.Ordinal);
        Assert.Contains("n-1", first.TextContent, StringComparison.Ordinal);
        Assert.Contains("2026-12-01 08:01 UTC", first.TextContent, StringComparison.Ordinal);
        Assert.Contains("2026-12-01 09:01 UTC", first.TextContent, StringComparison.Ordinal);
        Assert.Contains("Timeout 1", first.TextContent, StringComparison.Ordinal);
        Assert.Contains("requeue", page.Find(".adminkit-billing-dead-letters-hint").TextContent, StringComparison.Ordinal);
        Assert.Contains("of 3", page.Find(".adminkit-pager-range").TextContent, StringComparison.Ordinal);
        Assert.True(page.Find(".adminkit-pager-next").HasAttribute("disabled"));
    }

    [Fact]
    public void Error_text_is_plain_text()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        _source.Result = (_, _) => Task.FromResult(new AdminBillingDeadLetterList
        {
            Items = [new AdminBillingDeadLetter { Id = "dl-x", Store = Store.Stripe, ReceivedAt = DateTimeOffset.UnixEpoch, LastError = "<b>bad</b>" }],
        });

        var page = Render<DeadLettersPage>();

        page.WaitForAssertion(() => Assert.Contains("&lt;b&gt;bad&lt;/b&gt;", page.Find(".adminkit-billing-dead-letters tbody tr").InnerHtml, StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_queue_shows_the_empty_text()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        _source.Result = (_, _) => Task.FromResult(new AdminBillingDeadLetterList { Items = [] });

        var page = Render<DeadLettersPage>();

        page.WaitForAssertion(() => page.Find(".adminkit-empty"));
        Assert.Empty(page.FindAll(".adminkit-billing-dead-letter"));
    }

    [Fact]
    public void Without_a_dead_letter_store_the_page_says_that_dead_letters_are_not_set_up()
    {
        var page = Render<DeadLettersPage>();

        page.WaitForAssertion(() => Assert.Contains("Dead letters are not set up.", page.Find(".adminkit-billing-not-set-up").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll(".adminkit-billing-dead-letters"));
    }

    [Fact]
    public void Without_a_total_count_the_page_uses_HasMore_and_the_next_button_loads_the_next_page()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        _source.Result = (q, _) => Task.FromResult(new AdminBillingDeadLetterList { Items = [FakeDeadLetterSource.Letter(q.PageIndex + 1)], HasMore = q.PageIndex == 0 });

        var page = Render<DeadLettersPage>();

        page.WaitForAssertion(() => Assert.Equal("dl-1", page.Find(".adminkit-billing-dead-letter").GetAttribute("data-id")));
        Assert.True(page.Find(".adminkit-pager-previous").HasAttribute("disabled"));
        page.Find(".adminkit-pager-next").Click();

        page.WaitForAssertion(() => Assert.Equal("dl-2", page.Find(".adminkit-billing-dead-letter").GetAttribute("data-id")));
        Assert.True(page.Find(".adminkit-pager-next").HasAttribute("disabled"));
        Assert.Equal([0, 1], _source.Queries.Select(q => q.PageIndex));

        page.Find(".adminkit-pager-previous").Click();
        page.WaitForAssertion(() => Assert.Equal("dl-1", page.Find(".adminkit-billing-dead-letter").GetAttribute("data-id")));
    }

    [Fact]
    public void A_total_count_gives_page_N_of_M_and_the_next_button()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        _source.Result = (q, _) => Task.FromResult(new AdminBillingDeadLetterList { Items = [FakeDeadLetterSource.Letter(1)], TotalCount = 60 });

        var page = Render<DeadLettersPage>();

        page.WaitForAssertion(() => Assert.Contains("of 60", page.Find(".adminkit-pager-range").TextContent, StringComparison.Ordinal));
        Assert.False(page.Find(".adminkit-pager-next").HasAttribute("disabled"));
    }

    [Fact]
    public async Task The_store_filter_loads_the_first_page_again()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        _source.Result = (q, _) => Task.FromResult(new AdminBillingDeadLetterList { Items = [FakeDeadLetterSource.Letter(1)], HasMore = true });
        var page = Render<DeadLettersPage>();
        page.WaitForAssertion(() => page.Find(".adminkit-billing-dead-letter"));
        page.Find(".adminkit-pager-next").Click();
        page.WaitForAssertion(() => Assert.Equal(2, _source.Queries.Count));

        await page.InvokeAsync(() => page.Instance.StoreChangedAsync(Store.GooglePlay));
        page.WaitForAssertion(() => Assert.Equal(3, _source.Queries.Count));

        Assert.Equal(Store.GooglePlay, _source.Queries[2].Store);
        Assert.Equal(0, _source.Queries[2].PageIndex);
    }

    [Fact]
    public void A_failed_read_shows_the_error_with_retry()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        var calls = 0;
        _source.Result = (_, _) => ++calls == 1
            ? Task.FromException<AdminBillingDeadLetterList>(new InvalidOperationException("boom"))
            : Task.FromResult(new AdminBillingDeadLetterList { Items = [FakeDeadLetterSource.Letter(1)] });

        var page = Render<DeadLettersPage>();

        page.WaitForAssertion(() => page.Find(".adminkit-billing-error"));
        page.Find("[data-action='billing-retry']").Click();
        page.WaitForAssertion(() => page.Find(".adminkit-billing-dead-letter"));
    }

    [Fact]
    public async Task A_superseded_load_that_fails_does_not_end_the_circuit_or_show_its_error()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        var first = new TaskCompletionSource<AdminBillingDeadLetterList>();
        _source.Result = (q, _) => q.Store is null
            ? first.Task
            : Task.FromResult(new AdminBillingDeadLetterList { Items = [FakeDeadLetterSource.Letter(2)] });
        var page = Render<DeadLettersPage>();
        page.WaitForAssertion(() => Assert.Single(_source.Queries));

        // The first load fails (not with a cancel); its page continuation runs after a newer load started.
        await page.InvokeAsync(async () =>
        {
            first.SetException(new InvalidOperationException("The query was stopped."));
            await page.Instance.StoreChangedAsync(Store.GooglePlay);
        });

        page.WaitForAssertion(() => Assert.Equal("dl-2", page.Find(".adminkit-billing-dead-letter").GetAttribute("data-id")));
        Assert.Empty(page.FindAll(".adminkit-billing-error"));
    }

    [Fact]
    public void Without_billing_read_the_page_shows_the_forbidden_text()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        Services.AddSingleton<IAdminAuthorization>(new FakeAuthorization());

        var page = Render<DeadLettersPage>();

        page.WaitForAssertion(() => page.Find(".adminkit-billing-error"));
        Assert.Empty(page.FindAll("[data-action='billing-retry']"));
        Assert.Empty(_source.Queries);
    }

    [Fact]
    public void The_page_has_no_mud_spacing_classes_and_no_plain_mud_button()
    {
        Services.AddScoped<IAdminBillingDeadLetterStore, FakeDeadLetterStore>();
        var page = Render<DeadLettersPage>();
        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll(".adminkit-billing-dead-letter").Count));

        // Classes on the elements that the page writes (they have an adminkit- class), not on MudBlazor's own markup.
        var offenders = page.FindAll("[class]")
            .Where(e => e.ClassList.Any(c => c.StartsWith("adminkit-", StringComparison.Ordinal)))
            .SelectMany(e => e.ClassList)
            .Where(c => System.Text.RegularExpressions.Regex.IsMatch(c, @"^(m|p)[atrblxy]?-\d$|^(d-(none|flex|sm-flex)|align-center|flex-wrap)$"))
            .Distinct();
        Assert.Empty(offenders);
        Assert.Empty(page.FindAll("button.mud-button-root:not(.mud-icon-button):not(.adminkit-button)"));
        Assert.Empty(page.FindAll(".mud-paper-outlined"));
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are only IAsyncDisposable.
    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();
}
