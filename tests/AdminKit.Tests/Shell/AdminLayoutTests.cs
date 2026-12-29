using AdminKit.Shell;
using AdminKit.Tests.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Tests.Shell;

public sealed class AdminLayoutTests : ShellTestContext
{
    public AdminLayoutTests() => AdminState.Set(Principals.Admin(Guid.NewGuid()));

    [Theory]
    [InlineData(AdminForbiddenReason.MissingPermission, "You do not have the permission for this action.")]
    [InlineData(AdminForbiddenReason.MfaRequired, "This action needs a session with two-factor sign-in.")]
    public void A_denied_action_shows_a_message_and_keeps_the_layout(AdminForbiddenReason reason, string text)
    {
        var layout = Render<LayoutView>(p => p
            .Add(l => l.Layout, typeof(AdminLayout))
            .Add(l => l.ChildContent, (RenderFragment)(b =>
            {
                b.OpenComponent<ThrowingButton>(0);
                b.AddComponentParameter(1, nameof(ThrowingButton.Reason), reason);
                b.CloseComponent();
            })));

        layout.Find("button.throw").Click();

        Assert.Equal(text, layout.Find(".adminkit-forbidden").TextContent.Trim());
        Assert.Equal("AdminKit", layout.Find(".adminkit-product").TextContent.Trim());
    }

