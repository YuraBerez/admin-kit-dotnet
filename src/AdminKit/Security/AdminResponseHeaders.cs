using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;

namespace AdminKit.Security;

/// <summary>
/// The response feature of an admin request. It gives <see cref="AdminResponseHeaders"/> as the
/// header dictionary, so a host <c>OnStarting</c> callback that runs after the admin one (callbacks
/// run in reverse order of registration, and a host middleware before <c>MapAdminKit</c> registers
/// first) cannot replace the admin CSP, <c>X-Frame-Options</c> or <c>Cache-Control</c>.
/// </summary>
internal sealed class AdminResponseFeature(IHttpResponseFeature inner) : IHttpResponseFeature
{
    public AdminResponseHeaders Guard { get; private set; } = new(inner.Headers);

    public int StatusCode { get => inner.StatusCode; set => inner.StatusCode = value; }

    public string? ReasonPhrase { get => inner.ReasonPhrase; set => inner.ReasonPhrase = value; }

    public IHeaderDictionary Headers
    {
        get => Guard;
        set
        {
            inner.Headers = value;
            Guard = Guard.Rebind(value);
        }
    }

    [Obsolete("Use IHttpResponseBodyFeature.Stream instead.")]
    public Stream Body { get => inner.Body; set => inner.Body = value; }

    public bool HasStarted => inner.HasStarted;

    /// <summary>Puts the feature on an admin request (first branch step).</summary>
    public static void Install(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Features.Get<IHttpResponseFeature>() is { } feature and not AdminResponseFeature)
        {
            context.Features.Set<IHttpResponseFeature>(new AdminResponseFeature(feature));
        }
    }

    public void OnStarting(Func<object, Task> callback, object state) => inner.OnStarting(callback, state);

    public void OnCompleted(Func<object, Task> callback, object state) => inner.OnCompleted(callback, state);
}

/// <summary>
/// A header dictionary over the server's dictionary. Every header that <see cref="Lock"/> named
/// keeps its admin value: a write replaces nothing, except that a <c>Content-Security-Policy</c>
/// write adds the new policy next to the admin one (both apply). A remove does nothing; a clear
/// keeps them. Headers that are not locked behave as usual.
/// </summary>
internal sealed class AdminResponseHeaders(IHeaderDictionary inner) : IHeaderDictionary
{
    private readonly Dictionary<string, StringValues> _locked = new(StringComparer.OrdinalIgnoreCase);

    public StringValues this[string key]
    {
        get => inner[key];
        set => Set(key, value);
    }

    public long? ContentLength { get => inner.ContentLength; set => inner.ContentLength = value; }

    public ICollection<string> Keys => inner.Keys;

    public ICollection<StringValues> Values => inner.Values;

    public int Count => inner.Count;

    public bool IsReadOnly => inner.IsReadOnly;

    /// <summary>Sets <paramref name="name"/> and keeps that value against later writes.</summary>
    public void Lock(string name, StringValues value)
    {
        inner[name] = value;
        _locked[name] = value;
    }

    public AdminResponseHeaders Rebind(IHeaderDictionary headers)
    {
        var copy = new AdminResponseHeaders(headers);
        foreach (var (name, value) in _locked)
        {
            copy.Lock(name, value);
        }

        return copy;
    }

    public void Add(string key, StringValues value)
    {
        if (_locked.ContainsKey(key))
        {
            Set(key, value);
        }
        else if (inner.ContainsKey(key))
        {
            // The IDictionary.Add contract.
            throw new ArgumentException($"The header '{key}' is already set.", nameof(key));
        }
        else
        {
            inner[key] = value;
        }
    }

    public void Add(KeyValuePair<string, StringValues> item) => Add(item.Key, item.Value);

    public bool Remove(string key) => !_locked.ContainsKey(key) && inner.Remove(key);

    public bool Remove(KeyValuePair<string, StringValues> item) => !_locked.ContainsKey(item.Key) && inner.Remove(item);

    public void Clear()
    {
        inner.Clear();
        foreach (var (name, value) in _locked)
        {
            inner[name] = value;
        }
    }

    public bool ContainsKey(string key) => inner.ContainsKey(key);

    public bool Contains(KeyValuePair<string, StringValues> item) => inner.Contains(item);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out StringValues value) => inner.TryGetValue(key, out value);

    public void CopyTo(KeyValuePair<string, StringValues>[] array, int arrayIndex) => inner.CopyTo(array, arrayIndex);

    public IEnumerator<KeyValuePair<string, StringValues>> GetEnumerator() => inner.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void Set(string key, StringValues value)
    {
        if (!_locked.TryGetValue(key, out var locked))
        {
            inner[key] = value;
            return;
        }

        if (string.Equals(key, "Content-Security-Policy", StringComparison.OrdinalIgnoreCase))
        {
            // A host policy is added; the admin policy stays.
            var added = value.Where(v => v is not null && !locked.Contains(v)).ToArray();
            inner[key] = StringValues.Concat(locked, new StringValues(added));
        }
    }
}
