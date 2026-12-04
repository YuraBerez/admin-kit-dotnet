using System.Text;
using AdminKit.Auth;

namespace AdminKit.Tests.Auth;

public sealed class Base32Tests
{
    // RFC 4648 section 10, without the padding.
    [Theory]
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("fooba", "MZXW6YTB")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Encode_and_decode_match_the_RFC_4648_vectors(string text, string base32)
    {
        Assert.Equal(base32, Base32.Encode(Encoding.ASCII.GetBytes(text)));
        Assert.Equal(text, Encoding.ASCII.GetString(Base32.Decode(base32)));
    }

    [Fact]
    public void Decode_accepts_lower_case_and_padding()
    {
        Assert.Equal("foob", Encoding.ASCII.GetString(Base32.Decode("mzxw6yq=")));
    }

    [Fact]
    public void Random_bytes_round_trip()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(20);

        Assert.Equal(bytes, Base32.Decode(Base32.Encode(bytes)));
    }

    [Theory]
    [InlineData("MZ1Q")]
    [InlineData("MZ8Q")]
    [InlineData("MZ-Q")]
    public void Decode_rejects_other_characters(string text)
    {
        Assert.Throws<FormatException>(() => Base32.Decode(text));
    }
}
