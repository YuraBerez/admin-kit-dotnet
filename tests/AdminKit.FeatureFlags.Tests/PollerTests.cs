using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace AdminKit.FeatureFlags.Tests;

/// <summary>Plan 4.3 to 4.5: the poller, the read budget, the bound and the live options.</summary>
public sealed class PollerTests
{
    private static readonly FlagsSettings Settings = TestFlags.Settings(f => f.AddFlag("Checkout:NewFlow"));

    [Fact]
    public async Task Start_applies_the_overrides_and_each_interval_reads_again()
    {
        var rows = new List<FlagRow> { TestFlags.Row("Checkout:NewFlow", "true") };
        var reader = new FakeReader(_ => Task.FromResult<IReadOnlyList<FlagRow>>([.. rows]));
        var (root, provider) = TestFlags.Configuration();
        var time = new FakeTimeProvider();
        await using var poller = TestFlags.Poller(Settings, reader, provider, root, time);

        await poller.StartingAsync(CancellationToken.None);
        Assert.Equal("true", root["Checkout:NewFlow"]);

        rows[0] = TestFlags.Row("Checkout:NewFlow", "false", version: 2);
        time.Advance(Settings.ReloadInterval);
        await WaitUntilAsync(() => root["Checkout:NewFlow"] == "false");

        await poller.StoppingAsync(CancellationToken.None);
    }

    // A host disposes the poller as a singleton and as a hosted service.
    [Fact]
    public async Task The_poller_can_be_disposed_twice()
    {
        var (root, provider) = TestFlags.Configuration();
        var poller = TestFlags.Poller(Settings, new FakeReader(), provider, root, new FakeTimeProvider());
        await poller.StartingAsync(CancellationToken.None);

        await poller.DisposeAsync();
        await poller.DisposeAsync();
    }

    // FF3 with a fake clock: before the interval the old value, after it the new one.
    [Fact]
    public async Task A_change_applies_within_the_interval_and_not_before()
    {
        var rows = new List<FlagRow>();
        var reader = new FakeReader(_ => Task.FromResult<IReadOnlyList<FlagRow>>([.. rows]));
        var (root, provider) = TestFlags.Configuration(new Dictionary<string, string?> { ["Checkout:NewFlow"] = "false" });
        var time = new FakeTimeProvider();
        await using var poller = TestFlags.Poller(Settings, reader, provider, root, time);
        await poller.StartingAsync(CancellationToken.None);
        await WaitUntilAsync(() => reader.Calls >= 2);

        rows.Add(TestFlags.Row("Checkout:NewFlow", "true"));
        time.Advance(Settings.ReloadInterval - TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.Equal("false", root["Checkout:NewFlow"]);

        time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => root["Checkout:NewFlow"] == "true");
    }

    // FF12: an error keeps the last data.
    [Fact]
    public async Task A_read_error_keeps_the_last_values()
    {
        var fail = false;
        var reader = new FakeReader(_ => fail
            ? throw new InvalidOperationException("database down")
            : Task.FromResult<IReadOnlyList<FlagRow>>([TestFlags.Row("Checkout:NewFlow", "true")]));
        var (root, provider) = TestFlags.Configuration();
        var poller = TestFlags.Poller(Settings, reader, provider, root, new FakeTimeProvider());

        Assert.True(await poller.RefreshAsync(CancellationToken.None));
        fail = true;
        Assert.False(await poller.RefreshAsync(CancellationToken.None));
        Assert.False(await poller.RefreshAsync(CancellationToken.None));

        Assert.Equal("true", root["Checkout:NewFlow"]);
    }

