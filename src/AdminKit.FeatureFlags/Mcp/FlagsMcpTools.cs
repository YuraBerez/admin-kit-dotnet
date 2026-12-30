using System.Text;
using AdminKit.ToolSources;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.FeatureFlags.Mcp;

/// <summary>
/// The handlers of the feature flag tools. Each one is a static method: it reaches the flags only through
/// <see cref="FlagsService"/> (<c>ListAsync</c> and the preview-capable <c>SetAsync</c> and <c>ResetAsync</c>), which
/// checks the permission, the reason, the version and the rules, and writes the audit entry.
/// </summary>
internal static class FlagsMcpTools
{
    /// <summary>The most UTF-8 bytes of a value in a result.</summary>
    public const int ValueCapBytes = 1024;

    /// <summary>The most UTF-8 bytes of a key in a result (keys of stored rows come from the database).</summary>
    public const int KeyCapBytes = 200;

    /// <summary>The most issues of one row.</summary>
    public const int IssueCap = 5;

    /// <summary>The most keys of rows that no declaration names.</summary>
    public const int NotDeclaredCap = 50;

    /// <summary>The default and the largest page of the list.</summary>
    public const int MaxPage = 100;

    public static async Task<object> ListAsync(AdminMcpToolCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var limit = call.GetInt("limit", MaxPage);
        var afterKey = call.GetStringOrNull("after_key");
        var list = await call.Services.GetRequiredService<FlagsService>().ListAsync(cancellationToken).ConfigureAwait(false);
        var rows = new List<(string Key, FlagRowData Row)>();
        foreach (var row in list.Rows)
        {
            rows.Add(Declared(row));
        }

        foreach (var row in list.Dynamic?.Rows ?? [])
        {
            rows.Add(DynamicRow(row));
        }

        rows.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        var after = rows.Where(r => afterKey is null || string.CompareOrdinal(r.Key, afterKey) > 0).ToList();
        var page = after.Take(limit).Select(r => r.Row).ToList();
        var more = after.Count > page.Count;
        return new FlagListData
        {
            Flags = page,
            NextAfterKey = more ? after[page.Count - 1].Key : null,
            Total = rows.Count,
            OverridesReadable = list.OverridesReadable,
            NotDeclared = [.. list.NotDeclared.OrderBy(n => n.Row.Key, StringComparer.Ordinal).Take(NotDeclaredCap).Select(NotDeclared)],
            NotDeclaredTotal = list.NotDeclared.Count,
            Dynamic = new FlagDynamicData { Enabled = list.Dynamic is not null, Count = list.Dynamic?.Rows.Count ?? 0 },
        };
    }

    public static async Task<object> SetAsync(AdminMcpToolCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var key = call.GetString("key");
        var service = call.Services.GetRequiredService<FlagsService>();

        // confirm = false is a preview: every step up to the write, the warnings accepted so the change shows.
        var result = call.GetBool("confirm")
            ? await service.SetAsync(key, call.GetString("value"), ExpectedVersion(call), call.GetString("reason"), call.GetBool("confirm_warnings"), false, cancellationToken).ConfigureAwait(false)
            : await service.SetAsync(key, call.GetString("value"), ExpectedVersion(call), call.GetString("reason"), true, true, cancellationToken).ConfigureAwait(false);
        return Write(key, result);
    }

    public static async Task<object> ResetAsync(AdminMcpToolCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var key = call.GetString("key");
        var service = call.Services.GetRequiredService<FlagsService>();
        var result = call.GetBool("confirm")
            ? await service.ResetAsync(key, ExpectedVersion(call), call.GetString("reason"), call.GetBool("confirm_warnings"), false, cancellationToken).ConfigureAwait(false)
            : await service.ResetAsync(key, ExpectedVersion(call), call.GetString("reason"), true, true, cancellationToken).ConfigureAwait(false);
        return Write(key, result);
    }

    /// <summary>0 is "the key has no override row" and goes to the service as null (its check is <c>stored?.Version != expectedVersion</c>).</summary>
    private static int? ExpectedVersion(AdminMcpToolCall call) => call.GetInt("expected_version") is var version and > 0 ? version : null;

