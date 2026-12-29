using AdminKit.Challenges.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MudBlazor;

namespace AdminKit.Challenges;

/// <summary>The permission names of the challenges module.</summary>
internal static class ChallengePermissions
{
    /// <summary>Read programs and their days.</summary>
    public const string View = "adminkit_challenges.view";

    /// <summary>Edit drafts, publish and unpublish.</summary>
    public const string Manage = "adminkit_challenges.manage";
}

/// <summary>The module of the challenge programs (ID <c>adminkit_challenges</c>, in the reserved prefix of ADR-0020).</summary>
internal sealed class ChallengesModule : IAdminModule
{
    public const string ModuleId = "adminkit_challenges";

    private readonly ChallengeOptions _options;

    public ChallengesModule(ChallengeOptions? options = null) => _options = options ?? new ChallengeOptions();

    public string Id => ModuleId;

    public string DisplayName => "Challenges";

    public void Configure(IAdminModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .AddPermission(ChallengePermissions.View, "View challenge programs", AdminBuiltInRoles.Admin)
            .AddPermission(ChallengePermissions.Manage, "Edit, publish and unpublish challenge programs", AdminBuiltInRoles.Admin)
            .AddPages(typeof(ChallengesModule).Assembly)
            .AddMenuGroup(ModuleId, "Challenges", Icons.Material.Outlined.EmojiEvents, 1210)
            .AddMenuItem<ChallengeListPage>("Programs", ModuleId, order: 1);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton(_options);
        builder.Services.TryAddScoped<ChallengeStore>();
        builder.Services.TryAddScoped<IChallengeStore>(sp => sp.GetRequiredService<ChallengeStore>());
        builder.Services.TryAddScoped<ChallengeService>();
        builder.Services.TryAddScoped<IChallengeDeliveryStore>(sp => sp.GetRequiredService<ChallengeStore>());
        builder.Services.TryAddScoped(sp => new ChallengeDelivery(sp.GetRequiredService<IChallengeDeliveryStore>()));
    }
}
