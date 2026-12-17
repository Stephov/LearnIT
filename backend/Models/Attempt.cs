namespace LearnIT.Api.Models;

public sealed class Attempt
{
    public Guid Id { get; set; }
    public string NicheId { get; set; } = "";
    public string NicheName { get; set; } = "";
    public string QuestionText { get; set; } = "";
    public bool WasGenerated { get; set; }
    public string? GenerationNote { get; set; }
    public DateTime ShownAtUtc { get; set; }
    public string? UserAnswer { get; set; }
    public string? VerdictStatus { get; set; }
    public string? VerdictText { get; set; }
    public bool UsedLlm { get; set; }
    public DateTime? AnsweredAtUtc { get; set; }
    public Guid? SourceQuestionId { get; set; }
    public string? ExpectedAnswer { get; set; }
}
