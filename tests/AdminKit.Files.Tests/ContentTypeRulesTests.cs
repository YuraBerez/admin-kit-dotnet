namespace AdminKit.Files.Tests;

public sealed class ContentTypeRulesTests
{
    private static readonly string[] AttachmentExtensions = ["txt", "csv", "json", "zip", "pdf"];
    private static readonly string[] InlineExtensions = ["png", "mp4"];
    private static readonly string[] DeniedExtensions = ["svg", "html", "exe", "js", "php"];

    public static TheoryData<string, byte[]> Valid => new()
    {
        { "png", Samples.Png },
        { "jpg", Samples.Jpeg },
        { "jpeg", Samples.Jpeg },
        { "gif", Samples.Gif },
        { "webp", Samples.Webp },
        { "avif", Samples.Avif },
        { "pdf", Samples.Pdf },
        { "mp4", Samples.Mp4 },
        { "webm", Samples.Webm },
        { "mp3", Samples.Mp3 },
        { "txt", Samples.Text },
        { "csv", Samples.Text },
        { "json", Samples.Json },
        { "zip", Samples.Zip },
    };

    [Theory]
    [MemberData(nameof(Valid))]
    public void The_bytes_of_each_type_match_its_rule(string extension, byte[] bytes) =>
        Assert.True(ContentTypeRules.ForExtension(extension)!.Matches(bytes, false));

    // A .txt or .csv file may hold HTML text: it is stored as text/plain (or text/csv) and served as an attachment.
    [Theory]
    [MemberData(nameof(Valid))]
    public void Html_does_not_match_a_binary_or_json_rule(string extension, byte[] bytes)
    {
        Assert.NotEmpty(bytes);
        if (extension is "txt" or "csv")
        {
            return;
        }

        Assert.False(ContentTypeRules.ForExtension(extension)!.Matches(Samples.Html, false));
    }

    [Fact]
    public void Bytes_of_another_type_do_not_match()
    {
        Assert.False(ContentTypeRules.ForExtension("png")!.Matches(Samples.Jpeg, false));
        Assert.False(ContentTypeRules.ForExtension("pdf")!.Matches(Samples.Png, false));
        Assert.False(ContentTypeRules.ForExtension("png")!.Matches([], false));
    }

    [Fact]
    public void A_text_file_needs_valid_utf8_without_a_nul_byte()
    {
        var text = ContentTypeRules.ForExtension("txt")!;

        Assert.True(text.Matches("Знімок\n"u8, false));
        Assert.False(text.Matches([0x68, 0x00, 0x69], false));
        Assert.False(text.Matches([0xFF, 0xFE, 0x41], false));
    }

    [Fact]
    public void A_cut_in_a_multi_byte_character_is_not_an_error_when_the_head_is_truncated()
    {
        var cut = "ab"u8.ToArray().Concat(new byte[] { 0xD0 }).ToArray();
        var text = ContentTypeRules.ForExtension("txt")!;

        Assert.True(text.Matches(cut, true));
        Assert.False(text.Matches(cut, false));
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("  [1]", true)]
    [InlineData("\n\t{\"a\":1}", true)]
    [InlineData("<html>", false)]
    [InlineData("hello", false)]
    [InlineData("", false)]
    public void A_json_file_starts_with_an_object_or_an_array(string content, bool expected) =>
        Assert.Equal(expected, ContentTypeRules.ForExtension("json")!.Matches(System.Text.Encoding.UTF8.GetBytes(content), false));

    [Fact]
    public void A_valid_png_header_followed_by_html_matches_as_a_png_and_is_stored_as_a_png()
    {
        // The stored type is image/png whatever the tail holds; nosniff at the origin does the rest (plan, section 10).
        var rule = ContentTypeRules.ForExtension("png")!;

        Assert.True(rule.Matches([.. Samples.Png, .. Samples.Html], false));
        Assert.Equal("image/png", rule.StoredContentType);
    }

    [Fact]
    public void The_default_types_are_every_rule_but_zip()
    {
        Assert.DoesNotContain("application/zip", ContentTypeRules.DefaultMediaTypes);
        Assert.Contains("image/png", ContentTypeRules.DefaultMediaTypes);
        Assert.Equal(ContentTypeRules.All.Count - 1, ContentTypeRules.DefaultMediaTypes.Count);
    }

    [Fact]
    public void No_denied_type_or_extension_is_in_the_table()
    {
        Assert.All(ContentTypeRules.All, r =>
        {
            Assert.DoesNotContain(r.MediaType, ContentTypeRules.DeniedMediaTypes);
            Assert.All(r.Extensions, e => Assert.DoesNotContain(e, ContentTypeRules.DeniedExtensions));
        });
        Assert.All(DeniedExtensions, e => Assert.Null(ContentTypeRules.ForExtension(e)));
    }

    [Fact]
    public void Text_json_pdf_and_zip_are_attachments_and_images_are_not()
    {
        Assert.All(AttachmentExtensions, e => Assert.True(ContentTypeRules.ForExtension(e)!.Attachment));
        Assert.All(InlineExtensions, e => Assert.False(ContentTypeRules.ForExtension(e)!.Attachment));
    }
}
