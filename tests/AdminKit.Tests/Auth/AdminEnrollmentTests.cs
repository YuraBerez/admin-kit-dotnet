using AdminKit.Auth;
using Net.Codecrete.QrCodeGenerator;

namespace AdminKit.Tests.Auth;

public sealed class AdminEnrollmentTests
{
    [Theory]
    [InlineData("Example Admin", "ada@example.com", "otpauth://totp/Example%20Admin:ada%40example.com?secret=JBSWY3DP&issuer=Example%20Admin&algorithm=SHA1&digits=6&period=30")]
    [InlineData("A:B", "a+b@example.com", "otpauth://totp/A%3AB:a%2Bb%40example.com?secret=JBSWY3DP&issuer=A%3AB&algorithm=SHA1&digits=6&period=30")]
    [InlineData("Адмін", "é@example.com", "otpauth://totp/%D0%90%D0%B4%D0%BC%D1%96%D0%BD:%C3%A9%40example.com?secret=JBSWY3DP&issuer=%D0%90%D0%B4%D0%BC%D1%96%D0%BD&algorithm=SHA1&digits=6&period=30")]
    public void The_otpauth_uri_escapes_issuer_and_account(string issuer, string email, string expected) =>
        Assert.Equal(expected, AdminEnrollmentService.OtpAuthUri(issuer, email, "JBSWY3DP"));

    [Fact]
    public void The_qr_svg_is_inline_svg_without_script_style_or_event_attributes()
    {
        var svg = AdminEnrollmentService.QrSvg(AdminEnrollmentService.OtpAuthUri("Example Admin", "ada@example.com", "JBSWY3DPEHPK3PXP"));

        Assert.StartsWith("<svg", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<?xml", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<!DOCTYPE", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("style", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"\son[a-z]+\s*=", svg);
    }

    [Fact]
    public void The_qr_code_holds_the_uri_with_error_correction_m()
    {
        const string Text = "otpauth://totp/Example:ada@example.com?secret=JBSWY3DPEHPK3PXP";
        var expected = QrCode.EncodeText(Text, QrCode.Ecc.Medium);

        Assert.Equal(expected.ToSvgString(4)[expected.ToSvgString(4).IndexOf("<svg", StringComparison.Ordinal)..].Trim(), AdminEnrollmentService.QrSvg(Text));
        Assert.Equal(QrCode.Ecc.Medium, expected.ErrorCorrectionLevel);
    }
}
