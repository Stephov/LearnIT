using System.Text.Json;
using System.Text.RegularExpressions;
using LearnIT.Api.Data;
using LearnIT.Api.Dtos;
using LearnIT.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace LearnIT.Api.Services;

public sealed class InterviewService(AppDbContext db, ILlmClient llm, ILogger<InterviewService> logger)
{
    private static readonly string[] FallbackTemplates =
    [
        "Разберите на конкретном примере из кода (без копирования учебника): {0}? Чем это отличается от соседнего подхода и какую ошибку чаще всего допускают на практике?",
        "Объясните сначала новичку, затем на уровне Senior: {0} Какие ограничения и типичные ошибки вы бы проверили в code review?",
        "Сравните два подхода вокруг темы: {0} Когда каждый уместен и что сломается при неверном выборе?",
        "Опишите минимальный контрпример на C#, который показывает суть вопроса: {0} Что произойдёт в рантайме, если ошибиться?"
    ];

    public async Task<IReadOnlyList<NicheDto>> GetNichesAsync(CancellationToken cancellationToken)
    {
        return await db.Niches
            .AsNoTracking()
            .OrderBy(x => x.Name)
            .Select(x => new NicheDto(x.Id, x.Name))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BankQuestionDto>> GetQuestionBankAsync(
        string? nicheId,
        CancellationToken cancellationToken)
    {
        var query = db.Questions.AsNoTracking().Include(x => x.Niche).AsQueryable();
        if (!string.IsNullOrWhiteSpace(nicheId))
        {
            query = query.Where(x => x.NicheId == nicheId);
        }

        var rows = await query
            .OrderBy(x => x.Niche!.Name)
            .ThenBy(x => x.Text)
            .ToListAsync(cancellationToken);

        return rows.Select(x => ToDto(x, x.Niche != null ? x.Niche.Name : x.NicheId)).ToList();
    }

    public async Task<QuestionShownDto> SelectQuestionAsync(
        SelectQuestionRequest request,
        CancellationToken cancellationToken)
    {
        var nicheId = string.IsNullOrWhiteSpace(request.NicheId) ? "csharp" : request.NicheId.Trim();
        var niche = await db.Niches
            .Include(x => x.Questions)
            .FirstOrDefaultAsync(x => x.Id == nicheId, cancellationToken)
            ?? throw new InvalidOperationException("Ниша не найдена.");

        if (niche.Questions.Count == 0)
        {
            throw new InvalidOperationException("Для этой ниши пока нет подготовленных вопросов.");
        }

        string text;
        var generated = request.GenerateNew;
        string? note = null;
        Guid? sourceId = null;
        string? expected = null;

        if (request.QuestionId is Guid questionId)
        {
            var picked = niche.Questions.FirstOrDefault(x => x.Id == questionId)
                ?? throw new InvalidOperationException("Вопрос не найден в банке этой ниши.");
            text = picked.Text;
            sourceId = picked.Id;
            expected = picked.ExpectedAnswer;
        }
        else if (generated)
        {
            var context = string.IsNullOrWhiteSpace(request.ContextQuestion)
                ? PickRandom(niche.Questions).Text
                : request.ContextQuestion.Trim();
            var result = await GenerateSimilarAsync(niche, context, cancellationToken);
            text = result.Text;
            expected = string.IsNullOrWhiteSpace(result.ExpectedAnswer)
                ? "Эталон не был сгенерирован. Добавьте ответ в банке вопросов."
                : result.ExpectedAnswer;
            var saved = await EnsureBankQuestionAsync(niche, text, expected, cancellationToken);
            sourceId = saved.Id;
            expected = saved.ExpectedAnswer;
            note = string.IsNullOrWhiteSpace(result.Note)
                ? "Вопрос сохранён в банк."
                : result.Note + " Вопрос сохранён в банк.";
        }
        else
        {
            var picked = PickRandom(niche.Questions);
            text = picked.Text;
            sourceId = picked.Id;
            expected = picked.ExpectedAnswer;
        }

        var attempt = new Attempt
        {
            Id = Guid.NewGuid(),
            NicheId = niche.Id,
            NicheName = niche.Name,
            QuestionText = text,
            WasGenerated = generated,
            GenerationNote = note,
            ShownAtUtc = DateTime.UtcNow,
            SourceQuestionId = sourceId,
            ExpectedAnswer = expected
        };

        db.Attempts.Add(attempt);
        await db.SaveChangesAsync(cancellationToken);

        return new QuestionShownDto(attempt.Id, sourceId, niche.Id, niche.Name, text, generated, note);
    }

    public async Task<BankQuestionDto> CreateBankQuestionAsync(
        BankQuestionWriteRequest request,
        CancellationToken cancellationToken)
    {
        var text = RequireText(request.Text, "Текст вопроса не может быть пустым.");
        var expected = RequireText(request.ExpectedAnswer, "Эталонный ответ не может быть пустым.");
        var nicheId = string.IsNullOrWhiteSpace(request.NicheId) ? "csharp" : request.NicheId.Trim();
        var niche = await db.Niches.FirstOrDefaultAsync(x => x.Id == nicheId, cancellationToken)
            ?? throw new InvalidOperationException("Ниша не найдена.");

        var duplicate = await FindBankQuestionAsync(nicheId, text, cancellationToken);
        if (duplicate is not null)
        {
            throw new InvalidOperationException("Такой вопрос уже есть в банке.");
        }

        var question = new Question
        {
            Id = Guid.NewGuid(),
            NicheId = niche.Id,
            Text = text,
            ExpectedAnswer = expected,
            Keywords = ""
        };
        db.Questions.Add(question);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Банк: добавлен вопрос {Id} ниша={Niche}", question.Id, niche.Id);
        return ToDto(question, niche.Name);
    }

    public async Task<BankQuestionDto> UpdateBankQuestionAsync(
        Guid id,
        BankQuestionWriteRequest request,
        CancellationToken cancellationToken)
    {
        var text = RequireText(request.Text, "Текст вопроса не может быть пустым.");
        var expected = RequireText(request.ExpectedAnswer, "Эталонный ответ не может быть пустым.");
        var question = await db.Questions.Include(x => x.Niche)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new InvalidOperationException("Вопрос не найден.");

        var duplicate = await FindBankQuestionAsync(question.NicheId, text, cancellationToken);
        if (duplicate is not null && duplicate.Id != id)
        {
            throw new InvalidOperationException("Такой вопрос уже есть в банке.");
        }

        question.Text = text;
        question.ExpectedAnswer = expected;
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Банк: изменён вопрос {Id}", question.Id);
        return ToDto(question, question.Niche?.Name ?? question.NicheId);
    }

    public async Task DeleteBankQuestionAsync(Guid id, CancellationToken cancellationToken)
    {
        var question = await db.Questions.FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new InvalidOperationException("Вопрос не найден.");
        db.Questions.Remove(question);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Банк: удалён вопрос {Id} ниша={Niche}", id, question.NicheId);
    }

    public async Task<VerdictDto> SubmitAnswerAsync(
        Guid attemptId,
        SubmitAnswerRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Answer))
        {
            throw new InvalidOperationException("Ответ не может быть пустым.");
        }

