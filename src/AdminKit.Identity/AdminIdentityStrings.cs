using Microsoft.Extensions.Localization;

// The host's LocalizationOptions.ResourcesPath is global. These attributes keep the lookup at
// Resources/AdminIdentityStrings.resx whatever the host sets.
[assembly: ResourceLocation("Resources")]
[assembly: RootNamespace("AdminKit")]

namespace AdminKit;

/// <summary>
/// The marker type of the strings in <c>Resources/AdminIdentityStrings.resx</c> (neutral = English):
/// the labels of the built-in fields and the store messages. The registration sets it with
/// <see cref="AdminUserTypeOptions.UseStrings{TResources}"/> before <c>configure</c> runs. A host
/// that sets its own strings must copy these keys.
/// </summary>
internal sealed class AdminIdentityStrings
{
    public const string FieldType = "identity.field.type";
    public const string FieldNotEditable = "identity.field.not_editable";
    public const string UserNameDuplicate = "identity.user_name.duplicate";
    public const string UserNameInvalid = "identity.user_name.invalid";
    public const string EmailSame = "identity.email.same";
    public const string EmailInUse = "identity.email.in_use";
    public const string ResetNoAddress = "identity.reset.no_address";

    private AdminIdentityStrings()
    {
    }

    /// <summary>The label key of a built-in field.</summary>
    public static string FieldLabel(string fieldKey) => "identity.field." + fieldKey;
}
