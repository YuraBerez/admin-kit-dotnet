namespace AdminKit.Users;

/// <summary>The rules of an <see cref="AdminUserQuery"/> for a user type.</summary>
internal static class AdminUserQueries
{
    /// <summary>The search text as the store gets it: trimmed, at most 200 characters, or null.</summary>
    public static string? Search(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= AdminUserQuery.MaxSearchLength ? trimmed : trimmed[..AdminUserQuery.MaxSearchLength].TrimEnd();
    }

    /// <summary>Throws when the query breaks a rule. The message names keys, never values (they can be personal data).</summary>
    /// <exception cref="ArgumentException">The query breaks a rule.</exception>
    public static void Check(AdminUserType type, AdminUserQuery query)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(query);
        if (query.Search is { } search && (search.Length is 0 or > AdminUserQuery.MaxSearchLength || !string.Equals(search, search.Trim(), StringComparison.Ordinal)))
        {
            throw new ArgumentException("The search text must be trimmed and 1 to 200 characters.", nameof(query));
        }

        if (query.PageIndex < 0 || query.PageSize is < 1 or > AdminUserQuery.MaxPageSize)
        {
            throw new ArgumentException("The page index must be 0 or more and the page size 1 to 100.", nameof(query));
        }

        if (query.SortBy is { } sort && !AdminUserTypeCatalog.BuiltInSortKeys.Contains(sort) && type.Field(sort) is not { Sortable: true })
        {
            throw new ArgumentException($"'{sort}' is not a sort key of the user type '{type.Key}'.", nameof(query));
        }

        foreach (var (key, value) in query.Filters ?? throw new ArgumentException("Filters is null.", nameof(query)))
        {
            if (!IsValidFilter(type.Field(key), value))
            {
                throw new ArgumentException($"The filter '{key}' is not a filterable field of the user type '{type.Key}', or its value does not fit the field.", nameof(query));
            }
        }
    }

    /// <summary>True when <paramref name="value"/> is a valid filter value of <paramref name="field"/>.</summary>
    public static bool IsValidFilter(AdminUserField? field, object? value) => field switch
    {
        { Filterable: true, Kind: AdminUserFieldKind.Text } => value is string { Length: > 0 and <= AdminUserQuery.MaxSearchLength },
        { Filterable: true, Kind: AdminUserFieldKind.Boolean } => value is bool,
        { Filterable: true, Kind: AdminUserFieldKind.Choice } => value is string choice && field.Choices.Any(c => string.Equals(c.Value, choice, StringComparison.Ordinal)),
        _ => false,
    };
}
