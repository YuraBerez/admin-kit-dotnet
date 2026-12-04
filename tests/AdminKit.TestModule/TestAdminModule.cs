namespace AdminKit.TestModule;

/// <summary>
/// A real module for the integration tests: ID <c>module</c>, the permissions
/// <see cref="TestModulePermissions.Read"/> and <see cref="TestModulePermissions.Secret"/>, the pages
/// of this assembly, a menu group with an item per page, a user tab, a dashboard widget and the
/// action <see cref="TouchAction"/> (all need <see cref="TestModulePermissions.Read"/>).
/// </summary>
public sealed class TestAdminModule : IAdminModule
{
    private readonly AdminBuiltInRoles _readGrantTo;
    private readonly bool _secretSensitive;

    /// <summary><c>module.read</c> granted to Admin; <c>module.secret</c> sensitive.</summary>
    public TestAdminModule()
        : this(AdminBuiltInRoles.Admin, secretSensitive: true)
    {
    }

    /// <summary>A test module with other permission flags.</summary>
    /// <param name="readGrantTo">The built-in roles that get <c>module.read</c>.</param>
    /// <param name="secretSensitive">True when <c>module.secret</c> needs an MFA session.</param>
    public TestAdminModule(AdminBuiltInRoles readGrantTo, bool secretSensitive)
    {
        _readGrantTo = readGrantTo;
        _secretSensitive = secretSensitive;
    }

    /// <summary>The module ID, also the first route segment of its pages.</summary>
    public const string ModuleId = "module";

    /// <summary>A row and bulk action on app users that succeeds with the user ID as the after state.</summary>
    public const string TouchAction = "module.touch";

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public string DisplayName => "Test module";

    /// <inheritdoc />
    public void Configure(IAdminModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .AddPermission(TestModulePermissions.Read, "Read module data", _readGrantTo)
            .AddPermission(TestModulePermissions.Secret, "Secret module data", AdminBuiltInRoles.None, _secretSensitive)
            .AddPages(typeof(TestAdminModule).Assembly)
            .AddMenuGroup(ModuleId, "Test module")
            .AddMenuItem<ModuleReadPage>("Read", ModuleId, order: 1)
            .AddMenuItem<ModuleSecretPage>("Secret", ModuleId, order: 2)
            .AddUserTab<ModuleUserTab>("Module tab", TestModulePermissions.Read)
            .AddDashboardWidget<ModuleWidget>("Module widget", TestModulePermissions.Read)
            .AddAction(new AdminActionDefinition<AdminUserRef>
            {
                Id = TouchAction,
                Title = "Touch",
                Permission = TestModulePermissions.Read,
                Scope = AdminActionScope.RowAndBulk,
                RunAsync = static (context, _) => Task.FromResult(AdminActionResult.Success(new { context.Target.UserId })),
            });
    }
}
