using AdminKit.Quiz.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MudBlazor;

namespace AdminKit.Quiz;

/// <summary>The permission names of the quiz module.</summary>
internal static class QuizPermissions
{
    /// <summary>Read quizzes and answers.</summary>
    public const string View = "adminkit_quiz.view";

    /// <summary>Edit drafts, publish and unpublish.</summary>
    public const string Manage = "adminkit_quiz.manage";
}

/// <summary>Registered by the quiz module; <c>MapQuizEndpoints</c> checks it without building the delivery graph.</summary>
internal sealed class QuizModuleMarker;

/// <summary>The module of the quizzes (ID <c>adminkit_quiz</c>, in the reserved prefix of ADR-0020).</summary>
internal sealed class QuizModule : IAdminModule
{
    public const string ModuleId = "adminkit_quiz";

    public string Id => ModuleId;

    public string DisplayName => "Quizzes";

    public void Configure(IAdminModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .AddPermission(QuizPermissions.View, "View quizzes and their answers", AdminBuiltInRoles.Admin)
            .AddPermission(QuizPermissions.Manage, "Edit, publish and unpublish quizzes", AdminBuiltInRoles.Admin)
            .AddPages(typeof(QuizModule).Assembly)
            .AddMenuGroup(ModuleId, "Quizzes", Icons.Material.Outlined.Quiz, 1200)
            .AddMenuItem<QuizListPage>("Quizzes", ModuleId, order: 1);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<QuizModuleMarker>();
        builder.Services.TryAddScoped<QuizStore>();
        builder.Services.TryAddScoped<IQuizStore>(sp => sp.GetRequiredService<QuizStore>());
        builder.Services.TryAddScoped<QuizService>();
        builder.Services.TryAddScoped<IQuizDeliveryStore>(sp => sp.GetRequiredService<QuizStore>());
        builder.Services.TryAddScoped(sp => new QuizDelivery(sp.GetRequiredService<IQuizDeliveryStore>(), sp.GetServices<IQuizAnswersHandler>()));
    }
}
