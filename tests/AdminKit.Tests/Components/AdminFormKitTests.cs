using AdminKit.Components;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace AdminKit.Tests.Components;

public sealed class AdminFormKitTests : ShellTestContext
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    // --- AdminFormSection ---

    [Fact]
    public void A_section_is_a_labelled_region_with_help_and_a_footer()
    {
        var section = Render<AdminFormSection>(p => p
            .Add(x => x.Title, "Shipping")
            .Add(x => x.Help, "When it goes out.")
            .Add(x => x.Footer, "<span id=\"f\">Error</span>")
            .AddChildContent("<input id=\"i\" />"));

        var region = section.Find("section");
        var title = section.Find("h2");
        Assert.Equal(title.Id, region.GetAttribute("aria-labelledby"));
        Assert.Equal("Shipping", title.TextContent);
        Assert.Equal(section.Find(".adminkit-form-section-help").Id, region.GetAttribute("aria-describedby"));
        Assert.NotNull(section.Find(".adminkit-form-section-footer #f"));
        Assert.NotNull(section.Find(".adminkit-stack #i"));
    }

    [Fact]
    public void Two_columns_use_the_grid_class_and_no_help_means_no_describedby()
    {
        var section = Render<AdminFormSection>(p => p.Add(x => x.Title, "T").Add(x => x.Columns, 2).AddChildContent("<i></i>"));

        Assert.NotEmpty(section.FindAll(".adminkit-form-grid.adminkit-grid-2"));
        Assert.Null(section.Find("section").GetAttribute("aria-describedby"));
        Assert.Empty(section.FindAll(".adminkit-form-section-footer"));
    }

    // --- AdminFormActions ---

    [Fact]
    public void A_disabled_reason_disables_save_and_is_linked_by_describedby()
    {
        var clicks = 0;
        var bar = Render<AdminFormActions>(p => p
            .Add(x => x.DisabledReason, "Enter a name first.")
            .Add(x => x.OnPrimary, () => clicks++));

        var save = bar.Find(".adminkit-button-primary");
        Assert.True(save.HasAttribute("disabled"));
        var reason = bar.Find(".adminkit-form-actions-reason");
        Assert.Equal(reason.Id, save.GetAttribute("aria-describedby"));
        Assert.Equal("Enter a name first.", reason.TextContent);
        Assert.Equal("Save", save.TextContent.Trim());
        Assert.Equal(0, clicks);
    }

    [Fact]
    public void Without_a_reason_save_works_and_there_is_no_reason_text()
    {
        var clicks = 0;
        var bar = Render<AdminFormActions>(p => p.Add(x => x.PrimaryText, "Create").Add(x => x.OnPrimary, () => clicks++));

        var save = bar.Find(".adminkit-button-primary");
        Assert.False(save.HasAttribute("disabled"));
        Assert.Null(save.GetAttribute("aria-describedby"));
        Assert.Empty(bar.FindAll(".adminkit-form-actions-reason"));
        save.Click();
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void Busy_disables_and_shows_a_spinner_on_the_primary_button_only()
    {
        var bar = Render<AdminFormActions>(p => p.Add(x => x.Busy, true).Add(x => x.CancelHref, "back").Add(x => x.Sticky, true));

        var save = bar.Find(".adminkit-button-primary");
        Assert.True(save.HasAttribute("disabled"));
        Assert.Equal("true", save.GetAttribute("aria-busy"));
        Assert.NotEmpty(save.QuerySelectorAll(".adminkit-form-actions-spinner"));
        var cancel = bar.Find("a.adminkit-button-quiet");
        Assert.Equal("back", cancel.GetAttribute("href"));
        Assert.Equal("Cancel", cancel.TextContent.Trim());
        Assert.NotEmpty(bar.FindAll(".adminkit-form-actions-sticky"));
    }

    [Fact]
    public void CancelDisabled_disables_the_cancel_button_while_the_primary_one_runs()
    {
        var cancelled = false;
        var bar = Render<AdminFormActions>(p => p.Add(x => x.Busy, true).Add(x => x.CancelDisabled, true).Add(x => x.OnCancel, () => cancelled = true));

        var cancel = bar.Find(".adminkit-button-quiet");
        Assert.True(cancel.HasAttribute("disabled"));
        cancel.Click();
        Assert.False(cancelled);
    }

    [Fact]
    public void Cancel_shows_only_with_a_target_or_a_handler()
    {
        Assert.Empty(Render<AdminFormActions>().FindAll(".adminkit-button-quiet"));
        var cancelled = false;
        var bar = Render<AdminFormActions>(p => p.Add(x => x.OnCancel, () => cancelled = true));
        bar.Find(".adminkit-button-quiet").Click();
        Assert.True(cancelled);
    }

    // --- AdminFileInput ---

    private static InputFileContent File(string name, byte[]? bytes = null, string? type = null) =>
        InputFileContent.CreateFromBinary(bytes ?? Png, name, null, type);

    [Fact]
    public void The_input_shows_the_limits_and_describes_itself_with_them()
    {
        var input = Render<AdminFileInput>(p => p.Add(x => x.Multiple, true).Add(x => x.Accept, ".png,image/jpeg").Add(x => x.MaxFileSize, 2048).Add(x => x.MaxFiles, 3));

        var hint = input.Find(".adminkit-dropzone-hint");
        Assert.Equal("Allowed: PNG, JPEG. Up to 2 KB for each file. Up to 3 files.", hint.TextContent);
        var native = input.Find("input[type=file]");
        Assert.Equal(hint.Id, native.GetAttribute("aria-describedby"));
        Assert.True(native.HasAttribute("multiple"));
        Assert.Equal(".png,image/jpeg", native.GetAttribute("accept"));
        Assert.Equal("polite", input.Find(".adminkit-dropzone-result").GetAttribute("aria-live"));
    }

    [Fact]
    public async Task A_valid_file_reaches_the_host_without_opening_a_stream_and_the_host_can_read_it()
    {
        IReadOnlyList<AdminSelectedFile>? got = null;
        var input = Render<AdminFileInput>(p => p.Add(x => x.Accept, ".png").Add(x => x.OnFiles, f => got = f));

        input.FindComponent<InputFile>().UploadFiles(File("a.PNG"));

        var file = Assert.Single(got!);
        Assert.Equal("a.PNG", file.Name);
        Assert.Equal(Png.Length, file.Size);
        await using var stream = await file.OpenAsync();
        Assert.Equal(Png.Length, stream.Length);
        Assert.Equal("1 selected.", input.Find(".adminkit-dropzone-result").TextContent);
    }

    [Fact]
    public void A_wrong_type_a_large_file_and_extra_files_are_rejected_before_any_stream_opens()
    {
        IReadOnlyList<AdminFileRejection>? rejected = null;
        IReadOnlyList<AdminSelectedFile>? accepted = null;
        var input = Render<AdminFileInput>(p => p
            .Add(x => x.Multiple, true)
            .Add(x => x.Accept, ".png")
            .Add(x => x.MaxFileSize, 8)
            .Add(x => x.MaxFiles, 1)
            .Add(x => x.OnRejected, r => rejected = r)
            .Add(x => x.OnFiles, f => accepted = f));

        input.FindComponent<InputFile>().UploadFiles(
            File("a.html"),
            File("big.png"),
            File("ok.png", [1, 2, 3]),
            File("two.png", [1, 2, 3]));

        Assert.Equal(["ok.png"], accepted!.Select(f => f.Name));
        Assert.Equal(
            [("a.html", AdminFileRejectionReason.WrongType), ("big.png", AdminFileRejectionReason.TooLarge), ("two.png", AdminFileRejectionReason.TooMany)],
            rejected!.Select(r => (r.Name, r.Reason)));
        var text = input.Find(".adminkit-dropzone-result").TextContent;
        Assert.Contains("a.html: this file type is not allowed.", text, StringComparison.Ordinal);
        Assert.Contains("big.png: larger than 8 B.", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_media_type_with_a_wildcard_matches_and_the_host_gets_an_empty_list_when_all_are_rejected()
    {
        IReadOnlyList<AdminSelectedFile>? accepted = null;
        var input = Render<AdminFileInput>(p => p.Add(x => x.Accept, "image/*").Add(x => x.OnFiles, f => accepted = f));

        input.FindComponent<InputFile>().UploadFiles(File("x.bin", type: "application/octet-stream"));
        Assert.Empty(accepted!);
        input.FindComponent<InputFile>().UploadFiles(File("x.bin", type: "image/webp"));
        Assert.Single(accepted!);
    }

    [Fact]
    public void A_disabled_input_is_disabled()
    {
        var input = Render<AdminFileInput>(p => p.Add(x => x.Disabled, true));

        Assert.True(input.Find("input[type=file]").HasAttribute("disabled"));
        Assert.NotEmpty(input.FindAll(".adminkit-dropzone-disabled"));
    }

    [Fact]
    public async Task Open_enforces_the_size_limit_again_and_never_touches_the_browser_file()
    {
        var fake = new FakeBrowserFile("big.png", size: 100);
        var selected = new AdminSelectedFile(fake, maxFileSize: 10);

        await Assert.ThrowsAsync<IOException>(() => selected.OpenAsync());
        Assert.False(fake.Opened);

        var ok = new AdminSelectedFile(new FakeBrowserFile("s.png", size: 5), 10);
        await using var stream = await ok.OpenAsync();
        Assert.NotNull(stream);
    }

    [Fact]
    public async Task Open_passes_the_limit_of_the_input_to_the_browser_file()
    {
        var fake = new FakeBrowserFile("s.png", size: 5);

        await (await new AdminSelectedFile(fake, 10).OpenAsync()).DisposeAsync();

        Assert.Equal(10, fake.RequestedLimit);
    }

    // --- AdminImagePicker ---

    [Fact]
    public void A_small_png_gets_a_preview_and_remove_clears_it()
    {
        AdminSelectedFile? value = null;
        var picker = Render<AdminImagePicker>(p => p.Add(x => x.ValueChanged, f => value = f));

        picker.FindComponent<InputFile>().UploadFiles(File("a.png", type: "image/png"));

        picker.WaitForAssertion(() => Assert.StartsWith("data:image/png;base64,", picker.Find(".adminkit-image-picker-preview").GetAttribute("src"), StringComparison.Ordinal));
        Assert.Equal("a.png", value!.Name);
        var remove = picker.Find(".adminkit-image-picker-current button");
        Assert.Equal("Remove a.png", remove.GetAttribute("aria-label"));
        remove.Click();
        Assert.Null(value);
        Assert.Empty(picker.FindAll(".adminkit-image-picker-preview"));
        Assert.Empty(picker.FindAll(".adminkit-image-picker-current"));
    }

    [Fact]
    public void A_file_over_one_mebibyte_or_with_a_wrong_signature_gets_no_preview()
    {
        var picker = Render<AdminImagePicker>(p => p.Add(x => x.MaxFileSize, 4 * 1024 * 1024).Add(x => x.PreviewMaxBytes, 10 * 1024 * 1024));

        var big = new byte[(1024 * 1024) + 1];
        Png.CopyTo(big, 0);
        picker.FindComponent<InputFile>().UploadFiles(File("big.png", big, "image/png"));
        picker.WaitForAssertion(() => Assert.NotEmpty(picker.FindAll(".adminkit-image-picker-current")));
        Assert.Empty(picker.FindAll(".adminkit-image-picker-preview"));

        picker.FindComponent<InputFile>().UploadFiles(File("fake.png", [0x3C, 0x68, 0x74, 0x6D, 0x6C], "image/png"));
        picker.WaitForAssertion(() => Assert.Contains("fake.png", picker.Find(".adminkit-image-picker-name").TextContent, StringComparison.Ordinal));
        Assert.Empty(picker.FindAll(".adminkit-image-picker-preview"));
    }

    [Fact]
    public async Task A_file_that_under_declares_its_size_is_read_in_a_bounded_way_and_gets_no_preview()
    {
        var picker = Render<AdminImagePicker>(p => p.Add(x => x.MaxFileSize, 10 * 1024 * 1024));
        var stream = new CountingStream((2 * 1024 * 1024) + 5, Png);
        var selected = new AdminSelectedFile(new FakeBrowserFile("lie.png", size: 10, stream), 10 * 1024 * 1024);

        await picker.InvokeAsync(() => picker.FindComponent<AdminFileInput>().Instance.OnFiles.InvokeAsync(new[] { selected }));

        picker.WaitForAssertion(() => Assert.NotEmpty(picker.FindAll(".adminkit-image-picker-current")));
        Assert.Empty(picker.FindAll(".adminkit-image-picker-preview"));
        Assert.InRange(stream.BytesRead, 1, (1024 * 1024) + 1);
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "image/png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, "image/webp")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45 }, null)]
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67 }, null)]
    [InlineData(new byte[0], null)]
    public void The_signature_check_knows_png_jpeg_and_webp(byte[] bytes, string? expected) =>
        Assert.Equal(expected, ImageSignature.Detect(bytes));

    // --- AdminDateField ---

    [Fact]
    public void The_date_field_shows_the_value_in_iso_format_and_reports_a_change()
    {
        DateOnly? value = new DateOnly(2026, 3, 9);
        var field = Render<AdminDateField>(p => p
            .Add(x => x.Value, value)
            .Add(x => x.ValueChanged, v => value = v)
            .Add(x => x.Label, "Ship on")
            .Add(x => x.HelperText, "Pick a day")
            .Add(x => x.Min, new DateOnly(2026, 1, 1))
            .Add(x => x.Max, new DateOnly(2026, 12, 31)));

        var text = field.Find("input");
        Assert.Equal("2026-03-09", text.GetAttribute("value"));
        Assert.Contains("Ship on", field.Markup, StringComparison.Ordinal);
        Assert.Contains("Pick a day", field.Markup, StringComparison.Ordinal);
        text.Change("2026-04-01");
        Assert.Equal(new DateOnly(2026, 4, 1), value);
    }

    [Fact]
    public void An_empty_date_field_has_no_value_and_clearing_gives_null()
    {
        DateOnly? value = new DateOnly(2026, 3, 9);
        var field = Render<AdminDateField>(p => p.Add(x => x.Value, value).Add(x => x.ValueChanged, v => value = v));

        field.Find("input").Change(string.Empty);

        Assert.Null(value);
    }

    // --- Public API ---

    [Fact]
    public void No_public_member_of_the_form_kit_has_a_mudblazor_or_browser_file_type()
    {
        var types = new[]
        {
            typeof(AdminFormSection), typeof(AdminFormActions), typeof(AdminFileInput), typeof(AdminImagePicker),
            typeof(AdminDateField), typeof(AdminSelectedFile), typeof(AdminFileRejection), typeof(AdminFileRejectionReason),
        };
        var found = new List<string>();
        foreach (var type in types)
        {
            foreach (var member in type.GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly))
            {
                var used = member switch
                {
                    System.Reflection.PropertyInfo p => [p.PropertyType],
                    System.Reflection.MethodInfo m => [m.ReturnType, .. m.GetParameters().Select(x => x.ParameterType)],
                    System.Reflection.ConstructorInfo c => c.GetParameters().Select(x => x.ParameterType).ToArray(),
                    _ => [],
                };
                found.AddRange(used.SelectMany(Flatten)
                    .Where(t => t.Namespace?.StartsWith("MudBlazor", StringComparison.Ordinal) == true || t == typeof(IBrowserFile))
                    .Select(t => $"{type.Name}.{member.Name}: {t.FullName}"));
            }
        }

        Assert.Empty(found);
    }

    private static IEnumerable<Type> Flatten(Type type) =>
        type.IsGenericType ? [type, .. type.GetGenericArguments().SelectMany(Flatten)] : [type];

    // --- No inline style ---

    [Fact]
    public void No_razor_file_of_the_modules_sets_an_inline_style_but_the_trend_chart()
    {
        var root = FindRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(f => !f.EndsWith("AdminTrendChart.razor", StringComparison.Ordinal))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File_ReadAllText(f), "\\bstyle\\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(f => Path.GetRelativePath(root, f));

        Assert.Empty(files);
    }

    private static string File_ReadAllText(string path) => System.IO.File.ReadAllText(path);

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(Path.Combine(dir.FullName, "AdminKit.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The solution root was not found.");
    }

    private sealed class CountingStream(long length, byte[] head) : Stream
    {
        private long _position;

        public long BytesRead => _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - _position);
            for (var i = 0; i < n; i++)
            {
                buffer[offset + i] = _position + i < head.Length ? head[_position + i] : (byte)0;
            }

            _position += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FakeBrowserFile(string name, long size, Stream? content = null) : IBrowserFile
    {
        public bool Opened { get; private set; }

        public long RequestedLimit { get; private set; }

        public string Name { get; } = name;

        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;

        public long Size { get; } = size;

        public string ContentType => "image/png";

        public Stream OpenReadStream(long maxAllowedSize = 512000, CancellationToken cancellationToken = default)
        {
            Opened = true;
            RequestedLimit = maxAllowedSize;
            return content ?? new MemoryStream(new byte[Size]);
        }
    }
}
