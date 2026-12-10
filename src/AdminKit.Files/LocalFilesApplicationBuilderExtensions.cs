using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace AdminKit;

/// <summary>Serves the files of the local file system store.</summary>
public static class LocalFilesApplicationBuilderExtensions
{
    /// <summary>
    /// Serves the root directory of the local store at <paramref name="requestPath"/>, so that
    /// <see cref="AdminFilesOptions.PublicBaseUrl"/> can point to it. Call it before <c>MapAdminKit</c>.
    /// The files need no admin cookie. The response has <c>X-Content-Type-Options: nosniff</c> and
    /// <c>Content-Security-Policy: default-src 'none'; sandbox</c>, a content type from the supported
    /// table only (an unknown extension is 404), no directory listing, and no link following. The
    /// store's temp folder and every path that starts with a dot return 404.
    /// </summary>
    /// <param name="app">The application.</param>
    /// <param name="requestPath">The URL path prefix, for example <c>/uploads</c>.</param>
    /// <param name="rootDirectory">The same directory as <see cref="AdminLocalFilesOptions.RootDirectory"/>.</param>
    /// <param name="cacheControl">The <c>Cache-Control</c> value. The default is the same as <see cref="AdminFilesOptions.CacheControl"/>.</param>
    /// <returns>The application.</returns>
    public static IApplicationBuilder UseAdminLocalFiles(this IApplicationBuilder app, string requestPath, string rootDirectory, string cacheControl = "public, max-age=86400")
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        var root = Path.GetFullPath(rootDirectory);
        Directory.CreateDirectory(root);
        var contentTypes = new FileExtensionContentTypeProvider(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        foreach (var rule in Files.ContentTypeRules.All)
        {
            foreach (var extension in rule.Extensions)
            {
                contentTypes.Mappings["." + extension] = rule.StoredContentType;
            }
        }

        var prefix = new PathString(requestPath.TrimEnd('/'));
        // A dot segment (the temp folder, a hidden file) is never served.
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(prefix, out var rest) && rest.Value is { } value && value.Split('/').Any(s => s.StartsWith('.')))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next(context).ConfigureAwait(false);
        });
        return app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(root, Microsoft.Extensions.FileProviders.Physical.ExclusionFilters.Hidden | Microsoft.Extensions.FileProviders.Physical.ExclusionFilters.System),
            RequestPath = prefix,
            ContentTypeProvider = contentTypes,
            ServeUnknownFileTypes = false,
            OnPrepareResponse = context =>
            {
                var headers = context.Context.Response.Headers;
                headers["X-Content-Type-Options"] = "nosniff";
                headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
                headers.CacheControl = cacheControl;
                var rule = Files.ContentTypeRules.ForExtension(Path.GetExtension(context.File.Name).TrimStart('.'));
                if (rule is { Attachment: true })
                {
                    headers.ContentDisposition = "attachment";
                }
            },
        });
    }
}
