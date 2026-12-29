using Microsoft.AspNetCore.Components;

namespace AdminKit.FeatureFlags.Pages;

// The dynamic keys of the page (plan 3.4 and 8): the context of the section and the panels that open from it.
public sealed partial class FlagsPage
{
    private FlagDynamicContext DynamicContext(FlagsList list) => new(
        list.Dynamic!,
        _canManage,
        list.OverridesReadable,
        _filter,
        EventCallback.Factory.Create(this, OpenNewKey),
        EventCallback.Factory.Create<FlagDynamicRow>(this, OpenDynamicSet),
        EventCallback.Factory.Create<FlagDynamicRow>(this, OpenSchema),
        EventCallback.Factory.Create<FlagDynamicRow>(this, OpenDelete),
        _version);

    private void OpenNewKey()
    {
        if (BeginPanel())
        {
            Show(new FlagPanel(FlagPanelKind.Create, string.Empty, null) { Type = FlagValueType.String });
        }
    }

    private void OpenDynamicSet(FlagDynamicRow row)
    {
        if (!BeginPanel() || row.Declaration is not { } declaration)
        {
            return;
        }

        var panel = new FlagPanel(FlagPanelKind.Set, row.Row.Key, row.Row.Version)
        {
            Declaration = declaration,
            Type = declaration.Type,
            BoolValue = IsOn(row.Row.Value),
            Text = row.Row.Value,
            StateValue = ValueText(row.Row.Value, declaration.Type),
            StateSource = SourceName(FlagSource.Override),
        };
        Show(panel);
    }

    private void OpenSchema(FlagDynamicRow row)
    {
        if (!BeginPanel() || row.Schema is not { } schema)
        {
            return;
        }

        Show(new FlagPanel(FlagPanelKind.Schema, row.Row.Key, row.Row.Version)
        {
            Type = schema.Type,
            Description = schema.Description ?? string.Empty,
            Public = schema.Public,
            MinText = schema.Limits.Min is { } min ? FlagValues.Format(min) : string.Empty,
            MaxText = schema.Limits.Max is { } max ? FlagValues.Format(max) : string.Empty,
            MaxLengthText = schema.Limits.MaxLength?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            MaxBytesText = schema.Limits.MaxBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            CurrentValue = row.Row.Value,
        });
    }

    private void OpenDelete(FlagDynamicRow row)
    {
        if (BeginPanel())
        {
            Show(new FlagPanel(FlagPanelKind.Delete, row.Row.Key, row.Row.Version)
            {
                CurrentValue = row.Row.Value,
                WasPublic = row.Schema?.Public ?? false,
            });
        }
    }

    // The name errors show as the admin types: syntax, a secret-like word, a key that exists, a
    // parent or a child of a key, and a configuration value that already uses the key.
    private async Task CheckNameAsync()
    {
        if (_panel is not { Kind: FlagPanelKind.Create } panel)
        {
            return;
        }

        var name = panel.Name.Trim();
        if (name.Length == 0)
        {
            panel.NameError = null;
            return;
        }

        try
        {
            var existing = _list?.Dynamic?.Rows.Select(r => r.Row.Key).ToList() ?? [];
            var problem = await Dynamic.CheckNameAsync(name, existing, _disposed.Token);
            if (_panel == panel && panel.Name.Trim() == name)
            {
                panel.NameError = problem;
            }
        }
        catch (AdminForbiddenException)
        {
            panel.NameError = L["FlagsForbidden"].Value;
        }
    }
}
