using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace AdminKit.Accounts;

/// <summary>
/// A section that a friend assembly adds below the session list of <c>/profile/sessions</c> and
/// <c>/admins/{id}/sessions</c>, registered with <c>services.AddSingleton(new AdminSessionsSection(...))</c>.
/// The pages render the sections by <see cref="Order"/> with one parameter <c>AdminId</c>
/// (<see cref="Guid"/>?; null on the own page). A section checks its own permission.
/// </summary>
/// <param name="Component">A component with a <c>[Parameter] Guid? AdminId</c>.</param>
/// <param name="Order">The position among the sections; lower first.</param>
internal sealed record AdminSessionsSection(Type Component, int Order)
{
    /// <summary>The name of the one parameter that the pages set.</summary>
    public const string AdminIdParameter = "AdminId";

    /// <summary>The start errors of the sections.</summary>
    public static IReadOnlyList<string> Validate(IEnumerable<AdminSessionsSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var errors = new List<string>();
        foreach (var section in sections)
        {
            var type = section.Component;
            var parameter = type.GetProperty(AdminIdParameter, BindingFlags.Public | BindingFlags.Instance);
            if (!typeof(IComponent).IsAssignableFrom(type)
                || parameter is null
                || parameter.PropertyType != typeof(Guid?)
                || !parameter.IsDefined(typeof(ParameterAttribute), inherit: true))
            {
                errors.Add($"The sessions section {type.FullName} must be a component with a [Parameter] public Guid? {AdminIdParameter} property.");
            }
        }

        return errors;
    }
}