    /// <summary>The text cut at <paramref name="maxBytes"/> UTF-8 bytes on a character boundary.</summary>
    public static (string? Text, bool Truncated) Cap(string? text, int maxBytes)
    {
        if (text is null || Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return (text, false);
        }

        var builder = new StringBuilder();
        var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > maxBytes)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return (builder.ToString(), true);
    }

    private static (string Key, FlagRowData Row) Declared(FlagListRow row)
    {
        var stored = row.Override ?? row.IgnoredRow;
        var (key, keyCut) = Cap(row.Declaration.Key, KeyCapBytes);
        var (value, valueCut) = Cap(row.Value, ValueCapBytes);
        var (lower, lowerCut) = Cap(row.ConfigurationValue, ValueCapBytes);
        var (issues, total) = Issues(row.Issues);
        return (key!, new FlagRowData
        {
            Key = key!,
            KeyTruncated = keyCut ? true : null,
            Type = row.Declaration.Type,
            Value = value,
            ValueTruncated = valueCut ? true : null,
            Source = row.Source,
            Version = stored?.Version ?? 0,
            HasOverride = stored is not null,
            ConfigurationValue = lower,
            ConfigurationValueTruncated = lowerCut ? true : null,
            Ignored = row.Ignored,
            Issues = issues,
            IssuesTotal = total,
        });
    }

    private static (string Key, FlagRowData Row) DynamicRow(FlagDynamicRow row)
    {
        var (key, keyCut) = Cap(row.Row.Key, KeyCapBytes);
        var (value, valueCut) = Cap(row.Row.Value, ValueCapBytes);
        return (key!, new FlagRowData
        {
            Key = key!,
            KeyTruncated = keyCut ? true : null,
            Type = row.Schema?.Type,
            Value = value,
            ValueTruncated = valueCut ? true : null,
            Source = FlagSource.Override,
            Version = row.Row.Version,
            HasOverride = true,
            Dynamic = true,
            Ignored = row.Ignored,
            Issues = [],
        });
    }

    private static FlagNotDeclaredData NotDeclared((FlagRow Row, FlagIgnoreCause Cause) item)
    {
        var (key, cut) = Cap(item.Row.Key, KeyCapBytes);
        return new FlagNotDeclaredData { Key = key!, KeyTruncated = cut ? true : null, Version = item.Row.Version, Cause = item.Cause };
    }

    private static (List<FlagIssueData> Issues, int? Total) Issues(IReadOnlyList<FlagIssue> issues) =>
        ([.. issues.Take(IssueCap).Select(i => new FlagIssueData { Code = i.IsError ? FlagChangeCodes.RuleError : FlagChangeCodes.RuleWarning })],
            issues.Count > IssueCap ? issues.Count : null);

    private static FlagWriteData Write(string key, FlagChangeResult result)
    {
        var status = result.Status switch
        {
            FlagChangeStatus.Saved => FlagToolStatus.Succeeded,
            FlagChangeStatus.Preview => FlagToolStatus.Preview,
            FlagChangeStatus.Invalid => FlagToolStatus.Invalid,
            FlagChangeStatus.Refused => FlagToolStatus.Rejected,
            FlagChangeStatus.NeedsConfirmation => FlagToolStatus.NeedsConfirmation,
            FlagChangeStatus.Conflict => FlagToolStatus.Conflict,
            FlagChangeStatus.NotFound => FlagToolStatus.NotFound,
            _ => throw new InvalidOperationException("Unknown feature flag change status."),
        };
        var shows = status is FlagToolStatus.Succeeded or FlagToolStatus.Preview;
        return new FlagWriteData
        {
            Status = status,
            Key = key,
            Code = shows ? null : result.Code,
            WarningCount = result.WarningCount,
            Before = shows ? State(result.Before) : null,
            After = shows ? State(result.After) : null,
        };
    }

    private static FlagValueData? State(FlagValueState? state)
    {
        if (state is null)
        {
            return null;
        }

        var (value, cut) = Cap(state.Value, ValueCapBytes);
        return new FlagValueData { Value = value, ValueTruncated = cut ? true : null, Source = state.Source };
    }
}
