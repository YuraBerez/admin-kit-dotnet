namespace AdminKit;

/// <summary>
/// A module: permissions, pages and menu entries of one feature. Register it with
/// <c>AddAdminKit(...).AddModule&lt;T&gt;()</c>. AdminKit calls <see cref="Configure"/> once, in that
/// call, and never calls the module again. New extension points are added to
/// <see cref="IAdminModuleBuilder"/>, never to this interface.
/// </summary>
public interface IAdminModule
{
    /// <summary>
    /// The module ID: lowercase and unique, <c>^[a-z][a-z0-9_]*$</c>, at most 50 characters. It is
    /// the first segment of every permission and menu group of the module and the first route
    /// segment of its pages.
    /// </summary>
    string Id { get; }

    /// <summary>A key of the module strings (<see cref="IAdminModuleBuilder.UseStrings{TResources}"/>) or a plain text.</summary>
    string DisplayName { get; }

    /// <summary>Records the definitions of the module and adds its services.</summary>
    /// <param name="builder">The builder of this module.</param>
    void Configure(IAdminModuleBuilder builder);
}
