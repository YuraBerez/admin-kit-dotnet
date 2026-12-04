using Microsoft.Extensions.Localization;

namespace AdminKit.Accounts;

/// <summary>The texts of the profile form outcomes.</summary>
internal static class ProfileMessages
{
    public static string For(IStringLocalizer localizer, AdminProfileResult result, int minLength)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            AdminProfileOutcome.PasswordProblem => AdminAccountMessages.For(localizer, result.Problem!.Value, minLength),
            AdminProfileOutcome.WrongPassword => localizer["CurrentPasswordWrong"].Value,
            AdminProfileOutcome.Replay => localizer["CodeReplay"].Value,
            AdminProfileOutcome.DisplayNameInvalid => localizer["DisplayNameInvalid"].Value,
            AdminProfileOutcome.StepExpired => localizer["ReenrollExpired"].Value,
            AdminProfileOutcome.NoMfa => localizer["MfaOff"].Value,
            _ => localizer["CodeFailed"].Value,
        };
    }
}