    // FF28: the budget covers a read that never ends (pool wait or open), also when the reader ignores the token.
    [Fact]
    public async Task A_read_that_does_not_end_is_cancelled_at_the_budget()
    {
        var never = new TaskCompletionSource<IReadOnlyList<FlagRow>>();
        var reader = new FakeReader(_ => never.Task);
        var (root, provider) = TestFlags.Configuration();
        var time = new FakeTimeProvider();
        var poller = TestFlags.Poller(Settings, reader, provider, root, time);

        var refresh = poller.RefreshAsync(CancellationToken.None);
        await Task.Delay(20);
        Assert.False(refresh.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(5));

        Assert.False(await refresh.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    // Review #97: a reload listener of the host that throws (an options validation, an OnChange callback)
    // must not end the poll loop; the data is applied and the next interval polls again.
    [Fact]
    public async Task A_failing_reload_listener_does_not_stop_the_poll_loop()
    {
        var rows = new List<FlagRow>();
        var reader = new FakeReader(_ => Task.FromResult<IReadOnlyList<FlagRow>>([.. rows]));
        var (root, provider) = TestFlags.Configuration();
        var time = new FakeTimeProvider();
        using var listener = Microsoft.Extensions.Primitives.ChangeToken.OnChange(root.GetReloadToken, () => throw new InvalidOperationException("host listener"));
        await using var poller = TestFlags.Poller(Settings, reader, provider, root, time);
        await poller.StartingAsync(CancellationToken.None);
        await WaitUntilAsync(() => reader.Calls >= 2);

        rows.Add(TestFlags.Row("Checkout:NewFlow", "true"));
        Assert.True(await poller.RefreshAsync(CancellationToken.None));
        Assert.Equal("true", root["Checkout:NewFlow"]);

        rows[0] = TestFlags.Row("Checkout:NewFlow", "false", version: 2);
        time.Advance(Settings.ReloadInterval);
        await WaitUntilAsync(() => root["Checkout:NewFlow"] == "false");

        rows[0] = TestFlags.Row("Checkout:NewFlow", "true", version: 3);
        time.Advance(Settings.ReloadInterval);
        await WaitUntilAsync(() => root["Checkout:NewFlow"] == "true");
        await poller.StoppingAsync(CancellationToken.None);
    }

    // FF14
    [Fact]
    public async Task RequireInitialLoad_fails_the_start_when_the_first_read_fails()
    {
        var settings = TestFlags.Settings(f => { f.RequireInitialLoad = true; f.AddFlag("Checkout:NewFlow"); });
        var (root, provider) = TestFlags.Configuration();
        await using var poller = TestFlags.Poller(settings, new FakeReader(_ => throw new InvalidOperationException("down")), provider, root, new FakeTimeProvider());

        await Assert.ThrowsAsync<InvalidOperationException>(() => poller.StartingAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Without_RequireInitialLoad_the_start_goes_on_with_the_configuration_values()
    {
        var (root, provider) = TestFlags.Configuration(new Dictionary<string, string?> { ["Checkout:NewFlow"] = "false" });
        await using var poller = TestFlags.Poller(Settings, new FakeReader(_ => throw new InvalidOperationException("down")), provider, root, new FakeTimeProvider());

        await poller.StartingAsync(CancellationToken.None);

        Assert.Equal("false", root["Checkout:NewFlow"]);
    }

    [Fact]
    public async Task Start_problems_stop_the_start()
    {
        var settings = TestFlags.Settings(f => f.AddFlag("Ai:ApiKey"));
        var (root, provider) = TestFlags.Configuration();
        await using var poller = TestFlags.Poller(settings, new FakeReader(), provider, root, new FakeTimeProvider());

        await Assert.ThrowsAsync<OptionsValidationException>(() => poller.StartingAsync(CancellationToken.None));
    }

    // FF3: IOptionsMonitor, IOptionsSnapshot and the live IOptions see an override.
    [Fact]
    public void Live_options_show_the_current_value()
    {
        var (root, provider) = TestFlags.Configuration(new Dictionary<string, string?> { ["Checkout:NewFlow"] = "false" });
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(root);
        services.AddOptions<TestOptions>().BindConfiguration("Checkout");
        var flags = new AdminFeatureFlagsBuilder();
        flags.AddFlag("Checkout:NewFlow").AddLiveOptions<TestOptions>("Checkout");
        flags.RegisterServices(services);
        using var container = services.BuildServiceProvider();
        var options = container.GetRequiredService<IOptions<TestOptions>>();
        Assert.False(options.Value.NewFlow);

        provider.Set(new Dictionary<string, string> { ["Checkout:NewFlow"] = "true" });

        Assert.True(options.Value.NewFlow);
        Assert.True(container.GetRequiredService<IOptionsMonitor<TestOptions>>().CurrentValue.NewFlow);
        using var scope = container.CreateScope();
        Assert.True(scope.ServiceProvider.GetRequiredService<IOptionsSnapshot<TestOptions>>().Value.NewFlow);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
