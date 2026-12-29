using System.Security.Cryptography;
using System.Text;
using AdminKit.Mcp.Tokens;

namespace AdminKit.Mcp.Tests;

/// <summary>The token text, its hash and the parse of the header (no database).</summary>
public sealed class TokenFormatTests
{
    [Fact]
    public void A_new_token_is_akmcp_and_43_base64url_characters_with_the_SHA256_of_the_text_and_a_12_character_prefix()
    {
        var (token, hash, prefix) = McpTokenFormat.Create();

        Assert.Equal(49, token.Length);
        Assert.StartsWith("akmcp_", token, StringComparison.Ordinal);
        Assert.Matches("^akmcp_[A-Za-z0-9_-]{43}$", token);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), hash);
        Assert.Equal(token[..12], prefix);
        Assert.NotEqual(token, McpTokenFormat.Create().Token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic akmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("Bearer akmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("Bearer akmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("Bearer xkmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("Bearer akmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("Bearer akmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+")]
    [InlineData("Bearer  akmcp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("Bearer good")]
    public void A_header_that_is_not_a_bearer_token_of_the_shape_gives_no_token(string? header) =>
        Assert.Null(McpTokenFormat.FromHeader(header));

    [Theory]
    [InlineData("Bearer ")]
    [InlineData("bearer ")]
    [InlineData("BEARER ")]
    public void The_scheme_is_matched_in_any_case(string scheme)
    {
        var (token, _, _) = McpTokenFormat.Create();

        Assert.Equal(token, McpTokenFormat.FromHeader(scheme + token));
    }

    [Fact]
    public void The_hash_compare_is_fixed_time_for_a_change_in_the_first_and_in_the_last_byte()
    {
        // Both differences go through CryptographicOperations.FixedTimeEquals: the same path, the same result.
        var (_, hash, _) = McpTokenFormat.Create();
        var first = (byte[])hash.Clone();
        first[0] ^= 1;
        var last = (byte[])hash.Clone();
        last[^1] ^= 1;
        var state = new McpTokenState(Guid.NewGuid(), Guid.NewGuid(), "Ada", "akmcp_abcdef", hash, "s", true, null, TokenWorld.Start, TokenWorld.Start.AddDays(1), null, null, "s", true);

        Assert.Null(McpTokenReasons.Of(state, hash, TokenWorld.Start, TimeSpan.FromDays(7)));
        Assert.Equal(McpTokenReasons.Unknown, McpTokenReasons.Of(state, first, TokenWorld.Start, TimeSpan.FromDays(7)));
        Assert.Equal(McpTokenReasons.Unknown, McpTokenReasons.Of(state, last, TokenWorld.Start, TimeSpan.FromDays(7)));
    }

    [Fact]
    public void A_row_without_a_token_stamp_on_the_admin_matches_no_token()
    {
        var (_, hash, _) = McpTokenFormat.Create();
        var state = new McpTokenState(Guid.NewGuid(), Guid.NewGuid(), "Ada", "akmcp_abcdef", hash, "s", true, null, TokenWorld.Start, TokenWorld.Start.AddDays(1), null, null, null, true);

        Assert.Equal(McpTokenReasons.Stamp, McpTokenReasons.Of(state, hash, TokenWorld.Start, TimeSpan.FromDays(7)));
    }
}
