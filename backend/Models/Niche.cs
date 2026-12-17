namespace LearnIT.Api.Models;

public sealed class Niche
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<Question> Questions { get; set; } = [];
}
