namespace AdminKit;

/// <summary>
/// One option of a select field of an entity registration
/// (<see cref="AdminEntityField{TEntity, TValue}.Options(Func{IServiceProvider, CancellationToken, Task{IEnumerable{AdminEntityOption{TValue}}}})"/>).
/// </summary>
/// <typeparam name="TValue">The value type of the field.</typeparam>
public sealed class AdminEntityOption<TValue>
{
    /// <summary>Creates an option.</summary>
    /// <param name="value">The value that the field stores. Not null: the "none" option of a nullable field is null.</param>
    /// <param name="label">A strings key or the text that the admin sees.</param>
    public AdminEntityOption(TValue value, string label)
    {
        Value = value;
        Label = label;
    }

    /// <summary>The value that the field stores.</summary>
    public TValue Value { get; }

    /// <summary>A strings key or the text that the admin sees.</summary>
    public string Label { get; }
}
