using System.Text.Json;

namespace AdminKit.Quiz;

/// <summary>The body of the answers request of <c>MapQuizEndpoints</c>.</summary>
/// <param name="ClientId">The anonymous GUID that the client made and keeps.</param>
/// <param name="Version">The quiz version that the client answered (the <c>version</c> of the quiz document).</param>
/// <param name="Answers">A JSON object: the field key to an option key, an array of option keys or an integer.</param>
/// <param name="Complete">True (the default) when the client sends every answer; false to save a part.</param>
public sealed record QuizAnswersRequest(Guid ClientId, int Version, JsonElement? Answers, bool Complete = true);
