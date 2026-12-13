using System.Collections.Concurrent;
using System.Globalization;
using AdminKit.Authorization;
using Microsoft.Extensions.Localization;

namespace AdminKit.Modules;

/// <summary>
/// Shows module text through the module's own strings (<see cref="IAdminModuleBuilder.UseStrings{TResources}"/>),
/// never through the AdminKit strings: a module key that equals an AdminKit key shows the module
/// text. Without strings, or without the key, the text shows as it is.
/// </summary>
internal sealed class AdminModuleStrings(AdminModuleCatalog catalog, IStringLocalizerFactory factory)
{
    private readonly ConcurrentDictionary<Type, IStringLocalizer> _localizers = new();

    /// <summary>A title or description in the given strings; <paramref name="strings"/> null shows it as it is.</summary>
    public string Text(string text, Type? strings) =>
        strings is null ? text : _localizers.GetOrAdd(strings, factory.Create)[text];

    /// <summary>The title of a dashboard widget. A user widget adds the display name of its user type.</summary>
    public string WidgetTitle(AdminWidgetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var title = Text(entry.Widget.Title, entry.Module.Strings);
        return entry.Widget.UserStats is { } stats
            ? string.Format(CultureInfo.CurrentCulture, title, Text(stats.Type.DisplayName, stats.Type.Strings))
            : title;
    }

    /// <summary>The description of a permission, in the strings of its module.</summary>
    public string Description(AdminPermissionDefinition permission)
    {
        ArgumentNullException.ThrowIfNull(permission);
        var text = Text(permission.Description, catalog.Find(permission.ModuleId)?.Strings);
        return permission.DescriptionArgument is { } argument
            ? string.Format(CultureInfo.CurrentCulture, text, Text(argument, permission.DescriptionArgumentStrings))
            : text;
    }

    /// <summary>The display name of a module; the ID when no module has it.</summary>
    public string ModuleName(string moduleId) =>
        catalog.Find(moduleId) is { } module ? Text(module.DisplayName, module.Strings) : moduleId;
}
