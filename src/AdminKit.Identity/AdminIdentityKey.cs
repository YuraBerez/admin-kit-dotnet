using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace AdminKit;

/// <summary>
/// The user ID of a store call as <typeparamref name="TKey"/>. Only the canonical form is accepted:
/// the invariant <see cref="TypeConverter"/> of <typeparamref name="TKey"/> (as Identity's
/// <c>UserStoreBase.ConvertIdFromString</c>) must give back the same string. So <c>0x1A</c>,
/// <c>+26</c> or <c>026</c> for an <see cref="int"/>, or a <see cref="Guid"/> in braces or in upper
/// case, are "not found" (docs/plans/identity.md, section 5).
/// </summary>
internal static class AdminIdentityKey<TKey>
    where TKey : IEquatable<TKey>
{
    public const int MaxLength = 200;

    private static readonly TypeConverter Converter = TypeDescriptor.GetConverter(typeof(TKey));

    public static bool TryParse(string? text, [MaybeNullWhen(false)] out TKey key)
    {
        key = default;
        if (text is null || text.Length is 0 or > MaxLength)
        {
            return false;
        }

        object? value;
        try
        {
            value = Converter.ConvertFromInvariantString(text);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or NotSupportedException or OverflowException)
        {
            return false;
        }

        if (value is not TKey parsed || !string.Equals(Format(parsed), text, StringComparison.Ordinal))
        {
            return false;
        }

        key = parsed;
        return true;
    }

    /// <summary>The canonical string form of an ID.</summary>
    public static string Format(TKey key) => Converter.ConvertToInvariantString(key) ?? string.Empty;

    /// <summary><c>u.Id == key</c>, with the key as a query parameter.</summary>
    public static Expression Equal(Expression user, TKey key) =>
        Expression.Equal(Expression.Property(user, "Id"), AdminIdentityExpressions.Parameter(key, typeof(TKey)));
}
