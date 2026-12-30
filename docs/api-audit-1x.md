# Public API audit of 1.x

> Note: this audit is historical. AdminKit 2.0 renames `UseNpgsql` to `UsePostgreSql` (no alias), as the
> [upgrade guide](upgrade-2.0.md) says; the rows below that keep `UseNpgsql` describe 1.x.

This audit lists the public API of AdminKit 1.x: the shipped members (the `PublicAPI.Shipped.txt`
files of every package) and the unshipped members (the `PublicAPI.Unshipped.txt` files, such as
`AddFiles` and `UseAdminKitSqliteDateTimes`). It gives each part one disposition. It follows
[ADR-0020](adr/0020-1x-compatibility-policy.md): 1.x only adds, a removal needs 2.0.0, and a member
is `[Obsolete]` for at least one minor release first.

Size at 1.x (shipped members only): `AdminKit` 830 lines, `AdminKit.Abstractions` 447 lines, and
622 lines in the other ten packages. Lines are members; the tables below group them by type.

| Disposition | Meaning |
|---|---|
| keep | Stays public in 1.x and in 2.0. A host uses it. |
| deprecate-in-1.x | `[Obsolete("Use X. Removed in 2.0.")]` in 1.x. The member still works and keeps its tests. |
| remove-in-2.0 | Removed in 2.0.0. A 1.x release deprecates it first. |
| internal-candidate-2.0 | Public only for a technical reason. 2.0 makes it `internal` if the reason goes away. |

## Result

- **One deprecation in 1.x:** `AdminKitBuilderFilesExtensions.AddAdminFiles` is deprecated for
  `AddFiles` (same signature, same behavior).
