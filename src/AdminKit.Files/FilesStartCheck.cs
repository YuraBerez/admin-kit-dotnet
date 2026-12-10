using Microsoft.Extensions.Options;

namespace AdminKit.Files;

/// <summary>Reports every problem of the Files options and the store choice in one failure.</summary>
internal sealed class FilesStartCheck(FilesSettings settings, IEnumerable<FilesStoreRegistration> stores) : IValidateOptions<AdminKitOptions>
{
    public ValidateOptionsResult Validate(string? name, AdminKitOptions options)
    {
        var errors = settings.Validate().Select(e => $"AddAdminFiles: {e}").ToList();
        var registered = stores.ToList();
        if (registered.Count == 0)
        {
            errors.Add("AddAdminFiles: no file store is chosen. Call UseLocalFileSystem, UseAzureBlob or UseS3 on the returned builder.");
        }
        else if (registered.Count > 1)
        {
            errors.Add($"AddAdminFiles: {registered.Count} file stores are chosen ({string.Join(", ", registered.Select(s => s.Name))}). Choose one.");
        }

        foreach (var store in registered)
        {
            errors.AddRange(store.Validate?.Invoke().Select(e => $"AddAdminFiles ({store.Name}): {e}") ?? []);
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
