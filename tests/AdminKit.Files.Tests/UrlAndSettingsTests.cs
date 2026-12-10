namespace AdminKit.Files.Tests;

public sealed class UrlAndSettingsTests
{
    [Theory]
    [InlineData("https://cdn.example.com", "https://cdn.example.com")]
    [InlineData("https://cdn.example.com/", "https://cdn.example.com")]
    [InlineData("https://cdn.example.com/media/files/", "https://cdn.example.com/media/files")]
    [InlineData("http://localhost:5000/uploads", "http://localhost:5000/uploads")]
    public void A_base_url_is_normalized(string value, string expected) =>
        Assert.Equal(expected, PublicUrlBuilder.NormalizeBase(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("/relative")]
    [InlineData("http://cdn.example.com")]
    [InlineData("https://cdn.example.com?x=1")]
    [InlineData("https://cdn.example.com/#a")]
    [InlineData("https://user:pw@cdn.example.com")]
    [InlineData("ftp://cdn.example.com")]
    [InlineData("http://127.evil.example")]
    [InlineData("http://localhost.evil.example/files")]
    public void A_base_url_that_is_not_allowed_gives_null(string? value) =>
        Assert.Null(PublicUrlBuilder.NormalizeBase(value));

    [Fact]
    public void The_url_is_the_base_plus_the_path()
    {
        Assert.Equal("https://cdn.example.com/files/images/logo.png", PublicUrlBuilder.Build("https://cdn.example.com/files", AdminFilePath.Parse("images/logo.png")));
    }

    [Fact]
    public void Valid_options_have_no_problem() => Assert.Empty(Samples.Settings().Validate());

    [Fact]
    public void Every_problem_is_reported_together()
    {
        var settings = Samples.Settings(o =>
        {
            o.PublicBaseUrl = "http://cdn.example.com";
            o.MaxFileSize = 200L * 1024 * 1024;
            o.MaxFilesPerUpload = 0;
            o.PageSize = 5;
            o.CacheControl = "a\nb";
            o.MaxConcurrentUploads = 0;
            o.TempDirectory = "relative";
            o.AllowedContentTypes.Add("image/svg+xml");
            o.AllowedContentTypes.Add("text/html");
            o.AllowedContentTypes.Add("image/bmp");
        });

        var errors = settings.Validate();

        Assert.Contains(errors, e => e.Contains("PublicBaseUrl", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("MaxFileSize", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("MaxFilesPerUpload", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("PageSize", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("CacheControl", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("MaxConcurrentUploads", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("TempDirectory", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("image/svg+xml", StringComparison.Ordinal) && e.Contains("never allowed", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("text/html", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("image/bmp", StringComparison.Ordinal) && e.Contains("not a supported", StringComparison.Ordinal));
    }

    [Fact]
    public void A_missing_base_url_is_required() =>
        Assert.Contains(Samples.Settings(o => o.PublicBaseUrl = null).Validate(), e => e.Contains("required", StringComparison.Ordinal));

    [Fact]
    public void The_start_check_needs_exactly_one_store()
    {
        var settings = Samples.Settings();
        var none = new FilesStartCheck(settings, []).Validate(null, new AdminKitOptions());
        var two = new FilesStartCheck(settings, [new FilesStoreRegistration("local", null), new FilesStoreRegistration("S3", null)]).Validate(null, new AdminKitOptions());
        var one = new FilesStartCheck(settings, [new FilesStoreRegistration("local", null)]).Validate(null, new AdminKitOptions());

        Assert.True(none.Failed);
        Assert.Contains("no file store", none.FailureMessage, StringComparison.Ordinal);
        Assert.True(two.Failed);
        Assert.Contains("local, S3", two.FailureMessage, StringComparison.Ordinal);
        Assert.True(one.Succeeded);
    }

    [Fact]
    public void The_start_check_reports_store_and_option_problems_in_one_failure()
    {
        var settings = Samples.Settings(o => o.PublicBaseUrl = null);
        var result = new FilesStartCheck(settings, [new FilesStoreRegistration("local", () => ["RootDirectory is required."])]).Validate(null, new AdminKitOptions());

        Assert.True(result.Failed);
        Assert.Contains("PublicBaseUrl", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("local", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("RootDirectory", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void No_files_assembly_references_entity_framework()
    {
        var assembly = typeof(FilesSettings).Assembly;

        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) || a.Name.StartsWith("Npgsql", StringComparison.Ordinal));
        Assert.DoesNotContain(assembly.GetTypes(), t => t.Name.Contains("DbContext", StringComparison.Ordinal));
    }
}
