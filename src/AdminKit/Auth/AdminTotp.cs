using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AdminKit.Auth;

/// <summary>The result of a TOTP code check.</summary>
internal enum TotpMatchKind
{
    /// <summary>The code matches no step of the window.</summary>
    NoMatch = 0,

    /// <summary>The code matches a step greater than the last accepted step.</summary>
    Match = 1,

    /// <summary>The code matches only a step that is not greater than the last accepted step.</summary>
    Replay = 2,
}

/// <summary>A TOTP check result; <see cref="Step"/> is set for <see cref="TotpMatchKind.Match"/>.</summary>
internal readonly record struct TotpMatch(TotpMatchKind Kind, long Step);

/// <summary>Checks a 6-digit TOTP code. An interface, so tests can count the checks.</summary>
internal interface IAdminTotpVerifier
{
    /// <summary>
    /// Checks <paramref name="code"/> (exactly 6 digits) against the steps <c>current - 1</c>,
    /// <c>current</c> and <c>current + 1</c>. Only a step greater than
    /// <paramref name="lastAcceptedStep"/> is a match.
    /// </summary>
    TotpMatch Verify(ReadOnlySpan<byte> secret, string code, long? lastAcceptedStep, DateTimeOffset now);
}

/// <summary>RFC 6238 TOTP: HMAC-SHA1, 6 digits, 30-second steps.</summary>
internal sealed class AdminTotp : IAdminTotpVerifier
{
    public const int Digits = 6;
    public const int SecretBytes = 20;
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(30);

    public static long GetTimeStep(DateTimeOffset time) => time.ToUnixTimeSeconds() / (long)Period.TotalSeconds;

    /// <summary>The 6-digit code of <paramref name="step"/>.</summary>
    public static int ComputeCode(ReadOnlySpan<byte> secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[20];

        // RFC 6238 and every authenticator app use HMAC-SHA1. HMAC-SHA1 is not affected by the
        // SHA-1 collision attacks.
        using (var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, secret))
        {
            hmac.AppendData(counter);
            hmac.GetHashAndReset(hash);
        }

        var offset = hash[^1] & 0x0F;
        var binary = BinaryPrimitives.ReadInt32BigEndian(hash.Slice(offset, 4)) & 0x7FFFFFFF;
        return binary % 1_000_000;
    }

    /// <summary>True when <paramref name="code"/> is exactly 6 ASCII digits.</summary>
    public static bool IsWellFormed(string? code) => code is { Length: Digits } && code.All(char.IsAsciiDigit);

    public TotpMatch Verify(ReadOnlySpan<byte> secret, string code, long? lastAcceptedStep, DateTimeOffset now)
    {
        if (!IsWellFormed(code))
        {
            return new TotpMatch(TotpMatchKind.NoMatch, 0);
        }

        var input = Encoding.ASCII.GetBytes(code);
        var current = GetTimeStep(now);
        var result = new TotpMatch(TotpMatchKind.NoMatch, 0);

        // Every step of the window is computed and compared, so the time does not show which step matched.
        for (var step = current - 1; step <= current + 1; step++)
        {
            var expected = Encoding.ASCII.GetBytes(ComputeCode(secret, step).ToString("D6", System.Globalization.CultureInfo.InvariantCulture));
            if (!CryptographicOperations.FixedTimeEquals(expected, input))
            {
                continue;
            }

            if (lastAcceptedStep is null || step > lastAcceptedStep)
            {
                result = new TotpMatch(TotpMatchKind.Match, step);
            }
            else if (result.Kind == TotpMatchKind.NoMatch)
            {
                result = new TotpMatch(TotpMatchKind.Replay, 0);
            }
        }

        return result;
    }
}
