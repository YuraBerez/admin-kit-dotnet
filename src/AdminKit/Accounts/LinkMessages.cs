using Microsoft.Extensions.Localization;

namespace AdminKit.Accounts;

/// <summary>The texts of the link form outcomes for the static pages.</summary>
internal static class LinkMessages
{
    /// <summary>The text of a failed <paramref name="result"/>; <paramref name="invalidKey"/> is the uniform text of a token that is not valid.</summary>
    public static string For(IStringLocalizer localizer, AdminLinkResult result, int minLength, string invalidKey)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            AdminLinkOutcome.PasswordProblem => AdminAccountMessages.For(localizer, result.Problem!.Value, minLength),
            AdminLinkOutcome.DisplayNameInvalid => localizer["DisplayNameInvalid"].Value,
            AdminLinkOutcome.EmailInvalid => localizer["AccountErrorEmailInvalid"].Value,
            AdminLinkOutcome.EmailTaken => localizer["AccountErrorEmailTaken"].Value,
            _ => localizer[invalidKey].Value,
        };
    }
}
