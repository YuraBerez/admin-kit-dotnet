using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using AdminKit.Tests.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AdminKit.Tests.Shell;

public sealed class AdminUserTabsTests : ShellTestContext
{
    private static readonly AdminUserRef Customer = new("customer", "42");
    private readonly Guid _admin = Guid.NewGuid();
    private readonly ListLogger<AdminSlot> _log = new();
    private readonly SlotInstances _instances = new();

    public AdminUserTabsTests()
    {
        AdminState.Set(Principals.Admin(_admin));
        Grants.Custom(_admin, EvaluatorKit.Read);
        Services.AddSingleton<ILogger<AdminSlot>>(_log);
        Services.AddSingleton(_instances);
    }

    [Fact]
    public void Shows_the_tabs_of_the_user_type_and_the_permission_in_order()
    {
        UseTabs(b => b
            .AddUserTab<CustomerOnlyTab>("Customer data", EvaluatorKit.Read, "customer", order: 2)
            .AddUserTab<OrdersTab>("Orders", EvaluatorKit.Read, order: 1)
            .AddUserTab<NotesTab>("Supplier notes", EvaluatorKit.Read, "supplier")
            .AddUserTab<SecretTab>("Secret", EvaluatorKit.Secret));

        var tabs = Render(Customer);

        Assert.Equal(["Orders", "Customer data"], Headers(tabs));
        Assert.DoesNotContain("Secret", tabs.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Supplier", tabs.Markup, StringComparison.Ordinal);
        Assert.Equal(0, _instances[typeof(SecretTab)]);
        Assert.Equal(0, _instances[typeof(NotesTab)]);
    }

    [Fact]
    public void Only_the_selected_tab_is_created_and_gets_the_user()
    {
        UseTabs(b => b.AddUserTab<OrdersTab>("Orders", EvaluatorKit.Read, order: 1).AddUserTab<NotesTab>("Notes", EvaluatorKit.Read, order: 2));

        var tabs = Render(Customer);

        Assert.Equal("OrdersTab customer/42", tabs.Find("p.slot").TextContent);
        Assert.Equal(1, _instances[typeof(OrdersTab)]);
        Assert.Equal(0, _instances[typeof(NotesTab)]);

        tabs.FindAll(".mud-tab")[1].Click();

        tabs.WaitForAssertion(() => Assert.Equal("NotesTab customer/42", tabs.Find("p.slot").TextContent));
        Assert.Single(tabs.FindAll("p.slot"));
        Assert.Equal(1, _instances[typeof(NotesTab)]);
    }

    [Fact]
    public void Without_a_visible_tab_it_renders_nothing()
    {
        UseTabs(b => b.AddUserTab<SecretTab>("Secret", EvaluatorKit.Secret).AddUserTab<NotesTab>("Notes", EvaluatorKit.Read, "supplier"));

        var tabs = Render(Customer);

        Assert.Equal(string.Empty, tabs.Markup.Trim());
    }

    [Fact]
    public void A_throwing_tab_is_contained_and_the_other_tabs_still_work()
    {
        UseTabs(b => b.AddUserTab<ThrowingTab>("Broken", EvaluatorKit.Read, order: 0).AddUserTab<OrdersTab>("Orders", EvaluatorKit.Read, order: 1));

        var tabs = Render(Customer);

        Assert.Contains("This part could not be shown.", tabs.Find(".adminkit-slot-error").TextContent, StringComparison.Ordinal);
        Assert.Equal(["Broken", "Orders"], Headers(tabs));
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("'test'", StringComparison.Ordinal) && e.Message.Contains(typeof(ThrowingTab).FullName!, StringComparison.Ordinal));

        tabs.FindAll(".mud-tab")[1].Click();

        tabs.WaitForAssertion(() => Assert.Equal("OrdersTab customer/42", tabs.Find("p.slot").TextContent));
        Assert.Empty(tabs.FindAll(".adminkit-slot-error"));
    }

    [Fact]
    public void A_denied_tab_shows_the_access_text_and_not_the_error_text()
    {
        UseTabs(b => b.AddUserTab<ForbiddenTab>("Denied", EvaluatorKit.Read));

        var tabs = Render(Customer);

        Assert.Equal("You do not have the permission for this action.", tabs.Find(".adminkit-forbidden").TextContent.Trim());
        Assert.Empty(tabs.FindAll(".adminkit-slot-error"));
        Assert.DoesNotContain(_log.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public void A_tab_goes_after_a_role_change_that_removes_its_permission()
    {
        UseTabs(b => b.AddUserTab<OrdersTab>("Orders", EvaluatorKit.Read));
        var tabs = Render(Customer);
        Assert.Equal(["Orders"], Headers(tabs));

        Grants.Clear(_admin);
        PublishRoleChange();

        tabs.WaitForAssertion(() => Assert.Equal(string.Empty, tabs.Markup.Trim()));
    }

    private static IEnumerable<string> Headers(IRenderedComponent<AdminUserTabs> tabs) => tabs.FindAll(".mud-tab").Select(t => t.TextContent.Trim());

    private IRenderedComponent<AdminUserTabs> Render(AdminUserRef user) => Render<AdminUserTabs>(p => p.Add(t => t.User, user));

    private void UseTabs(Action<IAdminModuleBuilder> configure) => Services.AddSingleton(SlotKit.Catalog(configure));
}
