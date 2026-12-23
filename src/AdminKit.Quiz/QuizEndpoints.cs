using System.Text.Json;
using AdminKit.Quiz;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Microsoft.AspNetCore.Builder;

/// <summary>The body of the answers request of <c>MapQuizEndpoints</c>.</summary>
/// <param name="ClientId">The anonymous GUID that the client made and keeps.</param>
/// <param name="Version">The quiz version that the client answered (the <c>version</c> of the quiz document).</param>
/// <param name="Answers">A JSON object: the field key to an option key, an array of option keys or an integer.</param>
/// <param name="Complete">True (the default) when the client sends every answer; false to save a part.</param>
public sealed record QuizAnswersRequest(Guid ClientId, int Version, JsonElement? Answers, bool Complete = true);

/// <summary>Maps the client endpoints of the quiz module.</summary>
public static class QuizEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps two endpoints under <paramref name="prefix"/>:
    /// <list type="bullet">
    /// <item><description><c>GET {prefix}/{quizKey}</c> gives the published quiz document (<see cref="QuizPublishedDocument.Json"/>) with
    /// <c>200</c>, or <c>404</c> when the quiz is not published.</description></item>
    /// <item><description><c>POST {prefix}/{quizKey}/answers</c> takes <see cref="QuizAnswersRequest"/> and gives <c>200</c>
    /// <c>{ "version": 3, "complete": true }</c>; <c>404</c> (not published); <c>409</c> <c>{ "publishedVersion": 4 }</c>
    /// (the client must fetch the quiz again); <c>400</c> <c>{ "problems": [...] }</c> (invalid answers or body).</description></item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// This is opt-in and makes no authorization assumption: the endpoints are open until the host adds a policy to the
    /// returned group, for example <c>.RequireAuthorization()</c>, <c>.RequireRateLimiting("quiz")</c> or CORS. Quiz clients are
    /// often anonymous, so the host should rate limit the answers endpoint. The 64 KiB limit of the answers document is checked after the body is bound, so the host should also limit the request size (for example Kestrel <c>MaxRequestBodySize</c>). The client GUID proves nothing about identity.
    /// Register <see cref="IQuizAnswersHandler"/> to receive the answers. Call <c>AddQuiz</c> first.
    /// </remarks>
    /// <param name="endpoints">The endpoint route builder, for example the <c>WebApplication</c>.</param>
    /// <param name="prefix">The route prefix, for example <c>/quiz</c>.</param>
    /// <returns>The route group, to add the policy of the host.</returns>
    /// <exception cref="InvalidOperationException">The quiz module is not added to the services.</exception>
    public static RouteGroupBuilder MapQuizEndpoints(this IEndpointRouteBuilder endpoints, string prefix = "/quiz")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        if (endpoints.ServiceProvider.GetService<QuizModuleMarker>() is null)
        {
            throw new InvalidOperationException("The quiz module is not added. Call AddQuiz before MapQuizEndpoints.");
        }

        var group = endpoints.MapGroup(prefix);
        group.MapGet("/{quizKey}", QuizEndpointHandlers.GetAsync);
        group.MapPost("/{quizKey}/answers", QuizEndpointHandlers.PostAnswersAsync);
        return group;
    }
}

internal static class QuizEndpointHandlers
{
    private static readonly string[] MissingBody = ["The request body is required."];

    public static async Task<IResult> GetAsync(string quizKey, QuizDelivery delivery, CancellationToken cancellationToken)
    {
        var document = await delivery.GetPublishedAsync(quizKey, cancellationToken).ConfigureAwait(false);
        return document is null ? Results.NotFound() : Results.Content(document.Json, "application/json");
    }

    public static async Task<IResult> PostAnswersAsync(string quizKey, QuizAnswersRequest? request, QuizDelivery delivery, CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return Results.Json(new { problems = MissingBody }, statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await delivery.SubmitAsync(quizKey, request.ClientId, request.Version, request.Answers ?? default, request.Complete, cancellationToken).ConfigureAwait(false);
        return result.Status switch
        {
            QuizSubmitStatus.Accepted => Results.Json(new { version = result.PublishedVersion, complete = request.Complete }),
            QuizSubmitStatus.NotPublished => Results.NotFound(),
            QuizSubmitStatus.VersionMismatch => Results.Json(new { publishedVersion = result.PublishedVersion }, statusCode: StatusCodes.Status409Conflict),
            _ => Results.Json(new { problems = result.Problems }, statusCode: StatusCodes.Status400BadRequest),
        };
    }
}