        var attempt = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId, cancellationToken)
            ?? throw new InvalidOperationException("Вопрос не найден. Сначала выберите вопрос.");

        var keywords = await FindKeywordsAsync(attempt, cancellationToken);
        var (status, text, usedLlm) = await GradeAsync(attempt.QuestionText, request.Answer.Trim(), keywords, cancellationToken);

        attempt.UserAnswer = request.Answer.Trim();
        attempt.VerdictStatus = status;
        attempt.VerdictText = text;
        attempt.UsedLlm = usedLlm;
        attempt.AnsweredAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        return new VerdictDto(attempt.Id, status, text, usedLlm);
    }

    public async Task<ExpectedAnswerDto> GetExpectedAnswerAsync(Guid attemptId, CancellationToken cancellationToken)
    {
        var attempt = await db.Attempts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == attemptId, cancellationToken)
            ?? throw new InvalidOperationException("Вопрос не найден. Сначала выберите вопрос.");

        var expected = attempt.ExpectedAnswer;
        if (string.IsNullOrWhiteSpace(expected) && attempt.SourceQuestionId is Guid sourceId)
        {
            expected = await db.Questions.AsNoTracking()
                .Where(x => x.Id == sourceId)
                .Select(x => x.ExpectedAnswer)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(expected))
        {
            throw new InvalidOperationException("Для этого вопроса эталонный ответ ещё не подготовлен.");
        }

        return new ExpectedAnswerDto(attempt.Id, expected, attempt.WasGenerated);
    }

    private async Task<(string Text, string? Note, Guid? SourceQuestionId, string? ExpectedAnswer)> GenerateSimilarAsync(
        Niche niche,
        string contextQuestion,
        CancellationToken cancellationToken)
    {
        var used = await db.Attempts.AsNoTracking()
            .Where(x => x.NicheId == niche.Id && x.WasGenerated)
            .Select(x => x.QuestionText)
            .ToListAsync(cancellationToken);
        var bankTexts = await db.Questions.AsNoTracking()
            .Where(x => x.NicheId == niche.Id)
            .Select(x => x.Text)
            .ToListAsync(cancellationToken);
        var usedSet = used.Concat(bankTexts).Select(Normalize).ToHashSet(StringComparer.Ordinal);

        var diagnostics = llm.Diagnostics;
        logger.LogInformation(
            "Новый вопрос: llmConfigured={Configured} keySource={KeySource} provider={Provider} CURSOR_API_KEY={Cursor} CURSOR_AGENT_ID={Agent} CURSOR_REPO_URL={Repo} OPENAI_API_KEY={OpenAi} LEARNIT_LLM_API_KEY={LearnIt} alreadyShown={ShownCount}",
            diagnostics.IsConfigured,
            diagnostics.KeySourceName ?? "none",
            diagnostics.ProviderName,
            diagnostics.CursorApiKeyPresent ? "present" : "absent",
            diagnostics.CursorAgentIdPresent ? "present" : "absent",
            diagnostics.CursorRepoUrlPresent ? "present" : "absent",
            diagnostics.OpenAiApiKeyPresent ? "present" : "absent",
            diagnostics.LearnItLlmApiKeyPresent ? "present" : "absent",
            usedSet.Count);

        if (llm.IsConfigured)
        {
            var generated = await TryGenerateWithLlmAsync(
                niche.Name,
                contextQuestion,
                used.Concat(bankTexts).ToList(),
                cancellationToken);
            if (generated is not null && !usedSet.Contains(Normalize(generated.Value.Question)))
            {
                logger.LogInformation("Новый вопрос: использован {Provider}, вопрос уникален.", diagnostics.ProviderName);
                var okNote = diagnostics.CursorApiKeyPresent
                    ? "Вопрос сгенерирован через Cursor Cloud Agents."
                    : "Вопрос сгенерирован через LLM.";
                return (generated.Value.Question, okNote, null, generated.Value.Expected);
            }

            if (generated is not null)
            {
                logger.LogInformation("Новый вопрос: LLM вернул уже показанный текст, переход к запасному списку.");
            }
            else
            {
                logger.LogWarning("Новый вопрос: LLM не вернул вопрос (ошибка вызова или пустой ответ). Запасной путь.");
            }
        }
        else
        {
            logger.LogInformation(
                "Новый вопрос: LLM не вызывался — ключ не задан (проверены CURSOR_API_KEY, OPENAI_API_KEY, LEARNIT_LLM_API_KEY). Запасной вопрос из банка.");
        }

        var fallback = BuildUniqueFallback(niche.Questions, contextQuestion, usedSet);
        if (fallback is null)
        {
            logger.LogWarning("Новый вопрос: запасные уникальные формулировки закончились.");
            throw new InvalidOperationException("Все запасные «новые вопросы» уже были показаны. Выберите вопрос из списка или очистите банк.");
        }

        var note = llm.IsConfigured
            ? $"{diagnostics.ProviderName} не дал новый уникальный вопрос. Показан запасной вопрос в том же контексте."
            : "Ключ API не задан (CURSOR_API_KEY, OPENAI_API_KEY или LEARNIT_LLM_API_KEY). LLM не вызывался. Показан запасной вопрос в том же контексте.";
        logger.LogInformation("Новый вопрос: запасной шаблон, sourceQuestionId={SourceId}", fallback.Value.SourceId);
        return (fallback.Value.Text, note, fallback.Value.SourceId, fallback.Value.Expected);
    }

    private async Task<(string Question, string Expected)?> TryGenerateWithLlmAsync(
        string nicheName,
        string contextQuestion,
        IReadOnlyList<string> used,
        CancellationToken cancellationToken)
    {
        var avoid = used.Count == 0
            ? "Пока запрещённых повторов нет."
            : "Не повторяй и не перефразируй эти уже показанные вопросы:\n- " + string.Join("\n- ", used.TakeLast(40));

        var raw = await llm.CompleteAsync(
            """
            Ты — собеседующий и преподаватель. Отвечай ТОЛЬКО JSON без обёртки:
            {"question":"текст нового вопроса на русском","expectedAnswer":"развёрнутый эталон на русском в Markdown"}
            Эталон обязан быть длинным и структурированным, в стиле подробного ответа ChatGPT:
            - заголовок и разделы ## 1. ... ## 6. ...
            - абзацы, списки, таблицы Markdown
            - примеры C# в блоках ```csharp
            Не копируй исходный вопрос и не повторяй запрещённый список.
            """,
            $"Ниша: {nicheName}. Похожий контекст: {contextQuestion}\n{avoid}",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (TryParseGenerated(raw, out var parsed))
        {
            return parsed;
        }

        var text = raw.Trim().Trim('"');
        return string.IsNullOrWhiteSpace(text) ? null : (text, "");
    }

    private static (string Text, Guid SourceId, string Expected)? BuildUniqueFallback(
        IReadOnlyList<Question> bank,
        string contextQuestion,
        HashSet<string> usedNormalized)
    {
        var ordered = bank
            .OrderByDescending(q => Similar(q.Text, contextQuestion))
            .ThenBy(_ => Random.Shared.Next())
            .ToList();

        foreach (var question in ordered)
        {
            foreach (var template in FallbackTemplates)
            {
                var text = string.Format(template, TrimQuestion(question.Text));
                if (!usedNormalized.Contains(Normalize(text)))
                {
                    return (text, question.Id, question.ExpectedAnswer);
                }
            }
        }

        return null;
    }

    private async Task<(string Status, string Text, bool UsedLlm)> GradeAsync(
        string question,
        string answer,
        string keywords,
        CancellationToken cancellationToken)
    {
        if (llm.IsConfigured)
        {
            var raw = await llm.CompleteAsync(
                """
                Ты — строгий, но справедливый экзаменатор. Эталонные ответы в банке — развёрнутые, со структурой, таблицами и кодом.
                Оценивай полноту: определения, когда выполняется код, отличия операторов, примеры, ловушки.
                Короткий ответ без структуры — максимум partial.
                Отвечай ТОЛЬКО JSON:
                {"status":"correct"|"partial"|"incorrect","text":"разбор на русском; можно короткие абзацы"}
                """,
                $"Вопрос: {question}\nОтвет кандидата: {answer}",
                cancellationToken);

            if (!string.IsNullOrWhiteSpace(raw) && TryParseVerdict(raw, out var parsed))
            {
                logger.LogInformation("Оценка: {Provider} status={Status}", llm.Diagnostics.ProviderName, parsed.Status);
                return (parsed.Status, parsed.Text, true);
            }

            logger.LogWarning("Оценка: {Provider} не дал разбор, локальная эвристика.", llm.Diagnostics.ProviderName);
        }
        else
        {
            logger.LogInformation("Оценка: пропущена — нет CURSOR_API_KEY / OPENAI_API_KEY. Локальная эвристика.");
        }

        var heuristic = GradeByKeywords(answer, keywords);
        var prefix = llm.IsConfigured
            ? $"{llm.Diagnostics.ProviderName} недоступен, использована локальная эвристика. "
            : "Нет API-ключа (CURSOR_API_KEY), использована локальная эвристика. ";
        return (heuristic.Status, prefix + heuristic.Text, false);
    }

    private async Task<string> FindKeywordsAsync(Attempt attempt, CancellationToken cancellationToken)
    {
        if (attempt.SourceQuestionId is Guid sourceId)
        {
            var fromSource = await db.Questions.AsNoTracking()
                .Where(x => x.Id == sourceId)
                .Select(x => x.Keywords)
                .FirstOrDefaultAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(fromSource))
            {
                return fromSource;
            }
        }

        var match = await db.Questions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.NicheId == attempt.NicheId && x.Text == attempt.QuestionText, cancellationToken);
        return match?.Keywords ?? "";
    }

    private static (string Status, string Text) GradeByKeywords(string answer, string keywords)
    {
        var terms = keywords
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Length >= 3)
            .ToArray();

        if (terms.Length == 0)
        {
            var longEnough = answer.Length >= 40;
            return longEnough
                ? ("partial", "Эталонных ключевых слов нет. Ответ принят как частичный: его нужно проверить вручную.")
                : ("incorrect", "Ответ слишком короткий для содержательной проверки без LLM.");
        }

        var haystack = answer.ToLowerInvariant();
        var hits = terms.Count(term => haystack.Contains(term.ToLowerInvariant(), StringComparison.Ordinal));
        var ratio = (double)hits / terms.Length;

        if (ratio >= 0.5)
        {
            return ("correct", $"По ключевым словам ответ выглядит верным ({hits} из {terms.Length}). Это черновая оценка без модели.");
        }

        if (ratio >= 0.25 || hits >= 2)
        {
            return ("partial", $"Есть часть нужных идей ({hits} из {terms.Length} ключевых слов). Дополните ответ.");
        }

        return ("incorrect", $"Ключевые идеи почти не встречаются ({hits} из {terms.Length}). Уточните определения и отличия.");
    }

    private static bool TryParseVerdict(string raw, out (string Status, string Text) result)
    {
        result = default;
        var json = ExtractJson(raw);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var status = root.GetProperty("status").GetString()?.Trim().ToLowerInvariant();
            var text = root.GetProperty("text").GetString()?.Trim();
            if (status is not ("correct" or "partial" or "incorrect") || string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            result = (status, text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseGenerated(string raw, out (string Question, string Expected) result)
    {
        result = default;
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(raw));
            var question = doc.RootElement.GetProperty("question").GetString()?.Trim();
            var expected = doc.RootElement.TryGetProperty("expectedAnswer", out var expectedEl)
                ? expectedEl.GetString()?.Trim()
                : "";
            if (string.IsNullOrWhiteSpace(question))
            {
                return false;
            }

            result = (question, expected ?? "");
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string ExtractJson(string raw)
    {
        var trimmed = raw.Trim();
        var fence = Regex.Match(trimmed, "```(?:json)?\\s*(\\{[\\s\\S]*?\\})\\s*```", RegexOptions.IgnoreCase);
        if (fence.Success)
        {
            return fence.Groups[1].Value;
        }

        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return trimmed[start..(end + 1)];
        }

        return trimmed;
    }

    private static string TrimQuestion(string text) => text.Trim().TrimEnd('?').Trim();

    private static string Normalize(string text) =>
        Regex.Replace(text.Trim().ToLowerInvariant(), "\\s+", " ");

    private static int Similar(string left, string right)
    {
        var a = Normalize(left);
        var b = Normalize(right);
        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        return a.Contains(b) || b.Contains(a) ? 1 : 0;
    }

    private async Task<Question> EnsureBankQuestionAsync(
        Niche niche,
        string text,
        string expected,
        CancellationToken cancellationToken)
    {
        var existing = await FindBankQuestionAsync(niche.Id, text, cancellationToken);
        if (existing is not null)
        {
            if (string.IsNullOrWhiteSpace(existing.ExpectedAnswer) && !string.IsNullOrWhiteSpace(expected))
            {
                existing.ExpectedAnswer = expected;
                await db.SaveChangesAsync(cancellationToken);
            }

            return existing;
        }

        var question = new Question
        {
            Id = Guid.NewGuid(),
            NicheId = niche.Id,
            Text = text.Trim(),
            ExpectedAnswer = expected.Trim(),
            Keywords = ""
        };
        db.Questions.Add(question);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Банк: автосохранён сгенерированный вопрос {Id}", question.Id);
        return question;
    }

    private async Task<Question?> FindBankQuestionAsync(
        string nicheId,
        string text,
        CancellationToken cancellationToken)
    {
        var normalized = Normalize(text);
        var candidates = await db.Questions
            .Where(x => x.NicheId == nicheId)
            .ToListAsync(cancellationToken);
        return candidates.FirstOrDefault(x => Normalize(x.Text) == normalized);
    }

    private static BankQuestionDto ToDto(Question question, string nicheName) =>
        new(question.Id, question.NicheId, nicheName, question.Text, question.ExpectedAnswer, ShortTitle(question.Text));

    internal static string ShortTitle(string text)
    {
        var line = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var q = line.IndexOf('?');
        if (q > 8 && q <= 96)
        {
            return line[..(q + 1)];
        }

        return line.Length <= 72 ? line : line[..69] + "...";
    }

    private static string RequireText(string? value, string error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(error);
        }

        return value.Trim();
    }

    private static Question PickRandom(IReadOnlyList<Question> questions) =>
        questions[Random.Shared.Next(questions.Count)];
}
