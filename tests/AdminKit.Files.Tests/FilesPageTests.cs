using AdminKit.Components;
using AdminKit.Files.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor;
using MudBlazor.Services;

namespace AdminKit.Files.Tests;

public sealed class FilesPageTests : BunitContext, IAsyncLifetime
{
    private const string ModulePath = "./_content/AdminKit.Files/files.js";
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "adminkit-files-page-" + Guid.NewGuid().ToString("N"));
    private readonly MemoryStore _store = new();
    private readonly RecordingAudit _audit = new();
    private FakeAccess _access = new();

    public FilesPageTests()
    {
        Directory.CreateDirectory(_temp);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddSupplyValueFromQueryProvider();
        Services.AddLocalization();
        Services.AddScoped(sp => new AdminConfirmDialog(sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<IStringLocalizer<AdminKitStrings>>()));
        Services.AddOptions<AdminKitOptions>();
        Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        Services.AddSingleton<IAdminFileStore>(_store);
        Services.AddSingleton<IAdminAuditLog>(_audit);
        Services.AddSingleton<IAdminUnitOfWork>(new FakeUnitOfWork());
        Services.AddSingleton(Samples.Settings(o => o.TempDirectory = _temp));
        Grant(FilesPermissions.View, FilesPermissions.Upload, FilesPermissions.Delete);
        Services.AddScoped<FilesService>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // MudBlazor services are async-disposable; the synchronous dispose of the container refuses them.
    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private void Grant(params string[] permissions)
    {
        _access = new FakeAccess(permissions);
        Services.AddSingleton<IAdminAuthorization>(_access);
    }

    private static Func<Stream> Open(byte[] bytes) => () => new MemoryStream(bytes);

    private async Task SeedAsync(string path, byte[] bytes) =>
        await Samples.Service(_store, _audit, new FakeAccess(FilesPermissions.View, FilesPermissions.Upload)).UploadAsync(
            AdminFilePath.TryParse(path[..Math.Max(path.LastIndexOf('/'), 0)], out var folder) && path.Contains('/') ? folder : null,
            path[(path.LastIndexOf('/') + 1)..],
            Open(bytes),
            null,
            default);

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private IRenderedComponent<FilesPage> RenderPage(string? folder = null)
    {
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(folder is null ? "/files" : navigation.GetUriWithQueryParameter("folder", folder));
        return Render<FilesPage>();
    }

    private string DialogText()
    {
        _dialogs.WaitForAssertion(() => Assert.NotEmpty(_dialogs.FindAll(".adminkit-confirm-message")));
        return _dialogs.Find(".adminkit-confirm-message").TextContent.Trim();
    }

    private void Answer(bool confirm)
    {
        _dialogs.WaitForAssertion(() => Assert.NotEmpty(_dialogs.FindAll(".adminkit-confirm-message")));
        _dialogs.Find(confirm ? ".adminkit-button-primary, .adminkit-button-danger" : ".adminkit-button-quiet").Click();
    }

    private static void Upload(IRenderedComponent<FilesPage> page, params (string Name, byte[] Bytes)[] files) =>
        page.FindComponent<InputFile>().UploadFiles([.. files.Select(f => InputFileContent.CreateFromBinary(f.Bytes, f.Name))]);

    [Fact]
    public void The_razor_source_of_the_package_has_no_mud_layout_classes_and_no_plain_mud_button()
    {
        // One shared rule for the pages packages: no spacing/display/alignment helpers, mud-grid/-paper/-item or MudButton.
        Assert.Empty(AdminKit.TestSupport.RazorStyleRules.Offenders("AdminKit.Files"));
    }

    [Fact]
    public void The_empty_root_shows_the_empty_text_the_banner_and_the_upload_zone()
    {
        var page = RenderPage();

        Assert.Contains("No files yet.", page.Find(".adminkit-empty").TextContent, StringComparison.Ordinal);
        Assert.Contains("Files are public", page.Find(".adminkit-files-banner").TextContent, StringComparison.Ordinal);
        Assert.Contains("Up to 25 MB", page.Find(".adminkit-dropzone-hint").TextContent, StringComparison.Ordinal);
        Assert.NotNull(page.Find(".adminkit-dropzone-input"));
        Assert.Empty(page.FindAll(".adminkit-files-loading"));
    }

    [Fact]
    public async Task The_list_shows_folders_files_and_a_thumbnail_for_a_small_image()
    {
        await _store.CreateFolderAsync(AdminFilePath.Parse("docs"), default);
        await SeedAsync("logo.png", Samples.Png);
        await SeedAsync("manual.pdf", Samples.Pdf);

        var page = RenderPage();

        Assert.Equal(3, page.FindAll("tbody tr").Count);
        Assert.Contains("docs", page.Find(".adminkit-files-folder-link").TextContent, StringComparison.Ordinal);
        Assert.Equal("https://cdn.example.com/files/logo.png", page.Find("img.adminkit-files-thumb").GetAttribute("src"));
        Assert.Single(page.FindAll("img.adminkit-files-thumb"));
        Assert.Equal(2, page.FindAll(".adminkit-files-copy-button").Count);
    }

    [Fact]
    public async Task A_folder_view_lists_its_files_and_the_breadcrumb_links_back()
    {
        await SeedAsync("docs/a.png", Samples.Png);

        var page = RenderPage("docs");

        Assert.Contains("a.png", page.Markup, StringComparison.Ordinal);
        Assert.Equal(2, page.FindAll(".adminkit-files-crumb").Count);
    }

    [Fact]
    public void An_empty_folder_offers_to_delete_it()
    {
        _store.Folders.Add("docs");

        var page = RenderPage("docs");

        Assert.Contains("This folder is empty.", page.Find(".adminkit-empty").TextContent, StringComparison.Ordinal);
        Assert.NotNull(page.Find("[data-action='files-delete-folder']"));
    }

    [Fact]
    public void An_invalid_folder_in_the_address_shows_an_error_and_the_root()
    {
        var page = RenderPage("../etc");

        Assert.Contains("not valid", page.Find(".adminkit-files-error").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreachable_store_shows_an_alert_with_retry_and_no_details()
    {
        _store.Fail = new AdminFileStoreException(AdminFileStoreErrorKind.Unavailable, "secret-host-name down");

        var page = RenderPage();

        var alert = page.Find(".adminkit-files-error").TextContent;
        Assert.Contains("The file store is not reachable.", alert, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-host-name", page.Markup, StringComparison.Ordinal);
        _store.Fail = null;
        page.Find("[data-action='files-retry']").Click();
        Assert.Contains("No files yet.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void An_access_error_names_the_credentials_and_has_no_retry()
    {
        _store.Fail = new AdminFileStoreException(AdminFileStoreErrorKind.AccessDenied, "x");

        var page = RenderPage();

        Assert.Contains("Check its credentials", page.Find(".adminkit-files-error").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("[data-action='files-retry']"));
    }

    [Fact]
    public async Task Skipped_entries_show_a_notice()
    {
        await SeedAsync("a.png", Samples.Png);
        _store.Skipped = 2;

        var page = RenderPage();

        Assert.Contains("2 items are hidden", page.Find(".adminkit-files-hidden").TextContent, StringComparison.Ordinal);
        Assert.Single(page.FindAll("tbody tr"));
    }

    [Fact]
    public async Task The_next_page_is_offered_with_a_continuation_and_shows_the_next_rows()
    {
        await SeedAsync("a.png", Samples.Png);
        _store.NextToken = "t";

        var page = RenderPage();
        _store.NextToken = null;
        await SeedAsync("b.png", Samples.Png);
        page.Find(".adminkit-pager-next").Click();

        page.WaitForAssertion(() =>
        {
            Assert.True(page.FindAll("tbody tr").Count >= 2);
            Assert.True(page.Find(".adminkit-pager-next").HasAttribute("disabled"));
        });
    }

    [Fact]
    public async Task Paging_forward_and_back_shows_each_pages_rows_without_loss_or_doubling()
    {
        foreach (var name in new[] { "a.png", "b.png", "c.png", "d.png", "e.png" })
        {
            await SeedAsync(name, Samples.Png);
        }

        _store.ForcedPageSize = 2;
        var page = RenderPage();

        Assert.Equal(["a.png", "b.png"], RowNames(page));
        Assert.True(page.Find(".adminkit-pager-previous").HasAttribute("disabled"));

        page.Find(".adminkit-pager-next").Click();
        page.WaitForAssertion(() => Assert.Equal(["c.png", "d.png"], RowNames(page)));

        page.Find(".adminkit-pager-next").Click();
        page.WaitForAssertion(() => Assert.Equal(["e.png"], RowNames(page)));
        Assert.True(page.Find(".adminkit-pager-next").HasAttribute("disabled"));

        page.Find(".adminkit-pager-previous").Click();
        page.WaitForAssertion(() => Assert.Equal(["c.png", "d.png"], RowNames(page)));
        Assert.False(page.Find(".adminkit-pager-next").HasAttribute("disabled"));

        page.Find(".adminkit-pager-previous").Click();
        page.WaitForAssertion(() => Assert.Equal(["a.png", "b.png"], RowNames(page)));
        Assert.True(page.Find(".adminkit-pager-previous").HasAttribute("disabled"));
    }

    [Fact]
    public void A_double_click_on_Create_sends_one_call_and_the_form_is_busy_meanwhile()
    {
        var gate = new TaskCompletionSource();
        _store.CreateFolderGate = gate.Task;
        var page = RenderPage();
        page.Find("[data-action='files-new-folder']").Click();
        page.Find(".adminkit-files-folder-name input").Input("docs");

        var create = page.Find(".adminkit-files-folder-form .adminkit-button-primary");
        create.Click();
        create.Click();

        page.WaitForAssertion(() =>
        {
            Assert.Equal("true", page.Find(".adminkit-files-folder-form .adminkit-button-primary").GetAttribute("aria-busy"));
            Assert.True(page.Find(".adminkit-files-folder-form .adminkit-button-quiet").HasAttribute("disabled"));
        });
        Assert.Equal(1, _store.CreateFolderCalls);

        gate.SetResult();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(".adminkit-files-folder-form")));
        Assert.Equal(1, _store.CreateFolderCalls);
        Assert.Empty(page.FindAll(".adminkit-alert"));
    }

    private static string[] RowNames(IRenderedComponent<FilesPage> page) =>
        [.. page.FindAll("tbody tr").Select(r => r.QuerySelector(".adminkit-break-all")?.TextContent.Trim() ?? r.TextContent.Trim())];

    [Fact]
    public async Task Without_upload_and_delete_permissions_the_controls_are_hidden()
    {
        Grant(FilesPermissions.View);
        await SeedAsync("a.png", Samples.Png);

        var page = RenderPage();

        Assert.Empty(page.FindAll(".adminkit-dropzone-input"));
        Assert.DoesNotContain(page.FindAll("button"), b => b.TextContent.Contains("New folder", StringComparison.Ordinal));
        Assert.Empty(page.FindAll(".adminkit-files-delete-button"));
        Assert.NotEmpty(page.FindAll(".adminkit-files-copy-button"));
    }

    [Fact]
    public void Dropping_valid_files_shows_the_saved_name_a_copy_button_and_refreshes_the_list()
    {
        var page = RenderPage();

        Upload(page, ("My Logo.PNG", Samples.Png), ("notes.txt", Samples.Text));

        page.WaitForAssertion(() =>
        {
            var rows = page.FindAll(".adminkit-files-upload-row");
            Assert.Equal(2, rows.Count);
            Assert.Contains("Saved as my-logo.png", rows[0].TextContent, StringComparison.Ordinal);
            Assert.Contains("Saved as notes.txt", rows[1].TextContent, StringComparison.Ordinal);
            Assert.Equal(2, page.FindAll("[data-action='files-copy']").Count);
            Assert.Equal(2, page.FindAll("tbody tr").Count);
        });
    }

    [Fact]
    public void A_refused_file_shows_its_reason_and_does_not_stop_the_others()
    {
        var page = RenderPage();

        Upload(page, ("evil.html", Samples.Html), ("fake.png", Samples.Html), ("good.png", Samples.Png));

        page.WaitForAssertion(() =>
        {
            var text = page.Find(".adminkit-files-uploads").TextContent;
            Assert.Contains("This file type is not allowed.", text, StringComparison.Ordinal);
            Assert.Contains("The content does not match the file type.", text, StringComparison.Ordinal);
            Assert.Contains("Saved as good.png", text, StringComparison.Ordinal);
        });
        Assert.Single(_store.Files);
    }

    [Fact]
    public void A_selection_over_the_file_count_limit_refuses_the_extra_files()
    {
        Services.AddSingleton(Samples.Settings(o =>
        {
            o.TempDirectory = _temp;
            o.MaxFilesPerUpload = 1;
        }));
        var page = RenderPage();

        Upload(page, ("a.png", Samples.Png), ("b.png", Samples.Png));

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Too many files selected.", page.Find(".adminkit-files-uploads").TextContent, StringComparison.Ordinal);
            Assert.Single(_store.Files);
        });
    }

    [Fact]
    public void A_file_over_the_size_limit_shows_the_limit()
    {
        Services.AddSingleton(Samples.Settings(o =>
        {
            o.TempDirectory = _temp;
            o.MaxFileSize = 10;
        }));
        var page = RenderPage();

        Upload(page, ("a.png", Samples.Png));

        page.WaitForAssertion(() => Assert.Contains("larger than 10 B", page.Find(".adminkit-files-uploads").TextContent, StringComparison.Ordinal));
        Assert.Empty(_store.Files);
    }

    [Fact]
    public async Task Delete_asks_first_shows_the_path_and_the_url_and_cancel_changes_nothing()
    {
        await SeedAsync("a.png", Samples.Png);
        var page = RenderPage();

        page.Find(".adminkit-files-delete-button").Click();

        var panel = DialogText();
        Assert.Contains("a.png", panel, StringComparison.Ordinal);
        Assert.Contains("https://cdn.example.com/files/a.png", panel, StringComparison.Ordinal);
        Assert.Contains("link stops working", panel, StringComparison.Ordinal);
        Answer(confirm: false);
        _dialogs.WaitForAssertion(() => Assert.Empty(_dialogs.FindAll(".adminkit-confirm-message")));
        Assert.Single(_store.Files);
    }

    [Fact]
    public async Task Confirming_a_delete_removes_the_file_and_the_row()
    {
        await SeedAsync("a.png", Samples.Png);
        var page = RenderPage();

        page.Find(".adminkit-files-delete-button").Click();
        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Contains("No files yet.", page.Markup, StringComparison.Ordinal));
        Assert.Empty(_store.Files);
    }

    [Fact]
    public async Task A_file_that_is_already_gone_shows_a_message_and_reloads()
    {
        await SeedAsync("a.png", Samples.Png);
        var page = RenderPage();
        page.Find(".adminkit-files-delete-button").Click();
        _store.Files.Clear();

        Answer(confirm: true);

        page.WaitForAssertion(() => Assert.Contains("does not exist any more", page.Find(".adminkit-files-error").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preview_of_an_image_shows_it_and_the_url()
    {
        await SeedAsync("a.png", Samples.Png);
        var page = RenderPage();

        page.Find(".adminkit-files-preview-button").Click();

        Assert.Equal("https://cdn.example.com/files/a.png", page.Find("img.adminkit-files-preview-image").GetAttribute("src"));
        Assert.Contains("https://cdn.example.com/files/a.png", page.Find(".adminkit-files-preview-url").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Preview_of_a_pdf_gives_a_link_that_opens_safely_in_a_new_tab()
    {
        await SeedAsync("a.pdf", Samples.Pdf);
        var page = RenderPage();

        page.Find(".adminkit-files-preview-button").Click();

        var link = page.Find("a.adminkit-files-preview-link");
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Contains("noopener", link.GetAttribute("rel"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Copy_url_writes_to_the_clipboard_and_confirms()
    {
        await SeedAsync("a.png", Samples.Png);
        var module = JSInterop.SetupModule(ModulePath);
        module.Setup<bool>("copyText", "https://cdn.example.com/files/a.png").SetResult(true);
        var page = RenderPage();

        page.Find(".adminkit-files-copy-button").Click();

        page.WaitForAssertion(() => Assert.Contains("URL copied.", page.Find(".adminkit-files-message").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_clipboard_access_the_url_shows_in_a_field_to_copy()
    {
        await SeedAsync("a.png", Samples.Png);
        var module = JSInterop.SetupModule(ModulePath);
        module.Setup<bool>("copyText", "https://cdn.example.com/files/a.png").SetResult(false);
        module.SetupVoid("selectField", "adminkit-files-url-field");
        var page = RenderPage();

        page.Find(".adminkit-files-copy-button").Click();

        page.WaitForAssertion(() => Assert.Equal("https://cdn.example.com/files/a.png", page.Find("#adminkit-files-url-field").GetAttribute("value")));
    }

    [Fact]
    public void Every_icon_button_has_an_accessible_name_and_the_input_a_label()
    {
        _store.Files["a.png"] = (Samples.Png, new AdminFilePutRequest(AdminFilePath.Parse("a.png"), Stream.Null, 1, "image/png", "x", null));
        var page = RenderPage();

        Assert.All(page.FindAll("button.mud-icon-button"), b => Assert.False(string.IsNullOrWhiteSpace(b.GetAttribute("aria-label"))));
        Assert.False(string.IsNullOrWhiteSpace(page.Find(".adminkit-dropzone-input").GetAttribute("aria-label")));
    }

    [Fact]
    public void The_input_accepts_only_the_allowed_extensions_and_many_files()
    {
        var page = RenderPage();

        var input = page.Find(".adminkit-dropzone-input");
        Assert.True(input.HasAttribute("multiple"));
        var accept = input.GetAttribute("accept")!;
        Assert.Contains(".png", accept, StringComparison.Ordinal);
        Assert.DoesNotContain(".svg", accept, StringComparison.Ordinal);
        Assert.DoesNotContain(".html", accept, StringComparison.Ordinal);
        Assert.DoesNotContain(".zip", accept, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_delete_permission_removed_while_the_page_is_open_shows_the_permission_text_and_hides_delete()
    {
        await SeedAsync("a.png", Samples.Png);
        var page = RenderPage();
        page.Find(".adminkit-files-delete-button").Click();
        _access.Revoke(FilesPermissions.Delete);

        Answer(confirm: true);

        page.WaitForAssertion(() =>
        {
            Assert.Contains("You do not have permission for this action.", page.Find(".adminkit-files-error").TextContent, StringComparison.Ordinal);
            Assert.Empty(page.FindAll(".adminkit-files-delete-button"));
        });
        Assert.Single(_store.Files);
    }

    [Fact]
    public void An_upload_permission_removed_while_the_page_is_open_shows_the_text_for_a_folder_and_for_a_file()
    {
        var page = RenderPage();
        page.FindAll("button").Single(b => b.TextContent.Contains("New folder", StringComparison.Ordinal)).Click();
        page.Find(".adminkit-files-folder-name input").Input("docs");
        _access.Revoke(FilesPermissions.Upload);

        page.Find(".adminkit-form-actions .adminkit-button-primary").Click();

        page.WaitForAssertion(() =>
        {
            Assert.Contains("You do not have permission for this action.", page.Find(".adminkit-files-error").TextContent, StringComparison.Ordinal);
            Assert.Empty(page.FindAll(".adminkit-dropzone-input"));
        });
        Assert.Empty(_store.Folders);
    }

    [Fact]
    public void A_file_upload_after_the_permission_was_removed_shows_the_text_in_its_row()
    {
        var page = RenderPage();
        _access.Revoke(FilesPermissions.Upload);

        Upload(page, ("a.png", Samples.Png));

        page.WaitForAssertion(() => Assert.Contains("You do not have permission for this action.", page.Find(".adminkit-files-uploads").TextContent, StringComparison.Ordinal));
        Assert.Empty(_store.Files);
    }

    [Fact]
    public async Task A_view_permission_removed_while_the_page_is_open_shows_the_text_when_the_list_loads_again()
    {
        await SeedAsync("a.png", Samples.Png);
        _store.NextToken = "t";
        var page = RenderPage();
        _access.Revoke(FilesPermissions.View);

        page.Find(".adminkit-pager-next").Click();

        page.WaitForAssertion(() => Assert.Contains("You do not have permission for this action.", page.Find(".adminkit-files-error").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_hidden_count_is_summed_over_the_pages_of_a_listing()
    {
        await SeedAsync("a.png", Samples.Png);
        _store.NextToken = "t";
        _store.Skipped = 1;
        var page = RenderPage();
        _store.NextToken = null;
        _store.Skipped = 2;

        page.Find(".adminkit-pager-next").Click();

        page.WaitForAssertion(() => Assert.Contains("3 items are hidden", page.Find(".adminkit-files-hidden").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_page_has_no_mud_spacing_classes_and_no_plain_mud_button()
    {
        await SeedAsync("a.png", Samples.Png);
        var page = RenderPage();
        page.Find("[data-action='files-new-folder']").Click();
        page.Find(".adminkit-files-delete-button").Click();

        Assert.Empty(page.FindAll("button.mud-button-root:not(.mud-icon-button):not(.adminkit-button)"));
    }
}
