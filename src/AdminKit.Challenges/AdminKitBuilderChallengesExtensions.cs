namespace AdminKit;

/// <summary>Adds the challenges module to AdminKit.</summary>
public static class AdminKitBuilderChallengesExtensions
{
    /// <summary>
    /// Adds the challenges module (module ID <c>adminkit_challenges</c>, permissions <c>adminkit_challenges.view</c> and
    /// <c>adminkit_challenges.manage</c>). The programs, their days and their published snapshots are stored in the
    /// AdminKit database; the migrations of the database provider package create the tables. It also adds
    /// <see cref="Challenges.ChallengeDelivery"/>, the published read model for the host.
    /// </summary>
    /// <param name="builder">The AdminKit builder.</param>
    /// <param name="configure">Sets the <see cref="Challenges.ChallengeOptions"/>, for example the locale tabs of the day editor.</param>
    /// <returns>The AdminKit builder.</returns>
    public static AdminKitBuilder AddChallenges(this AdminKitBuilder builder, Action<Challenges.ChallengeOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var options = new Challenges.ChallengeOptions();
        configure?.Invoke(options);
        options.Validate();
        return builder.AddModule(new Challenges.ChallengesModule(options));
    }
}
