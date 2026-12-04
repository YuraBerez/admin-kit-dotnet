using System.Buffers.Binary;
using AdminKit.Auth;
using Microsoft.AspNetCore.Identity;

namespace AdminKit.Tests.Auth;

public sealed class AdminPasswordHasherTests
{
    private readonly AdminPasswordHasher _hasher = new();

    [Fact]
    public void Hash_is_format_V3_with_PBKDF2_HMAC_SHA512_and_210000_iterations()
    {
        var bytes = Convert.FromBase64String(_hasher.Hash("correct horse battery staple"));

        Assert.Equal(0x01, bytes[0]);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(1)));
        Assert.Equal(210_000u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5)));
    }

    [Fact]
    public void Verify_accepts_the_password_and_refuses_another()
    {
        var hash = _hasher.Hash("correct horse battery staple");

        Assert.Equal(PasswordVerificationResult.Success, _hasher.Verify(hash, "correct horse battery staple"));
        Assert.Equal(PasswordVerificationResult.Failed, _hasher.Verify(hash, "correct horse battery stapler"));
    }

    [Fact]
    public void Unicode_is_NFC_normalized_before_hashing()
    {
        var hash = _hasher.Hash("café au lait du matin");

        Assert.Equal(PasswordVerificationResult.Success, _hasher.Verify(hash, "café au lait du matin"));
    }

    [Fact]
    public void Null_hash_runs_the_dummy_check_and_fails()
    {
        Assert.Equal(PasswordVerificationResult.Failed, _hasher.Verify(null, "correct horse battery staple"));
    }

    [Fact]
    public void Hash_with_fewer_iterations_asks_for_a_rehash()
    {
        var old = new PasswordHasher<object>().HashPassword(new object(), "correct horse battery staple");

        Assert.Equal(PasswordVerificationResult.SuccessRehashNeeded, _hasher.Verify(old, "correct horse battery staple"));
    }
}
