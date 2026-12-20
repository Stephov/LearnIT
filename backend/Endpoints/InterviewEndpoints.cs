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

        api.MapPost("/questions", async (BankQuestionWriteRequest? body, InterviewService interview, CancellationToken ct) =>
        {
            if (body is null)
            {
                return Results.BadRequest(new { error = "Укажите текст вопроса и эталонный ответ." });
            }

            try
            {
                return Results.Ok(await interview.CreateBankQuestionAsync(body, ct));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPut("/questions/{id:guid}", async (Guid id, BankQuestionWriteRequest? body, InterviewService interview, CancellationToken ct) =>
        {
            if (body is null)
            {
                return Results.BadRequest(new { error = "Укажите текст вопроса и эталонный ответ." });
            }

            try
            {
                return Results.Ok(await interview.UpdateBankQuestionAsync(id, body, ct));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapDelete("/questions/{id:guid}", async (Guid id, InterviewService interview, CancellationToken ct) =>
        {
            try
            {
                await interview.DeleteBankQuestionAsync(id, ct);
                return Results.NoContent();
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapGet("/llm/progress", (CursorAgentSession session) => Results.Ok(session.Snapshot()));

        api.MapPost("/llm/abort", (CursorAgentSession session) =>
        {
            var canceled = session.RequestCancel();
            return Results.Ok(new { ok = true, canceled });
        });

        api.MapPatch("/questions/{id:guid}/favorite", async (Guid id, SetFavoriteRequest? body, InterviewService interview, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await interview.SetFavoriteAsync(id, body ?? new SetFavoriteRequest(false), ct));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/questions/generate-expected", async (GenerateExpectedRequest? body, InterviewService interview, CancellationToken ct) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Text))
            {
                return Results.BadRequest(new { error = "Введите текст вопроса." });
            }

            try
            {
                return Results.Ok(await interview.GenerateExpectedAsync(body, ct));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/questions/select", async (SelectQuestionRequest? body, InterviewService interview, CancellationToken ct) =>
        {
            try
            {
                var request = body ?? new SelectQuestionRequest("csharp", false, null, null);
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
