using System.Globalization;
using System.Text;
using AdminKit.Auth;

namespace AdminKit.Tests.Auth;

public sealed class AdminTotpTests
{
    // RFC 6238 Appendix B, SHA-1: the secret is the ASCII text "12345678901234567890".
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_234_567_890);
    private readonly AdminTotp _totp = new();

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void Codes_match_the_RFC_6238_vectors(long unixTime, string expected)
    {
        var step = AdminTotp.GetTimeStep(DateTimeOffset.FromUnixTimeSeconds(unixTime));

        Assert.Equal(expected, Code(step));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void Steps_in_the_window_match(int offset)
    {
        var step = AdminTotp.GetTimeStep(Now) + offset;

        Assert.Equal(new TotpMatch(TotpMatchKind.Match, step), _totp.Verify(RfcSecret, Code(step), null, Now));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(2)]
    public void Steps_outside_the_window_do_not_match(int offset)
    {
        var step = AdminTotp.GetTimeStep(Now) + offset;

        Assert.Equal(TotpMatchKind.NoMatch, _totp.Verify(RfcSecret, Code(step), null, Now).Kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_step_not_greater_than_the_last_accepted_is_a_replay(int lastAfterCode)
    {
        var step = AdminTotp.GetTimeStep(Now);

        Assert.Equal(TotpMatchKind.Replay, _totp.Verify(RfcSecret, Code(step), step + lastAfterCode, Now).Kind);
    }

    [Fact]
    public void A_newer_step_after_an_accepted_one_matches()
    {
        var step = AdminTotp.GetTimeStep(Now);

        Assert.Equal(new TotpMatch(TotpMatchKind.Match, step + 1), _totp.Verify(RfcSecret, Code(step + 1), step, Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("١٢٣٤٥٦")]
    public void Codes_that_are_not_six_ASCII_digits_do_not_match(string code)
    {
        Assert.False(AdminTotp.IsWellFormed(code));
        Assert.Equal(TotpMatchKind.NoMatch, _totp.Verify(RfcSecret, code, null, Now).Kind);
    }

    private static string Code(long step) => AdminTotp.ComputeCode(RfcSecret, step).ToString("D6", CultureInfo.InvariantCulture);
}
