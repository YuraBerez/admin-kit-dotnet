using System.Reflection;
using AdminKit.Accounts;
using AdminKit.Components;
using AdminKit.Mcp.Pages;
using AdminKit.Mcp.Tokens;
using AngleSharp.Dom;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace AdminKit.Mcp.Tests.Ui;

public sealed class TokenSectionTests : TokenUiContext
{
    private const string Sentence = "This token stops when you change or reset your password, sign out everywhere, get a role change, are deactivated or reactivated, reset or re-enroll two-factor authentication, or make new recovery codes. A normal sign-out does not stop it.";

    private IRenderedComponent<McpTokensSection> Own(params string[] permissions)
    {
        Setup(permissions.Length == 0 ? [McpPermissions.Use] : permissions);
        return Render<McpTokensSection>();
    }

    private IElement Open(IRenderedComponent<McpTokensSection> section)
    {
        section.WaitForElement("[data-mcp-action=create]").Click();
        return Dialogs.WaitForElement("[data-mcp-dialog=form]");
    }

    [Fact]
    public void The_own_section_lists_the_tokens_with_every_column_and_a_revoke_button()
    {
        Setup(McpPermissions.Use);
        Tokens.Rows.Add(Row("laptop agent"));
        Tokens.Rows.Add(Row("writer", readOnly: false));

        var section = Render<McpTokensSection>();

        var rows = section.WaitForElements("tbody tr");
        Assert.Equal(2, rows.Count);
        var headers = section.FindAll("thead th").Select(h => h.TextContent.Trim()).ToList();
        foreach (var title in new[] { "Name", "Token start", "Access", "Two-factor until", "Created", "Expires", "Last used", "Last IP" })
        {
            Assert.Contains(title, headers);
        }

        Assert.Contains("laptop agent", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("akmcp_ABCDEF", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Read only", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Read and write", rows[1].TextContent, StringComparison.Ordinal);
        Assert.Contains("203.0.113.7", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Never", rows[0].TextContent, StringComparison.Ordinal);
        Assert.All(rows, r => Assert.Single(r.QuerySelectorAll("[data-mcp-action=revoke]")));
        Assert.Equal([(Guid?)null], Tokens.Listed.Distinct());
    }

    [Fact]
    public void An_empty_list_says_so()
    {
        var section = Own();

        Assert.Contains("You have no usable MCP tokens.", section.WaitForElement("[data-mcp-section=own]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_create_dialog_has_read_only_on_seven_days_and_the_exact_stop_sentence()
    {
        var section = Own();

        var form = Open(section);

        Assert.Equal(Sentence, form.QuerySelector("[data-mcp-stops]")!.TextContent.Trim());
        Assert.True(Dialogs.Find("input[data-mcp-field=read-only]").HasAttribute("checked"));
        Assert.Equal("7 days", Dialogs.Find("[data-mcp-field=lifetime]").TextContent.Trim());
        Assert.Equal("100", Dialogs.Find("input[data-mcp-field=name]").GetAttribute("maxlength"));
    }

    [Fact]
    public void The_lifetimes_stop_at_the_service_maximum()
    {
        Setup(McpPermissions.Use);
        Tokens.Lifetimes = [McpTokenLifetime.OneDay, McpTokenLifetime.SevenDays];
        var section = Render<McpTokensSection>();
        Open(section);

        var options = Dialogs.FindComponent<AdminSelect<int>>().Instance.Options.Select(o => o.Text).ToList();

        Assert.Equal(["1 day", "7 days"], options);
    }

    [Fact]
    public void An_mfa_session_shows_the_grade_until_and_no_step_up_link()
    {
        var section = Own();
        Open(section);

        var info = Dialogs.Find("[data-mcp-mfa]");

        Assert.Equal("grade", info.GetAttribute("data-mcp-mfa"));
        Assert.Contains("two-factor grade until 2026-12-30 18:00", info.TextContent, StringComparison.Ordinal);
        Assert.Empty(Dialogs.FindAll("[data-mcp-action=step-up]"));
    }

    [Fact]
    public void A_session_without_mfa_says_so_and_links_to_the_step_up_page_first()
    {
        Setup(McpPermissions.Use);
        Tokens.Mfa = false;
        var section = Render<McpTokensSection>();
        Open(section);

        var info = Dialogs.Find("[data-mcp-mfa]");
        var link = Dialogs.Find("[data-mcp-action=step-up]");

        Assert.Equal("none", info.GetAttribute("data-mcp-mfa"));
        Assert.StartsWith("step-up?ReturnUrl=", link.GetAttribute("href"), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_is_off_without_a_name_then_issues_a_read_only_token_of_seven_days()
    {
        var section = Own();
        Open(section);
        Assert.True(Dialogs.Find("[data-mcp-action=submit]").HasAttribute("disabled"));

        Dialogs.Find("input[data-mcp-field=name]").Input("  build agent ");
        Dialogs.Find("input[data-mcp-field=proof]").Input("123456");
        Dialogs.Find("[data-mcp-action=submit]").Click();

        var request = Assert.Single(Tokens.Issued);
        Assert.Equal(McpTokenLifetime.SevenDays, request.Lifetime);
        Assert.True(request.ReadOnly);
        Assert.Contains("build agent", request.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void The_token_shows_once_in_the_dialog_and_is_gone_after_done()
    {
        var section = Own();
        Open(section);
        Dialogs.Find("input[data-mcp-field=name]").Input("agent");
        Dialogs.Find("input[data-mcp-field=proof]").Input("123456");
        Dialogs.Find("[data-mcp-action=submit]").Click();

        var shown = Dialogs.WaitForElement("input[data-mcp-token]").GetAttribute("value");
        Assert.Equal(FakeTokenService.TokenText, shown);
        Assert.Contains("shown only once", Dialogs.Markup, StringComparison.Ordinal);
        Assert.Empty(Dialogs.FindAll("input[data-mcp-field=name]"));

        Dialogs.Find("[data-mcp-action=done]").Click();

        Dialogs.WaitForAssertion(() => Assert.Empty(Dialogs.FindAll(".adminkit-mcp-create")));
        Assert.DoesNotContain(FakeTokenService.TokenText, Dialogs.Markup, StringComparison.Ordinal);
        section.WaitForAssertion(() => Assert.Single(section.FindAll("tbody tr")));
        Assert.DoesNotContain(FakeTokenService.TokenText, section.Markup, StringComparison.Ordinal);

        // A new dialog starts with the empty form, never with the old token.
        section.Find("[data-mcp-action=create]").Click();
        Dialogs.WaitForElement("[data-mcp-dialog=form]");
        Assert.DoesNotContain(FakeTokenService.TokenText, Dialogs.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Copy_writes_the_token_to_the_clipboard_without_a_toast_that_names_it()
    {
        var section = Own();
        Open(section);
        Dialogs.Find("input[data-mcp-field=name]").Input("agent");
        Dialogs.Find("input[data-mcp-field=proof]").Input("123456");
        Dialogs.Find("[data-mcp-action=submit]").Click();
        Dialogs.WaitForElement("[data-mcp-action=copy]").Click();

        var call = Assert.Single(JSInterop.Invocations, i => i.Identifier == "navigator.clipboard.writeText");
        Assert.Equal(FakeTokenService.TokenText, call.Arguments[0]);
        Assert.Contains("Token copied.", Render<MudSnackbarProvider>().Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closing_the_dialog_any_way_clears_the_token_from_the_component()
    {
        Setup(McpPermissions.Use);
        var provider = Services.GetRequiredService<IDialogService>();
        var reference = await Dialogs.InvokeAsync(() => provider.ShowAsync<McpTokenCreateDialog>("New"));
        Dialogs.WaitForElement("input[data-mcp-field=name]").Input("agent");
        Dialogs.Find("input[data-mcp-field=proof]").Input("123456");
        Dialogs.Find("[data-mcp-action=submit]").Click();
        Dialogs.WaitForElement("input[data-mcp-token]");
        var field = typeof(McpTokenCreateDialog).GetField("_token", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var component = Dialogs.FindComponent<McpTokenCreateDialog>().Instance;
        Assert.Equal(FakeTokenService.TokenText, field.GetValue(component));

        // Escape, a click outside or a navigation closes the reference, not the Done button.
        await Dialogs.InvokeAsync(() => reference.Close());

        Dialogs.WaitForAssertion(() => Assert.Empty(Dialogs.FindAll(".adminkit-mcp-create")));
        Assert.Null(field.GetValue(component));
    }

    [Fact]
    public void A_refused_request_shows_its_text_and_keeps_the_form()
    {
        Setup(McpPermissions.Use);
        Tokens.FailWith = McpTokenException.TooManyTokens;
        var section = Render<McpTokensSection>();
        Open(section);
        Dialogs.Find("input[data-mcp-field=name]").Input("agent");
        Dialogs.Find("input[data-mcp-field=proof]").Input("123456");
        Dialogs.Find("[data-mcp-action=submit]").Click();

        var error = Dialogs.WaitForElement("[data-mcp-error]");

        Assert.Contains("Revoke one first", error.TextContent, StringComparison.Ordinal);
        Assert.Empty(Dialogs.FindAll("[data-mcp-token]"));
        Assert.Empty(Tokens.Issued);
    }

    [Fact]
    public void Revoke_asks_first_and_cancel_changes_nothing()
    {
        Setup(McpPermissions.Use);
        var row = Row("laptop agent");
        Tokens.Rows.Add(row);
        var section = Render<McpTokensSection>();

        section.WaitForElement("[data-mcp-action=revoke]").Click();
        Assert.Contains("laptop agent", Dialogs.WaitForElement(".adminkit-confirm-message").TextContent, StringComparison.Ordinal);
        Dialogs.Find(".adminkit-button-quiet").Click();

        Assert.Empty(Tokens.Revoked);
        Assert.Single(section.FindAll("tbody tr"));
    }

    [Fact]
    public void Confirming_a_revoke_revokes_the_token_and_reads_the_list_again()
    {
        Setup(McpPermissions.Use);
        var row = Row("laptop agent");
        Tokens.Rows.Add(row);
        var section = Render<McpTokensSection>();

        section.WaitForElement("[data-mcp-action=revoke]").Click();
        Dialogs.WaitForElement(".adminkit-confirm-message");
        Dialogs.Find(".adminkit-button-danger").Click();

        section.WaitForAssertion(() => Assert.Equal([row.Id], Tokens.Revoked));
        section.WaitForAssertion(() => Assert.Empty(section.FindAll("tbody tr")));
    }

    [Fact]
    public void Without_the_use_permission_the_own_section_shows_nothing_and_reads_nothing()
    {
        Setup();
        var section = Render<McpTokensSection>();

        Assert.Empty(section.FindAll("[data-mcp-section]"));
        Assert.Empty(Tokens.Listed);
    }

    [Fact]
    public void The_manager_section_lists_and_revokes_without_a_create_button()
    {
        Setup(McpPermissions.ManageTokens);
        var admin = Guid.NewGuid();
        var row = Row("their agent");
        Tokens.Rows.Add(row);

        var section = Render<McpTokensSection>(p => p.Add(s => s.AdminId, admin));

        var rows = section.WaitForElements("tbody tr");
        Assert.Single(rows);
        Assert.Equal("manager", section.Find("[data-mcp-section]").GetAttribute("data-mcp-section"));
        Assert.Empty(section.FindAll("[data-mcp-action=create]"));
        Assert.Equal([(Guid?)admin], Tokens.Listed.Distinct());

        section.Find("[data-mcp-action=revoke]").Click();
        Dialogs.WaitForElement(".adminkit-confirm-message");
        Dialogs.Find(".adminkit-button-danger").Click();
        section.WaitForAssertion(() => Assert.Equal([row.Id], Tokens.Revoked));
    }

    [Fact]
    public void The_manager_section_needs_the_manage_permission_not_the_use_permission()
    {
        Setup(McpPermissions.Use);

        var section = Render<McpTokensSection>(p => p.Add(s => s.AdminId, Guid.NewGuid()));

        Assert.Empty(section.FindAll("[data-mcp-section]"));
        Assert.Empty(Tokens.Listed);
    }

    [Fact]
    public void The_section_fits_the_seam_of_the_sessions_pages()
    {
        Assert.Empty(AdminSessionsSection.Validate([new AdminSessionsSection(typeof(McpTokensSection), 100)]));
    }

    [Fact]
    public async Task AddMcp_registers_the_section_on_the_sessions_pages_seam()
    {
        await using var host = await McpHost.StartAsync();

        var section = Assert.Single(host.Services.GetServices<AdminSessionsSection>());

        Assert.Equal(typeof(McpTokensSection), section.Component);
    }

    [Fact]
    public void An_admin_with_MFA_gets_an_authenticator_code_field_with_the_one_time_code_hints()
    {
        var section = Own();
        Open(section);

        var field = Dialogs.Find("input[data-mcp-field=proof]");

        Assert.Equal("totp", field.GetAttribute("data-mcp-proof"));
        Assert.Equal("one-time-code", field.GetAttribute("autocomplete"));
        Assert.Equal("numeric", field.GetAttribute("inputmode"));
        Assert.Equal("10", field.GetAttribute("maxlength"));
        Assert.NotEqual("password", field.GetAttribute("type"));
        Assert.Contains("Authenticator code", Dialogs.Markup, StringComparison.Ordinal);
        Assert.Contains("Confirm that it is you before a token is made.", Dialogs.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void An_admin_without_MFA_gets_a_password_field()
    {
        Setup(McpPermissions.Use);
        Tokens.ProofKind = McpProofKind.Password;
        var section = Render<McpTokensSection>();
        Open(section);

        var field = Dialogs.Find("input[data-mcp-field=proof]");

        Assert.Equal("password", field.GetAttribute("data-mcp-proof"));
        Assert.Equal("password", field.GetAttribute("type"));
        Assert.Equal("current-password", field.GetAttribute("autocomplete"));
        Assert.Contains("Your password", Dialogs.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_stays_off_with_a_name_but_no_proof_and_sends_the_proof_as_its_own_argument()
    {
        var section = Own();
        Open(section);
        Dialogs.Find("input[data-mcp-field=name]").Input("agent");

        Assert.True(Dialogs.Find("[data-mcp-action=submit]").HasAttribute("disabled"));
        Dialogs.Find("input[data-mcp-field=proof]").Input("123456");
        Assert.False(Dialogs.Find("[data-mcp-action=submit]").HasAttribute("disabled"));
        Dialogs.Find("[data-mcp-action=submit]").Click();

        Assert.Equal("123456", Assert.Single(Tokens.Proofs));
        Assert.DoesNotContain("123456", Assert.Single(Tokens.Issued).ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(McpTokenException.ProofFailed, "is not correct")]
    [InlineData(McpTokenException.ProofReplay, "Wait for the next code")]
    [InlineData(McpTokenException.LockedOut, "Too many attempts")]
    [InlineData(McpTokenException.ProofUnavailable, "Sign in with a recovery code")]
    public void A_refused_proof_shows_the_error_on_the_field_clears_it_and_focuses_it(string code, string text)
    {
        Setup(McpPermissions.Use);
        Tokens.FailWith = code;
        var section = Render<McpTokensSection>();
        Open(section);
        Dialogs.Find("input[data-mcp-field=name]").Input("agent");
        Dialogs.Find("input[data-mcp-field=proof]").Input("123456");
        Dialogs.Find("[data-mcp-action=submit]").Click();

        var alert = Dialogs.WaitForElement("[data-mcp-error]");
        var field = Dialogs.Find("input[data-mcp-field=proof]");

        Assert.Contains(text, alert.TextContent, StringComparison.Ordinal);
        Assert.Equal("alert", alert.GetAttribute("role") ?? alert.QuerySelector("[role=alert]")?.GetAttribute("role"));
        Assert.Equal("true", field.GetAttribute("aria-invalid"));
        var helper = Dialogs.Find(".mud-input-helper-text.mud-input-error > div");
        Assert.Contains(text, helper.TextContent, StringComparison.Ordinal);
        Assert.Contains(helper.Id!, field.GetAttribute("aria-describedby") ?? string.Empty, StringComparison.Ordinal);
        Assert.True(string.IsNullOrEmpty(field.GetAttribute("value")));
        Assert.True(Dialogs.Find("[data-mcp-action=submit]").HasAttribute("disabled"));
        Assert.Contains(JSInterop.Invocations, i => i.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("123456", Dialogs.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Until_the_proof_kind_loads_the_dialog_shows_a_loading_state_and_no_field_then_the_right_field()
    {
        Setup(McpPermissions.Use);
        Tokens.ProofKindGate = new TaskCompletionSource<McpProofKind>();
        var section = Render<McpTokensSection>();
        section.WaitForElement("[data-mcp-action=create]").Click();

        var loading = Dialogs.WaitForElement("[data-mcp-dialog=loading]");

        Assert.NotNull(loading.QuerySelector("[aria-busy=true]"));
        Assert.Empty(Dialogs.FindAll("[data-mcp-dialog=form]"));
        Assert.Empty(Dialogs.FindAll("input[data-mcp-field=proof]"));
        Assert.Empty(Dialogs.FindAll("[data-mcp-field=lifetime]"));
        Assert.True(Dialogs.Find("[data-mcp-action=submit]").HasAttribute("disabled"));

        Dialogs.InvokeAsync(() => Tokens.ProofKindGate.SetResult(McpProofKind.Password));

        var field = Dialogs.WaitForElement("input[data-mcp-field=proof]");
        Assert.Equal("password", field.GetAttribute("type"));
        Assert.Empty(Dialogs.FindAll("[data-mcp-dialog=loading]"));
        Assert.Equal("7 days", Dialogs.Find("[data-mcp-field=lifetime]").TextContent.Trim());
    }

    [Fact]
    public void A_read_write_token_in_a_session_without_MFA_shows_the_step_up_warning_and_keeps_create_off()
    {
        Setup(McpPermissions.Use);
        Tokens.Mfa = false;
        var section = Render<McpTokensSection>();
        Open(section);
        Dialogs.Find("input[data-mcp-field=name]").Input("agent");
        Dialogs.Find("input[data-mcp-field=proof]").Input("123456");
        Assert.Empty(Dialogs.FindAll("[data-mcp-write-needs-mfa]"));

        Dialogs.Find("input[data-mcp-field=read-only]").Change(false);

        Dialogs.WaitForElement("[data-mcp-write-needs-mfa]");
        Assert.StartsWith("step-up?ReturnUrl=", Dialogs.Find("[data-mcp-action=step-up-write]").GetAttribute("href"), StringComparison.Ordinal);
        Assert.True(Dialogs.Find("[data-mcp-action=submit]").HasAttribute("disabled"));
    }

    [Fact]
    public void The_razor_source_has_no_mud_layout_classes_and_no_plain_mud_button()
    {
        Assert.Empty(AdminKit.TestSupport.RazorStyleRules.Offenders("AdminKit.Mcp"));
    }
}
