namespace LearnIT.Api.Dtos;

public sealed record NicheDto(string Id, string Name);

public sealed record SelectQuestionRequest(string NicheId, bool GenerateNew, string? ContextQuestion);

public sealed record QuestionShownDto(
    Guid AttemptId,
    string NicheId,
    string NicheName,
    string Text,
    bool WasGenerated,
    string? Note);

public sealed record SubmitAnswerRequest(string Answer);

public sealed record VerdictDto(
    Guid AttemptId,
    string Status,
    string Text,
    bool UsedLlm);

public sealed record ExpectedAnswerDto(Guid AttemptId, string ExpectedAnswer, bool WasGenerated);

public sealed record BankQuestionDto(
    Guid Id,
    string NicheId,
    string NicheName,
    string Text,
    string ExpectedAnswer);

public sealed record BankQuestionWriteRequest(string? NicheId, string Text, string ExpectedAnswer);
