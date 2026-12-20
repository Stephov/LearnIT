namespace LearnIT.Api.Models;

public sealed class Question
{
    public Guid Id { get; set; }
    public string NicheId { get; set; } = "";
    public Niche? Niche { get; set; }
    public string Text { get; set; } = "";
    public string Keywords { get; set; } = "";
    public string ExpectedAnswer { get; set; } = "";
    public bool IsFavorite { get; set; }
}
