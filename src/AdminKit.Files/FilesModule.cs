using AdminKit.Files.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MudBlazor;

namespace AdminKit.Files;

internal sealed class FilesModule(FilesSettings settings) : IAdminModule
{
    public const string ModuleId = "files";

    public string Id => ModuleId;

    public string DisplayName => "FilesTitle";

    public void Configure(IAdminModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .UseStrings<FilesStrings>()
            .AddPermission(FilesPermissions.View, "FilesPermissionView", AdminBuiltInRoles.Admin | AdminBuiltInRoles.Manager)
            .AddPermission(FilesPermissions.Upload, "FilesPermissionUpload", AdminBuiltInRoles.Admin)
            .AddPermission(FilesPermissions.Delete, "FilesPermissionDelete", AdminBuiltInRoles.Admin)
            .AddPages(typeof(FilesModule).Assembly)
            .AddMenuGroup(ModuleId, "FilesTitle", Icons.Material.Outlined.Folder, 1100)
            .AddMenuItem<FilesPage>("FilesTitle", ModuleId, order: 1);

        // The public origin of the files must be allowed in img-src for the preview (plan, 7.1). An
        // invalid base URL is reported by the start check, so it is skipped here.
        if (settings.PublicBaseUrl is { } baseUrl)
        {
            builder.AddImageSource(new Uri(baseUrl).GetLeftPart(UriPartial.Authority));
        }

        builder.Services.AddSingleton(settings);
        builder.Services.TryAddScoped<FilesService>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<AdminKitOptions>, FilesStartCheck>());
    }
}
