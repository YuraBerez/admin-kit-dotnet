using System.Security.Cryptography;
using System.Text;
using AdminKit.Auth;

namespace AdminKit.Tests.Auth;

public sealed partial class AdminSecretsTests
{
    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial System.Text.RegularExpressions.Regex Base64Url32Bytes();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}-[A-Z2-7]{4}$")]
    private static partial System.Text.RegularExpressions.Regex RecoveryCodeFormat();

    [Fact]
    public void Token_is_32_random_bytes_as_base64url_with_its_SHA256()
    {
        var (token, hash) = AdminSecrets.CreateToken();

        Assert.Matches(Base64Url32Bytes(), token);
        Assert.Equal(32, System.Buffers.Text.Base64Url.DecodeFromChars(token).Length);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), hash);
        Assert.Equal(hash, AdminSecrets.HashToken(token));
        Assert.NotEqual(token, AdminSecrets.CreateToken().Token);
    }

    [Fact]
    public void Security_stamp_is_32_random_bytes_as_base64url()
    {
        var stamp = AdminSecrets.CreateSecurityStamp();

        Assert.Matches(Base64Url32Bytes(), stamp);
        Assert.NotEqual(stamp, AdminSecrets.CreateSecurityStamp());
    }

    [Fact]
    public void Recovery_code_has_16_Base32_characters_in_groups_of_four()
    {
        var codes = Enumerable.Range(0, 20).Select(_ => AdminSecrets.CreateRecoveryCode()).ToList();

        Assert.All(codes, c => Assert.Matches(RecoveryCodeFormat(), c));
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Theory]
    [InlineData("ABCD-EFGH-IJKL-MNOP")]
    [InlineData("abcd efgh-ijkl-mnop")]
    [InlineData(" abcdefghijklmnop ")]
    [InlineData("AbCd-EfGh IjKl\tMnOp")]
    public void Normalize_removes_separators_and_uses_upper_case(string input)
    {
        Assert.Equal("ABCDEFGHIJKLMNOP", AdminSecrets.NormalizeRecoveryCode(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ABCD-EFGH-IJKL-MNO")]
    [InlineData("ABCD-EFGH-IJKL-MNOPQ")]
    [InlineData("ABCD-EFGH-IJKL-MNO1")]
    [InlineData("ABCD-EFGH-IJKL-MNO=")]
    public void Normalize_rejects_codes_that_are_not_16_Base32_characters(string? input)
    {
        Assert.Null(AdminSecrets.NormalizeRecoveryCode(input));
    }

    [Fact]
    public void Hash_of_a_recovery_code_does_not_depend_on_the_form_it_was_typed_in()
    {
        var a = AdminSecrets.HashRecoveryCode(AdminSecrets.NormalizeRecoveryCode("abcd efgh-ijkl-mnop")!);
        var b = AdminSecrets.HashRecoveryCode(AdminSecrets.NormalizeRecoveryCode("ABCD-EFGH-IJKL-MNOP")!);

        Assert.Equal(32, a.Length);
        Assert.True(CryptographicOperations.FixedTimeEquals(a, b));
    }
}
