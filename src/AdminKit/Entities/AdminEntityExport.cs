using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdminKit.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace AdminKit.Entities;

/// <summary>A prepared CSV export: the entity, the admin session it belongs to, the query and the end of its life.</summary>
internal sealed record AdminEntityExportTicket(string EntityKey, Guid AdminId, string Stamp, AdminEntityQuery Query, DateTimeOffset Expires);

/// <summary>The result of an export: the rows written, and true when the limit cut the file.</summary>
internal sealed record AdminEntityExportResult(long Rows, bool Truncated);

/// <summary>
/// The single-use tickets of the CSV export (docs/plans/entity-crud.md, section 10): 32 random bytes
/// as base64url, kept in memory for <see cref="Lifetime"/>, bound to the admin ID and the security
/// stamp of the session that made them. <see cref="Take"/> removes a ticket, so a second request
/// with it gets nothing. At most <see cref="PerAdminCapacity"/> live tickets for one admin (a new
/// ticket removes the oldest ticket of the same admin, never one of another admin) and at most
/// <see cref="Capacity"/> for the process, as a backstop; the oldest goes first. Singleton.
/// </summary>
internal sealed class AdminEntityExportTickets(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    public const int Capacity = 1000;

    public const int PerAdminCapacity = 5;

    private readonly Dictionary<string, AdminEntityExportTicket> _tickets = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>A new ticket for the session of <paramref name="user"/>; null when the principal has no admin ID or stamp.</summary>
    public string? Create(string entityKey, ClaimsPrincipal user, AdminEntityQuery query)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (AdminClaims.GetAdminId(user) is not { } adminId || user.FindFirstValue(AdminClaims.Stamp) is not { Length: > 0 } stamp)
        {
            return null;
        }

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = time.GetUtcNow();
        lock (_lock)
        {
            foreach (var old in _tickets.Where(t => t.Value.Expires <= now).Select(t => t.Key).ToList())
            {
                _tickets.Remove(old);
            }

            var own = _tickets.Where(t => t.Value.AdminId == adminId).ToList();
            if (own.Count >= PerAdminCapacity)
            {
                _tickets.Remove(own.MinBy(t => t.Value.Expires).Key);
            }

            if (_tickets.Count >= Capacity)
            {
                _tickets.Remove(_tickets.MinBy(t => t.Value.Expires).Key);
            }

            _tickets[token] = new AdminEntityExportTicket(entityKey, adminId, stamp, query, now + Lifetime);
        }

        return token;
    }

    /// <summary>
    /// Uses up the ticket: removes it and returns it when it is live and belongs to the session of
    /// <paramref name="user"/> and to <paramref name="entityKey"/>; else null. A ticket of another
    /// session is removed too.
    /// </summary>
    public AdminEntityExportTicket? Take(string? token, string entityKey, ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (token is not { Length: > 0 and <= 100 })
        {
            return null;
        }

        AdminEntityExportTicket? ticket;
        lock (_lock)
        {
            if (!_tickets.Remove(token, out ticket))
            {
                return null;
            }
        }

        return ticket.Expires > time.GetUtcNow()
            && string.Equals(ticket.EntityKey, entityKey, StringComparison.Ordinal)
            && AdminClaims.GetAdminId(user) == ticket.AdminId
            && string.Equals(user.FindFirstValue(AdminClaims.Stamp), ticket.Stamp, StringComparison.Ordinal)
            ? ticket
            : null;
    }
}

/// <summary>
/// The CSV of an export: RFC 4180 (comma, CRLF, a field with a comma, a semicolon, a quote, CR or
/// LF in quotes with doubled quotes), UTF-8 with a BOM. The semicolon is quoted too, because Excel
/// in a locale with <c>;</c> as the list separator splits an opened file on it. CSV injection
/// (OWASP): by the origin of the cell, not by its CLR type. A number, a time, a Boolean, a Guid and
/// a pair of numbers that AdminKit formats itself are invariant text and are never changed (a
/// negative number keeps its sign). Every other cell (text, enum names, JSON text, a computed
/// string, the display text of a reference, the header labels) gets a <c>'</c> before a formula start (<c>=</c>, <c>+</c>,
/// <c>-</c>, <c>@</c>, a tab, a carriage return, a null character, or the full-width forms of the first four (U+FF1D, U+FF0B, U+FF0D, U+FF20)) at the start of the value and after each
/// <c>,</c> or <c>;</c> in it, so no part of the value starts a formula when a spreadsheet splits
/// the cell on either separator.
/// </summary>
internal static class AdminEntityCsv
{
    // ASVS 5.0 V1.2.10 adds the null character; the full-width forms are formula starts in some spreadsheet locales.
    private static readonly char[] Formula = ['=', '+', '-', '@', '\t', '\r', '\0', '\uFF1D', '\uFF0B', '\uFF0D', '\uFF20'];

    private static readonly char[] Quoted = [',', ';', '"', '\r', '\n'];

    private static readonly char[] Separators = [',', ';'];

