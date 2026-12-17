using LearnIT.Api.Dtos;
using LearnIT.Api.Services;

namespace LearnIT.Api.Endpoints;

public static class InterviewEndpoints
{
    public static void MapInterviewEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/niches", async (InterviewService interview, CancellationToken ct) =>
            Results.Ok(await interview.GetNichesAsync(ct)));

        api.MapGet("/questions", async (string? nicheId, InterviewService interview, CancellationToken ct) =>
            Results.Ok(await interview.GetQuestionBankAsync(nicheId, ct)));

        api.MapPost("/questions/select", async (SelectQuestionRequest? body, InterviewService interview, CancellationToken ct) =>
        {
            try
            {
                var request = body ?? new SelectQuestionRequest("csharp", false, null);
                var question = await interview.SelectQuestionAsync(request, ct);
                return Results.Ok(question);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/attempts/{id:guid}/answer", async (Guid id, SubmitAnswerRequest? body, InterviewService interview, CancellationToken ct) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Answer))
            {
                return Results.BadRequest(new { error = "Сначала заполните поле «Ответ»." });
            }

            try
            {
                var verdict = await interview.SubmitAnswerAsync(id, body, ct);
                return Results.Ok(verdict);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapGet("/attempts/{id:guid}/expected", async (Guid id, InterviewService interview, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await interview.GetExpectedAnswerAsync(id, ct));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }
}
