using AdminKit.Components;

namespace AdminKit.Entities;

/// <summary>One option of a select field as the admin uses it: the value (of the type without nullable) and its label (a strings key or text).</summary>
internal sealed record AdminEntityChoice(object Value, string Label);

/// <summary>
/// The options of a select field (<c>.Option(value, label)</c> or <c>.Options(source)</c>). A column with the key
/// of the field shares them. The option check of a write runs in the entity service, so every channel (the form,
/// MCP) is checked on the server.
/// </summary>
internal sealed class AdminEntitySelect
{
    /// <summary>The most options of one field; a source that gives more fails the load.</summary>
    public const int MaxOptions = 1000;

    /// <summary>The options of <c>.Option(value, label)</c>, in call order.</summary>
    public List<AdminEntityChoice> Static { get; } = [];

    /// <summary>The source of <c>.Options(source)</c>, or null.</summary>
    public Func<IServiceProvider, CancellationToken, Task<IReadOnlyList<AdminEntityChoice>>>? Source { get; set; }

    /// <summary>The label of the "none" option of a field that can be empty (a strings key or text), or null for the default "—".</summary>
    public string? NoneLabel { get; set; }

    /// <summary>The static options, or null when a source gives the options.</summary>
    public IReadOnlyList<AdminEntityChoice>? Known => Source is null ? Static : null;

    /// <summary>
    /// The options of each member of <paramref name="members"/> that is a select (through the service: the read
    /// permission, and a source in its own scope with the timeout of the entity), by member key.
    /// </summary>
    /// <exception cref="AdminEntityException">A source failed or did not answer in time.</exception>
    public static async Task<Dictionary<string, IReadOnlyList<AdminEntityChoice>>> LoadAllAsync(IAdminEntityService rows, AdminEntity entity, IEnumerable<AdminEntityMember> members, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(members);
        var result = new Dictionary<string, IReadOnlyList<AdminEntityChoice>>(StringComparer.Ordinal);
        foreach (var member in members.Where(m => m.Select is not null))
        {
            if (!result.ContainsKey(member.Key))
            {
                result[member.Key] = await rows.ChoicesAsync(entity, member, cancellationToken).ConfigureAwait(false);
            }
        }

        return result;
    }

    /// <summary>The options: the static list, or the result of the source.</summary>
    /// <exception cref="InvalidOperationException">The source gave more than <see cref="MaxOptions"/> options.</exception>
    public async Task<IReadOnlyList<AdminEntityChoice>> LoadAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (Source is not { } source)
        {
            return Static;
        }

        var loaded = await source(services, cancellationToken).ConfigureAwait(false);
        return loaded.Count > MaxOptions
            ? throw new InvalidOperationException($"The option source gave {loaded.Count} options; the most is {MaxOptions}.")
            : loaded;
    }

    /// <summary>True when <paramref name="value"/> (of the type without nullable) is one of <paramref name="choices"/>.</summary>
    public static bool Contains(IReadOnlyList<AdminEntityChoice> choices, object value) => choices.Any(c => Equals(c.Value, value));

    /// <summary>The option of <paramref name="value"/>, or null.</summary>
    public static AdminEntityChoice? Find(IReadOnlyList<AdminEntityChoice>? choices, object? value) =>
        value is null || choices is null ? null : choices.FirstOrDefault(c => Equals(c.Value, value));

    /// <summary>The options of a source result: null values are left out, and a repeated value keeps its first option.</summary>
    public static IReadOnlyList<AdminEntityChoice> FromSource<TValue>(IEnumerable<AdminEntityOption<TValue>>? options)
    {
        var result = new List<AdminEntityChoice>();
        foreach (var option in options ?? [])
        {
            if (option is not null && option.Value is { } value && !Contains(result, value))
            {
                result.Add(new AdminEntityChoice(value, option.Label ?? string.Empty));
            }
        }

        return result;
    }
}

/// <summary>One entry of the chip map of a column: a value (of the type without nullable, or null), its tone, and its label or null for the usual text.</summary>
internal sealed record AdminEntityChip(object? Value, AdminStatusTone Tone, string? Label);

/// <summary>The status chips of a column (<c>.Chip(value, tone, label)</c>, <c>.ChipDefault(tone)</c>). A field with the key of the column shares them on the detail page.</summary>
internal sealed class AdminEntityChips
{
    public List<AdminEntityChip> Map { get; } = [];

    /// <summary>The tone of a value that is not in <see cref="Map"/>.</summary>
    public AdminStatusTone DefaultTone { get; set; } = AdminStatusTone.Neutral;

    /// <summary>The entry of <paramref name="value"/>, or null for a value that is not mapped.</summary>
    public AdminEntityChip? Find(object? value) => Map.FirstOrDefault(c => Equals(c.Value, value));
}