    /// <summary>Writes the header and at most <paramref name="max"/> rows; one more row in <paramref name="rows"/> means the file is cut.</summary>
    public static async Task<AdminEntityExportResult> WriteAsync(Stream output, IReadOnlyList<string> header, IReadOnlyList<AdminEntityMember> columns, IAsyncEnumerable<IReadOnlyList<object?>> rows, int max, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 16 * 1024, leaveOpen: true) { NewLine = "\r\n" };
        await writer.WriteAsync('﻿').ConfigureAwait(false);
        await writer.WriteLineAsync(string.Join(',', header.Select(h => Field(Text(h))))).ConfigureAwait(false);
        long count = 0;
        var truncated = false;
        await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (count == max)
            {
                truncated = true;
                break;
            }

            await writer.WriteLineAsync(Line(columns, row)).ConfigureAwait(false);
            count++;
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return new AdminEntityExportResult(count, truncated);
    }

    /// <summary>One CSV line of the values of a row, in column order.</summary>
    public static string Line(IReadOnlyList<AdminEntityMember> columns, IReadOnlyList<object?> values)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(values);
        return string.Join(',', columns.Select((c, i) => Field(Cell(c, values[i]))));
    }

    /// <summary>The text of one cell before quoting: formatted values as they are, other text with the injection rule.</summary>
    public static string Cell(AdminEntityMember member, object? value)
    {
        ArgumentNullException.ThrowIfNull(member);
        return value switch
        {
            null => string.Empty,
            bool b => b ? "true" : "false",
            DateTimeOffset t => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture),
            DateTime t => t.Kind == DateTimeKind.Unspecified || member.LocalTimestamp
                ? t.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)
                : (t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture),
            DateOnly or TimeOnly or Guid or AdminLatLng => AdminEntityValues.Invariant(value)!,
            sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
            // A reference: the display text of the target is host text; without a text, the key.
            AdminEntityDisplay { Text: { } text } => Text(text),
            AdminEntityDisplay reference => Cell(member, reference.Key),
            JsonDocument d => Text(d.RootElement.GetRawText()),
            JsonElement e => Text(e.GetRawText()),

            // Text, enum names, a computed string, and any other value: text of the host or of a user.
            _ => Text(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
        };
    }

    /// <summary>
    /// The injection rule of a text cell: a <c>'</c> before a formula start at the start of the value
    /// and after each <c>,</c> or <c>;</c> (a spreadsheet can split the cell there).
    /// </summary>
    public static string Text(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length + 2);
        for (var i = 0; i < text.Length; i++)
        {
            if ((i == 0 || Array.IndexOf(Separators, text[i - 1]) >= 0) && Array.IndexOf(Formula, text[i]) >= 0)
            {
                builder.Append('\'');
            }

            builder.Append(text[i]);
        }

        return builder.ToString();
    }

    /// <summary>RFC 4180 quoting of one field.</summary>
    public static string Field(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.IndexOfAny(Quoted) >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    /// <summary>The <c>after</c> of the export audit entry: counts and keys, never a filter value or the search text.</summary>
    public static Dictionary<string, object?> AuditShape(AdminEntity entity, AdminEntityQuery query, AdminEntityExportResult result)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(result);
        var shape = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["rows"] = result.Rows,
            ["columns"] = entity.ExportColumns.Select(c => c.Key).ToList(),
            ["filters"] = query.Filters.Keys.Order(StringComparer.Ordinal).ToList(),
        };
        if (result.Truncated)
        {
            shape["truncated"] = true;
        }

        if (query.Deleted)
        {
            shape["deleted"] = true;
        }

        return shape;
    }
}

/// <summary>
/// The export endpoint <c>GET {prefix}/entities/{key}/export?t=&lt;ticket&gt;</c> (admin cookie
/// scheme, policy <c>AdminKit</c>). It uses up the ticket (a missing, used, expired or foreign
/// ticket gives 404), then <see cref="IAdminEntityService.ExportAsync"/> checks the permissions
/// again (403 when denied) and streams the file. A failure after the first byte aborts the
/// response, so the browser does not keep a cut file as complete. Not a public API.
/// </summary>
internal static class AdminEntityExportEndpoint
{
    public const string Pattern = "/" + AdminEntityCatalog.ModuleId + "/{entity}/export";

    /// <summary>The page-relative link of a ticket (the page base is the admin prefix).</summary>
    public static string Href(AdminEntity entity, string ticket)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return $"{AdminEntityCatalog.ModuleId}/{entity.Key}/export?t={Uri.EscapeDataString(ticket)}";
    }

    public static async Task HandleAsync(HttpContext context, string entity)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Response.Headers.CacheControl = "no-store";
        var services = context.RequestServices;
        var found = services.GetRequiredService<AdminEntityCatalog>().Find(entity);
        var ticket = found is null ? null : services.GetRequiredService<AdminEntityExportTickets>().Take(context.Request.Query["t"].ToString(), found.Key, context.User);
        if (found is null || ticket is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var time = services.GetRequiredService<TimeProvider>().GetUtcNow();
        try
        {
            await services.GetRequiredService<IAdminEntityService>().ExportAsync(
                found,
                ticket.Query,
                context.Response.Body,
                () =>
                {
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    context.Response.ContentType = "text/csv; charset=utf-8";
                    context.Response.Headers.ContentDisposition = $"attachment; filename=\"{found.Key}-{time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}.csv\"";
                },
                context.RequestAborted).ConfigureAwait(false);
        }
        catch (AdminForbiddenException)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
            }
        }
        catch (AdminEntityException)
        {
            // Logged and audited by the service.
            if (context.Response.HasStarted)
            {
                context.Abort();
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser closed the download.
        }
    }
}