    [Fact]
    public void The_app_bar_shows_the_host_product_name_and_logo()
    {
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AdminKitOptions
        {
            TotpIssuer = "Example Admin",
            ProductName = "Acme Admin",
            LogoUrl = "/brand/logo.svg",
        }));

        var layout = RenderThrowing(AdminForbiddenReason.MissingPermission);

        Assert.Equal("Acme Admin", layout.Find(".adminkit-product").TextContent.Trim());
        var logo = layout.Find("img.adminkit-logo");
        Assert.Equal("/brand/logo.svg", logo.GetAttribute("src"));
        Assert.Equal(string.Empty, logo.GetAttribute("alt"));
    }

    [Fact]
    public void The_theme_has_the_brand_colour_in_light_mode_and_a_dark_palette_for_the_system_setting()
    {
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AdminKitOptions
        {
            TotpIssuer = "Example Admin",
            PrimaryColor = "#0F766E",
        }));
        var theme = new AdminTheme("#0F766E");

        var layout = RenderThrowing(AdminForbiddenReason.MissingPermission);

        var light = layout.Find("style.mud-theme-provider").TextContent;
        Assert.Contains("--mud-palette-primary: rgba(15,118,110,1);", light, StringComparison.Ordinal);
        Assert.Contains("--mud-palette-appbar-background: rgba(255,255,255,1);", light, StringComparison.Ordinal);
        var dark = layout.Find("style.adminkit-dark-theme").TextContent;
        Assert.StartsWith("@media (prefers-color-scheme: dark){:root:not([data-theme=\"light\"]){", dark, StringComparison.Ordinal);
        Assert.Contains(":root[data-theme=\"dark\"]{", dark, StringComparison.Ordinal);
        Assert.Contains("--mud-palette-primary: " + Rgba(theme.DarkPrimary) + ";", dark, StringComparison.Ordinal);
        Assert.Contains("--mud-palette-surface: rgba(24,24,27,1);", dark, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_logo_url_the_app_bar_has_no_image()
    {
        var layout = RenderThrowing(AdminForbiddenReason.MissingPermission);

        Assert.Empty(layout.FindAll("img.adminkit-logo"));
    }

    [Fact]
    public void A_missing_two_factor_step_sends_the_browser_to_the_step_up_page_with_this_page_as_the_return_url()
    {
        var navigation = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        navigation.NavigateTo("admins/123");
        var layout = RenderThrowing(AdminForbiddenReason.MfaRequired);

        layout.Find("button.throw").Click();

        Assert.EndsWith("/step-up?ReturnUrl=" + Uri.EscapeDataString("/admins/123"), navigation.Uri, StringComparison.Ordinal);
        Assert.Empty(layout.FindAll(".adminkit-forbidden-signout"));
    }

    [Fact]
    public void A_missing_permission_has_no_two_factor_hint()
    {
        var layout = RenderThrowing(AdminForbiddenReason.MissingPermission);

        layout.Find("button.throw").Click();

        Assert.Empty(layout.FindAll(".adminkit-forbidden-mfa"));
        Assert.Empty(layout.FindAll(".adminkit-forbidden-signout"));
    }

    [Fact]
    public void A_denied_action_asks_the_route_view_to_check_the_page_again()
    {
        var requests = 0;
        Services.GetRequiredService<AdminPageCheck>().Requested += (_, _) => requests++;
        var layout = RenderThrowing(AdminForbiddenReason.MissingPermission);

        layout.Find("button.throw").Click();

        Assert.Equal(1, requests);
    }

    [Fact]
    public void Another_error_does_not_check_the_page_again()
    {
        var requests = 0;
        Services.GetRequiredService<AdminPageCheck>().Requested += (_, _) => requests++;
        var layout = Render<LayoutView>(p => p
            .Add(l => l.Layout, typeof(AdminLayout))
            .Add(l => l.ChildContent, (RenderFragment)(b =>
            {
                b.OpenComponent<ThrowingButton>(0);
                b.AddComponentParameter(1, nameof(ThrowingButton.Other), true);
                b.CloseComponent();
            })));

        layout.Find("button.throw").Click();

        Assert.Equal(0, requests);
    }

    private static string Rgba(string hex) =>
        $"rgba({Convert.ToInt32(hex[1..3], 16)},{Convert.ToInt32(hex[3..5], 16)},{Convert.ToInt32(hex[5..7], 16)},1)";

    private IRenderedComponent<LayoutView> RenderThrowing(AdminForbiddenReason reason) =>
        Render<LayoutView>(p => p
            .Add(l => l.Layout, typeof(AdminLayout))
            .Add(l => l.ChildContent, (RenderFragment)(b =>
            {
                b.OpenComponent<ThrowingButton>(0);
                b.AddComponentParameter(1, nameof(ThrowingButton.Reason), reason);
                b.CloseComponent();
            })));

    [Fact]
    public void Another_error_shows_the_reference_and_no_exception_text_and_try_again_recovers()
    {
        var layout = Render<LayoutView>(p => p
            .Add(l => l.Layout, typeof(AdminLayout))
            .Add(l => l.ChildContent, (RenderFragment)(b =>
            {
                b.OpenComponent<ThrowingButton>(0);
                b.AddComponentParameter(1, nameof(ThrowingButton.Other), true);
                b.CloseComponent();
            })));

        layout.Find("button.throw").Click();

        var reference = Services.GetRequiredService<IAdminContext>().CorrelationId;
        Assert.Contains(reference, layout.Find(".adminkit-state-reference").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("secret exception detail", layout.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(layout.FindAll("a.adminkit-button-quiet"));

        layout.Find(".adminkit-state-error button").Click();

        Assert.Empty(layout.FindAll(".adminkit-state-error"));
        Assert.NotEmpty(layout.FindAll("button.throw"));
    }

    [Fact]
    public void The_layout_has_the_dialog_and_snackbar_providers()
    {
        var layout = RenderThrowing(AdminForbiddenReason.MissingPermission);

        Assert.NotNull(layout.FindComponent<MudBlazor.MudSnackbarProvider>());
        Assert.NotNull(layout.FindComponent<MudBlazor.MudDialogProvider>());
    }

    [Fact]
    public void Another_error_shows_the_general_error()
    {
        var layout = Render<LayoutView>(p => p
            .Add(l => l.Layout, typeof(AdminLayout))
            .Add(l => l.ChildContent, (RenderFragment)(b =>
            {
                b.OpenComponent<ThrowingButton>(0);
                b.AddComponentParameter(1, nameof(ThrowingButton.Other), true);
                b.CloseComponent();
            })));

        layout.Find("button.throw").Click();

        Assert.Empty(layout.FindAll(".adminkit-forbidden"));
        Assert.Contains("mud-alert-text-error", layout.Markup, StringComparison.Ordinal);
    }

    /// <summary>A button whose handler throws, as a page action without a check of its own.</summary>
    public sealed class ThrowingButton : ComponentBase
    {
        [Parameter]
        public AdminForbiddenReason Reason { get; set; }

        [Parameter]
        public bool Other { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            builder.OpenElement(0, "button");
            builder.AddAttribute(1, "class", "throw");
            builder.AddAttribute(2, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, Throw));
            builder.CloseElement();
        }

        private void Throw() => throw (Other ? new InvalidOperationException("secret exception detail") : new AdminForbiddenException("test.write", Reason));
    }
}
