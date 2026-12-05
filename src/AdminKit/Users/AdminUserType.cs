namespace AdminKit.Users;

/// <summary>The verbs of the permissions <c>users.&lt;key&gt;.&lt;verb&gt;</c>.</summary>
internal static class AdminUserVerbs
{
    public const string Read = "read";
    public const string Edit = "edit";
    public const string ChangeEmail = "change_email";
    public const string ResetPassword = "reset_password";
    public const string Block = "block";
}

/// <summary>A registered app user type: its key, its store type and a copy of its options, taken at registration.</summary>
internal sealed class AdminUserType
{
    private AdminUserType(string key, Type storeType, AdminUserTypeOptions options)
    {
        Key = key;
        StoreType = storeType;
        Implemented = CapabilitiesOf(storeType);
        Requested = options.Capabilities;
        Capabilities = (options.Capabilities ?? Implemented) & Implemented;
        DisplayName = options.DisplayName ?? string.Empty;
        Strings = options.Strings;
        Fields = [.. options.Fields];
        Icon = options.Icon;
        Order = options.Order;
        StoreTimeout = options.StoreTimeout;
        NotifiesOldEmail = options.NotifiesOldEmail;
    }

    /// <summary>The key: the route segment, the permission scope and the audit target type.</summary>
    public string Key { get; }

    public Type StoreType { get; }

    /// <summary>The capabilities of the interfaces that the store type implements.</summary>
    public AdminUserCapabilities Implemented { get; }

    /// <summary><see cref="AdminUserTypeOptions.Capabilities"/> as the host set it.</summary>
    public AdminUserCapabilities? Requested { get; }

    /// <summary>The capabilities in use: the requested ones (default all) that the store type implements.</summary>
    public AdminUserCapabilities Capabilities { get; }

    public string DisplayName { get; }

    public Type? Strings { get; }

    public IReadOnlyList<AdminUserField> Fields { get; }

    public string? Icon { get; }

    public int Order { get; }

    public TimeSpan StoreTimeout { get; }

    public bool NotifiesOldEmail { get; }

    /// <summary>"User type 'key' (StoreType)", the start of every error line of this type.</summary>
    public string Name => $"User type '{Key}' ({StoreType.FullName})";

    public static AdminUserType Create(string key, Type storeType, AdminUserTypeOptions options)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(storeType);
        ArgumentNullException.ThrowIfNull(options);
        return new AdminUserType(key, storeType, options);
    }

    public static AdminUserCapabilities CapabilitiesOf(Type storeType)
    {
        ArgumentNullException.ThrowIfNull(storeType);
        var capabilities = AdminUserCapabilities.None;
        if (typeof(IAdminUserProfileStore).IsAssignableFrom(storeType))
        {
            capabilities |= AdminUserCapabilities.EditProfile;
        }

        if (typeof(IAdminUserEmailStore).IsAssignableFrom(storeType))
        {
            capabilities |= AdminUserCapabilities.ChangeEmail;
        }

        if (typeof(IAdminUserPasswordStore).IsAssignableFrom(storeType))
        {
            capabilities |= AdminUserCapabilities.ResetPassword;
        }

        if (typeof(IAdminUserBlockStore).IsAssignableFrom(storeType))
        {
            capabilities |= AdminUserCapabilities.Block;
        }

        return capabilities;
    }

    /// <summary>The permission <c>users.&lt;key&gt;.&lt;verb&gt;</c>, from the registered key.</summary>
    public string Permission(string verb) => $"{AdminUserTypeCatalog.ModuleId}.{Key}.{verb}";

    public bool Has(AdminUserCapabilities capability) => (Capabilities & capability) == capability;

    public AdminUserField? Field(string? key) => Fields.FirstOrDefault(f => f is not null && string.Equals(f.Key, key, StringComparison.Ordinal));
}
