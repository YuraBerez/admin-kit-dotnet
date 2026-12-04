using AdminKit.Roles;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AdminKit.Tests.Roles;

public sealed class AdminRoleMessagesTests
{
    private static readonly IStringLocalizer Localizer =
        new ResourceManagerStringLocalizerFactory(Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance).Create(typeof(AdminKitStrings));

    public static TheoryData<string> Errors() => [.. Enum.GetNames<AdminRoleError>()];

    [Theory]
    [MemberData(nameof(Errors))]
    public void Every_error_code_has_a_text(string name)
    {
        var error = Enum.Parse<AdminRoleError>(name);
        var text = Localizer[AdminRoleMessages.Key(error)];

        Assert.False(text.ResourceNotFound, $"No text for {error}.");
        Assert.DoesNotContain("{1}", text.Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(AdminRoleError.Assigned), null, 2, "The role cannot be deleted: 2 admins have it. Remove it from them first.")]
    [InlineData(nameof(AdminRoleError.UnknownPermission), "orders.export", null, "The permission orders.export is not registered.")]
    [InlineData(nameof(AdminRoleError.LastSuperAdmin), null, null, "At least one active admin must keep the SuperAdmin role.")]
    [InlineData(nameof(AdminRoleError.ReadOnly), "Admin", null, "Built-in roles and roles defined in code cannot be changed or deleted.")]
    public void The_text_gets_the_detail_or_the_count(string error, string? detail, int? count, string expected) =>
        Assert.Equal(expected, AdminRoleMessages.For(Localizer, new AdminRoleException(Enum.Parse<AdminRoleError>(error), "x", detail, count)));
}
