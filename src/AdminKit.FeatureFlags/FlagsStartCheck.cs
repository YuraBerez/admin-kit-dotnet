using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AdminKit.FeatureFlags;

/// <summary>
/// Reports every start problem of the feature flags in one <see cref="OptionsValidationException"/>
/// (plan 3.3): the problems of the declarations and the problems of the configuration.
/// </summary>
internal sealed partial class FlagsStartCheck(
    FlagsSettings settings,
    FlagsConfiguration configuration,
    IOptions<AdminKitOptions> adminKit,
    ILogger<FlagsStartCheck> logger)
{
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>(settings.Problems);
        if (settings.ReaderMode && adminKit.Value.Dialect is null)
        {
            problems.Add("AddAdminKitFeatureFlagReader: no database is set. Call o.UsePostgreSql, o.UseSqlServer or o.UseSqlite in the database argument.");
        }

        if (!configuration.HasSource)
        {
            problems.Add("The feature flags source is not in the configuration of the host. Pass the configuration builder of the host (builder.Configuration) to AddFeatureFlags or AddAdminKitFeatureFlagReader.");
            return Prefixed(problems);
        }

        foreach (var declaration in settings.Declarations)
        {
            if (declaration.Type == FlagValueType.Json && configuration.LowerHasChildren(declaration.Key))
            {
                problems.Add($"\"{declaration.Key}\" is a JSON key and the configuration has child keys under it. Write the default as one string value, for example a JSON text in appsettings.");
            }

            foreach (var source in configuration.LaterSetters(declaration.Key))
            {
                var text = $"the configuration source {source} comes after the feature flags source and sets \"{declaration.Key}\", so an override of that key cannot apply. Add the feature flags source last, or set LaterSources = Warn in a test host.";
                if (settings.LaterSources == AdminFeatureFlagLaterSources.Fail)
                {
                    problems.Add(text);
                }
                else
                {
                    LogLaterSource(logger, declaration.Key, source);
                }
            }
        }

        return Prefixed(problems);
    }

    public void ThrowIfInvalid()
    {
        var problems = Problems();
        if (problems.Count > 0)
        {
            throw new OptionsValidationException("AdminKit.FeatureFlags", typeof(AdminFeatureFlagsBuilder), problems);
        }
    }

    private static List<string> Prefixed(List<string> problems) => [.. problems.Select(p => $"AdminKit feature flags: {p}")];

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "AdminKit feature flags: the configuration source {Source} comes after the feature flags source and sets {Key}; an override of that key cannot apply.")]
    private static partial void LogLaterSource(ILogger logger, string key, string source);
}