- **No other member is deprecated.** Section [Naming](#naming) explains the names that we keep.
- **2.0 removes** `AddAdminFiles` only, and may rename the items in
  [Candidates for 2.0](#candidates-for-20).
- **No type becomes internal in 1.x.** Making a public type internal breaks a host that uses it.
  Every type below has a reason to stay public.

## Hidden router pages

Blazor's router finds a page only among the exported (public) types of an assembly
([ADR-0010](adr/0010-razor-components-public-api.md)). So the shell pages and the module pages are
public. All 32 `@page` components, and every other `.razor` component of the shell and the module
packages, already have `[EditorBrowsable(EditorBrowsableState.Never)]`. They are not a contract:
a host does not reference them, and their parameters can change in a minor release.

| Group | Types | Disposition |
|---|---|---|
| `AdminKit.Shell` pages (26): `Dashboard`, `Login`, `LoginMfa`, `LoginEnroll`, `LoginRecovery`, `Logout`, `Setup`, `StepUp`, `InviteAccept`, `ResetPassword`, `Profile`, `ProfileMfa`, `AdminList`, `AdminDetail`, `AdminInvite`, `RoleList`, `RoleEditor`, `UserList`, `UserDetail`, `EntityList`, `EntityDetail`, `EntityNew`, `EntityEdit`, `AuditLog`, `AccessDenied`, `NotFound` | 26 | internal-candidate-2.0 |
| `AdminKit.Shell` layout and parts: `AdminApp`, `AdminLayout`, `SignInLayout`, `AdminNavMenu`, `AdminRoutes`, `EntityForm`, `SystemHealthWidget` | 7 | internal-candidate-2.0 |
| `AdminKit.Users.UserStatsWidget` | 1 | internal-candidate-2.0 |
| `AdminKit.StoreBilling.Pages` (`CatalogPage`, `CatalogEditForm`, `DeadLettersPage`), `.Tabs.SubscriptionsTab`, `.Widgets` (4 widgets) | 8 | internal-candidate-2.0 |
| `AdminKit.Files.Pages.FilesPage` | 1 | internal-candidate-2.0 |
| `AdminKit.FeatureFlags.Pages` (`FlagsPage`, `FlagPanelView`, `FlagDynamicSection`, `FlagSchemaFields`, `FlagValueEditor`) | 5 | internal-candidate-2.0 |
| `AdminKit.Quiz.Pages` (`QuizListPage`, `QuizEditorPage`, `QuizStepEditor`) | 3 | internal-candidate-2.0 |

The condition for 2.0: AdminKit supplies its own route table, so that the router no longer needs
exported types. Until then they stay public and hidden. Do not remove them in 1.x.

## `AdminKit` (core package)

| Group | Types | Disposition and reason |
|---|---|---|
| Registration | `AdminKitServiceCollectionExtensions` (`AddAdminKit`), `AdminKitApplicationBuilderExtensions` (`MapAdminKit`), `AdminKitHostExtensions` (CLI commands), `AdminKitBuilder` | keep. Entry points of every host. |
| Options | `AdminKitOptions`, `AdminSignInOptions`, `AdminSessionOptions`, `AdminPasswordOptions`, `AdminInvitationOptions`, `AdminAuditOptions`, `AdminDashboardOptions`, `AdminDashboardTimeZone`, `AdminMfaPolicy`, `AdminUserTypeOptions` | keep. A host sets them in `AddAdminKit`. |
| Entity CRUD | `AdminEntityOptions<TEntity>`, `AdminEntityColumn<,>`, `AdminEntityField<,>`, `AdminEntityChildren<,>`, `AdminEntityCount` | keep. A host declares entities with them (ADR-0011). |
| Dashboard | `AdminWidgetContext`, `AdminWidgetSettings`, `AdminWidgetCache`, `IAdminWidgetAvailability` | keep. A host module adds widgets (ADR-0016). |
| Actor | `AdminActorRef`, `AdminActorScope`, `IAdminActorResolver` | keep. A host sets the actor for background work and for the audit log. |
| UI kit components (`AdminKit.Components`, 37 types, ADR-0015) | `AdminButton`, `AdminConfirmDialog`, `AdminToast`, `AdminStateView`, `AdminPage`, `AdminDataTable<>`, `AdminColumn<>`, `AdminDataPage<>`, `AdminDataRequest`, `AdminPager`, `AdminFormSection`, `AdminFormActions`, `AdminDateField`, `AdminFileInput`, `AdminImagePicker`, `AdminEntityPicker`, `AdminEntityLink`, `AdminActorName`, `AdminAuthorizeView`, `AdminStatTile`, `AdminStatChange`, `AdminStatusChip`, `AdminTrendChart`, `AdminId`, `AdminFormat` and their value types and enums | keep. Module authors build pages with them. |
| Shell and widgets | see [Hidden router pages](#hidden-router-pages) | internal-candidate-2.0 |

## `AdminKit.Abstractions`

The package holds the contracts between AdminKit and host libraries. Every type is kept.

| Group | Types | Disposition and reason |
|---|---|---|
| Module API | `IAdminModule`, `IAdminModuleBuilder`, `AdminActionDefinition<>`, `AdminActionContext<>`, `AdminActionResult`, `AdminActionScope`, `AdminWidgetWidth` | keep. A module author implements `IAdminModule` and calls `IAdminModuleBuilder` (ADR-0006). |
| App-user stores | `IAdminUserStore`, `IAdminUserBlockStore`, `IAdminUserEmailStore`, `IAdminUserPasswordStore`, `IAdminUserProfileStore`, `IAdminUserStatsStore` and their value types (`AdminUser*`, `AdminDayCount`, `AdminLatLng`) | keep. A host implements them (ADR-0007). The split into optional interfaces is the ADR-0020 pattern for growth. |
| Entity handler | `IAdminEntityHandler<TEntity>`, `AdminEntityChange<>`, `AdminEntityResult`, `AdminEntityError`, `AdminEntityValidation`, `AdminEntityOperations`, `AdminEntityRef`, `AdminFilterKind` | keep. A host implements the handler to replace the default save. |
| Audit and actor | `IAdminAuditLog`, `AdminAuditEntry`, `AdminAuditResult`, `AdminAuditOutcome`, `AdminAuditRedactAttribute`, `AdminActor`, `AdminActorKind` | keep. |
| Authorization | `IAdminAuthorization`, `IAdminContext`, `IAdminUnitOfWork`, `AdminPermissionAttribute`, `AdminAnyAdminAttribute`, `AdminBuiltInRoles`, `AdminForbiddenException`, `AdminForbiddenReason` | keep. |

Rule for 1.x: a type that a host implements gets no required member. A new capability uses an
optional interface or a default interface method (ADR-0020).

## Packages for one module or one database

| Package | Public API | Disposition and reason |
|---|---|---|
| `AdminKit.PostgreSql`, `.SqlServer`, `.Sqlite` | `UseNpgsql`, `UseSqlServer`, `UseSqlite` (3 one-method classes); `UseAdminKitSqliteDateTimes` | keep. See [Naming](#naming). |
| `AdminKit.Identity` | `AddIdentityUsers` (2 overloads), `AdminIdentityUserOptions<TUser>`, 3 callback context types, `AdminIdentityCallbackException` | keep. |
| `AdminKit.StoreBilling` | `AddStoreBilling`, `AdminStoreBillingOptions`, `IAdminBillingDeadLetterStore`, `AdminBillingDeadLetter`, `AdminBillingDeadLetterList`, `AdminBillingDeadLetterQuery` | keep. Pages and widgets: see [Hidden router pages](#hidden-router-pages). |
| `AdminKit.Files` | `AddFiles`, `AdminFilesBuilder`, `AdminFilesOptions`, `AdminLocalFilesOptions`, `IAdminFileStore`, `AdminFileEntry`, `AdminFilePage`, `AdminFilePath`, `AdminFilePutRequest`, `AdminFilePutOutcome`, `AdminFileFolderDeleteOutcome`, `AdminFileStoreException`, `AdminFileStoreErrorKind`, `UseAdminLocalFiles` | keep. `AddAdminFiles`: deprecate-in-1.x, remove-in-2.0. |
| `AdminKit.Files.AzureBlob`, `.S3` | `UseAzureBlob`, `UseS3` and their options types | keep. |
| `AdminKit.FeatureFlags` | `AddFeatureFlags`, `AdminFeatureFlagsBuilder`, the flag definition types (`AdminFlagDefinition`, `...Base`, `AdminStringDefinition`, `AdminIntegerDefinition`, `AdminNumberDefinition`, `AdminJsonDefinition`, `AdminDynamicKeysDefinition`), `IAdminFeatureFlagCatalog`, `IAdminFeatureFlagRule`, `IAdminFeatureFlagRuleEvaluator`, the info and change types, `AddAdminKitFeatureFlagReader`, `MapAdminKitRemoteConfig` | keep. A host implements the rule interfaces. |
| `AdminKit.Quiz` | `AddQuiz`, `MapQuizEndpoints`, `IQuizAnswersHandler`, `QuizAnswer*`, `QuizPublishedDocument`, `QuizDelivery`, `QuizSubmit*`, `QuizAnswersRequest` | keep. See the namespace item in [Candidates for 2.0](#candidates-for-20). |

## Naming

The review of the registration names found these differences. Each has a decision.

| Observation | Decision |
|---|---|
| `AddAdminFiles` against `AddFeatureFlags`, `AddQuiz`, `AddStoreBilling`, `AddIdentityUsers` | A real inconsistency. 1.x adds `AddFiles` and deprecates `AddAdminFiles`. Both call the same code. The start-check messages use the new name. |
| `UseNpgsql` against `UsePostgreSql` | In this repository the three provider methods are `UseNpgsql`, `UseSqlServer` and `UseSqlite`: the names of the EF Core provider methods, so they are consistent with each other. `UsePostgreSql` exists only in StoreBilling (`UsePostgreSqlStore`), which is another library. **No change in 1.x.** A deprecation would put a warning (an error here) on every `UseNpgsql` call: 165 call sites in the tests and the samples, and every host. A rename is a 2.0 candidate: add `UsePostgreSql` and deprecate `UseNpgsql` in one 1.x minor release. |
| `AddStoreBilling` on `AdminKitBuilder` and the `AddStoreBilling` of the StoreBilling package | Not a compile clash: the receivers differ (`AdminKitBuilder` and `IServiceCollection`), and a host calls them in different places. The risk is in reading and in the code editor's list. **No rename in 1.x** (removing the name breaks hosts). 2.0 can rename it to `AddStoreBillingPages`. The module docs show the full call chain. |
| Registration namespaces differ: `AdminKit` (builder extensions), `Microsoft.Extensions.DependencyInjection` (`AddAdminKit`, `Use<Database>`, `AddAdminKitFeatureFlagReader`), `Microsoft.AspNetCore.Builder` (`MapAdminKit`, `MapQuizEndpoints`, `MapAdminKitRemoteConfig`), `Microsoft.Extensions.Hosting` (CLI) | Intentional: a host needs no new `using` for the framework builders (ADR-0012). The module `Add*` methods extend `AdminKitBuilder` and live in `AdminKit`. Keep. |
| Type prefixes: `Admin*` for most, `Quiz*` for the quiz package, `Flag*` in the feature flag package | Keep in 1.x. A rename of a type is a breaking change. |

## Candidates for 2.0

> Superseded by [ADR-0025](adr/0025-2.0-release-scope.md), which sets the 2.0 scope and waives the
> deprecation step for these items.

These changes break hosts, so they wait for 2.0.0. None is scheduled; each needs its own issue
and a 1.x deprecation first, where a deprecation is possible.

- Remove `AddAdminFiles` (deprecated in 1.x).
- Rename `UseNpgsql` to `UsePostgreSql`, with `UseNpgsql` kept as a deprecated alias for one minor
  release before the removal (see [Naming](#naming)).
- Rename `AddStoreBilling` (the module pages call) so that it does not share a name with the
  StoreBilling package call.
- Move `QuizAnswersRequest` out of the `Microsoft.AspNetCore.Builder` namespace into
  `AdminKit.Quiz`.
- Make the router-only pages and shell parts internal when the router no longer needs exported
  types (see [Hidden router pages](#hidden-router-pages)).

## How to keep this audit true

- A pull request that adds public API adds the type or member to the right group here, with a
  disposition.
- A member that is deprecated gets a line under `### Deprecated` in `CHANGELOG.md`, and the
  removal goes under `### Breaking` of 2.0.0 (ADR-0020).
