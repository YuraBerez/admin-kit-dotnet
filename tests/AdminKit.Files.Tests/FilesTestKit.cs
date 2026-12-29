using AdminKit.Files;
using Microsoft.Extensions.Logging.Abstractions;

namespace AdminKit.Files.Tests;

/// <summary>An authorization that grants a fixed set of permissions.</summary>
internal sealed class FakeAccess(params string[] initial) : IAdminAuthorization
{
    private readonly HashSet<string> _granted = [.. initial];

    public List<string> Checked { get; } = [];

    /// <summary>Removes a permission, as a role change does while the page is open.</summary>
    public void Revoke(string permission) => _granted.Remove(permission);

    public Task<bool> HasPermissionAsync(string permission, CancellationToken cancellationToken = default) =>
        Task.FromResult(_granted.Contains(permission));

    public Task EnsurePermissionAsync(string permission, CancellationToken cancellationToken = default)
    {
        Checked.Add(permission);
        return _granted.Contains(permission)
            ? Task.CompletedTask
            : throw new AdminForbiddenException(permission, AdminForbiddenReason.MissingPermission);
    }
}

internal sealed class FakeUnitOfWork : IAdminUnitOfWork
{
    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default) => work(cancellationToken);
}

/// <summary>Records the audit entries as the real log writes them: attempted, then the result.</summary>
internal sealed class RecordingAudit : IAdminAuditLog
{
    public List<(string Action, string? TargetId, AdminAuditOutcome Outcome, string? Reason)> Entries { get; } = [];

    public Task WriteAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) => throw new NotSupportedException();

    public async Task<T> WriteAroundAsync<T>(AdminAuditEntry entry, Func<CancellationToken, Task<T>> operation, Func<T, AdminAuditResult> result, CancellationToken cancellationToken = default)
    {
        Entries.Add((entry.Action, entry.TargetId, AdminAuditOutcome.Attempted, null));
        try
        {
            var value = await operation(cancellationToken);
            var mapped = result(value);
            Entries.Add((entry.Action, mapped.TargetId ?? entry.TargetId, mapped.Outcome, mapped.Reason));
            return value;
        }
        catch (Exception e)
        {
            Entries.Add((entry.Action, entry.TargetId, AdminAuditOutcome.Failed, e.GetType().Name));
            throw;
        }
    }
}

/// <summary>An in-memory store with the create-only rule.</summary>
internal sealed class MemoryStore : IAdminFileStore
{
    public Dictionary<string, (byte[] Bytes, AdminFilePutRequest Request)> Files { get; } = [];

    public HashSet<string> Folders { get; } = [];

    public Exception? Fail { get; set; }

    public int PutCalls { get; private set; }

    public int Skipped { get; set; }

    public string? NextToken { get; set; }

    /// <summary>When set, the listing is cut into pages of this many entries, ordered by path; the continuation is the start index.</summary>
    public int? ForcedPageSize { get; set; }

    /// <summary>When set, a folder is not created until this task completes.</summary>
    public Task? CreateFolderGate { get; set; }

    public int CreateFolderCalls { get; private set; }

    public Task<AdminFilePage> ListAsync(AdminFilePath? folder, string? continuation, int pageSize, CancellationToken cancellationToken)
    {
        if (Fail is not null)
        {
            throw Fail;
        }

        var prefix = folder is { } f ? f.Value + "/" : string.Empty;
        var entries = Files
            .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal) && !kv.Key[prefix.Length..].Contains('/'))
            .Select(kv => new AdminFileEntry(AdminFilePath.Parse(kv.Key), false, kv.Value.Bytes.Length, kv.Value.Request.ContentType, DateTimeOffset.UnixEpoch))
            .ToList();
        entries.AddRange(Folders.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && !k[prefix.Length..].Contains('/')).Select(k => new AdminFileEntry(AdminFilePath.Parse(k), true, null, null, null)));
        if (ForcedPageSize is { } size)
        {
            var start = continuation is null ? 0 : int.Parse(continuation, System.Globalization.CultureInfo.InvariantCulture);
            var ordered = entries.OrderBy(e => e.Path.Value, StringComparer.Ordinal).ToList();
            var next = start + size < ordered.Count ? (start + size).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            return Task.FromResult(new AdminFilePage(ordered.Skip(start).Take(size).ToList(), next, Skipped));
        }

        return Task.FromResult(new AdminFilePage(entries, continuation is null ? NextToken : null, Skipped));
    }

    public async Task<AdminFilePutOutcome> PutAsync(AdminFilePutRequest request, CancellationToken cancellationToken)
    {
        PutCalls++;
        if (Fail is not null)
        {
            throw Fail;
        }

        if (Files.ContainsKey(request.Path.Value))
        {
            return AdminFilePutOutcome.AlreadyExists;
        }

        using var copy = new MemoryStream();
        request.Content.Position = 0;
        await request.Content.CopyToAsync(copy, cancellationToken);
        Files[request.Path.Value] = (copy.ToArray(), request);
        return AdminFilePutOutcome.Created;
    }

    public Task<bool> DeleteAsync(AdminFilePath path, CancellationToken cancellationToken) => Task.FromResult(Files.Remove(path.Value));

    public async Task CreateFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        CreateFolderCalls++;
        if (CreateFolderGate is not null)
        {
            await CreateFolderGate;
        }

        Folders.Add(folder.Value);
    }

    public Task<AdminFileFolderDeleteOutcome> DeleteFolderAsync(AdminFilePath folder, CancellationToken cancellationToken)
    {
        if (!Folders.Contains(folder.Value))
        {
            return Task.FromResult(AdminFileFolderDeleteOutcome.NotFound);
        }

        if (Files.Keys.Any(k => k.StartsWith(folder.Value + "/", StringComparison.Ordinal)))
        {
            return Task.FromResult(AdminFileFolderDeleteOutcome.NotEmpty);
        }

        Folders.Remove(folder.Value);
        return Task.FromResult(AdminFileFolderDeleteOutcome.Deleted);
    }
}

/// <summary>Small valid files of each supported type.</summary>
internal static class Samples
{
    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];

    public static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F'];

    public static readonly byte[] Gif = [.. "GIF89a"u8, 1, 0, 1, 0];

    public static readonly byte[] Webp = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8 "u8];

    public static readonly byte[] Avif = [0, 0, 0, 0x18, .. "ftypavif"u8, 0, 0, 0, 0];

    public static readonly byte[] Pdf = "%PDF-1.4\n%%EOF"u8.ToArray();

    public static readonly byte[] Mp4 = [0, 0, 0, 0x18, .. "ftypisom"u8, 0, 0, 0, 0];

    public static readonly byte[] Webm = [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42];

    public static readonly byte[] Mp3 = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 0];

    public static readonly byte[] Text = "Hello, world\n"u8.ToArray();

    public static readonly byte[] Json = "  {\"a\": 1}"u8.ToArray();

    public static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04, 0, 0];

    public static readonly byte[] Html = "<html><script>alert(1)</script></html>"u8.ToArray();

    public static FilesSettings Settings(Action<AdminFilesOptions>? configure = null)
    {
        var options = new AdminFilesOptions { PublicBaseUrl = "https://cdn.example.com/files/" };
        configure?.Invoke(options);
        return new FilesSettings(options);
    }

    public static FilesService Service(IAdminFileStore store, RecordingAudit audit, FakeAccess access, FilesSettings? settings = null) =>
        new(access, new FakeUnitOfWork(), audit, store, settings ?? Settings(), NullLogger<FilesService>.Instance);
}
