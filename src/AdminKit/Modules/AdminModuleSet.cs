using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Modules;

/// <summary>
/// The registered modules, in order. <see cref="Add"/> calls <see cref="IAdminModule.Configure"/>
/// at once, exactly one time. The catalog freezes the set when the container builds it; an
/// <c>AddModule</c> after that throws.
/// </summary>
internal sealed class AdminModuleSet(IServiceCollection services)
{
    private readonly List<AdminModuleEntry> _entries = [];

    public bool IsFrozen { get; private set; }

    public IReadOnlyList<AdminModuleEntry> Entries => _entries;

    public AdminModuleEntry Add(IAdminModule module, bool isBuiltIn = false)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (IsFrozen)
        {
            throw new InvalidOperationException(
                $"AddModule({module.GetType().FullName}) was called after the service provider was built. Add every module before builder.Build().");
        }

        var entry = new AdminModuleEntry(module, module.Id ?? string.Empty, module.DisplayName ?? string.Empty, _entries.Count, isBuiltIn);
        var builder = new AdminModuleBuilder(entry, services);
        try
        {
            module.Configure(builder);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"{entry.Name}: Configure threw an exception. See the inner exception.", ex);
        }
        finally
        {
            builder.Freeze();
        }

        _entries.Add(entry);
        return entry;
    }

    /// <summary>Freezes the set and returns its entries.</summary>
    public IReadOnlyList<AdminModuleEntry> Freeze()
    {
        IsFrozen = true;
        return _entries;
    }
}
