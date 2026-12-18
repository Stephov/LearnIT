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
        "На уровне Senior, в production-сервисе: как тема «{0}» проявляется под нагрузкой? Какие failure modes, метрики и дампы вы смотрите, и какой naive-паттерн запретите в code review?",
        "Разберите внутренности CLR/.NET вокруг: {0} Что происходит в памяти, на thread pool и при GC? Где типичный Senior-баг, который джун не заметит?",
        "Спроектируйте границу модуля, где критично: {0} Контракты, идемпотентность, транзакции, наблюдаемость — почему учебниковое решение не пройдёт архитектурное ревью?",
        "Сравните два production-подхода к: {0} Throughput, tail latency, аллокации, отмена, backpressure — когда какой выбираете и что сломается при неверном выборе?"
    ];

    private static readonly (string Text, string Expected)[] SeniorFallbackQuestions =
    [
        (
            "Почему в ASP.NET Core возникает ThreadPool starvation даже при async/await? Как отличить её от deadlock на SynchronizationContext, какие метрики и дампы смотреть, какой паттерн (sync-over-async, .Result, Task.Run вокруг I/O) вы запретите в code review?",
            """
            ## 1. Суть
            `async/await` не спасает, если продолжения не находят свободный worker: все потоки пула стоят в блокирующих вызовах, а I/O-колбэки некому выполнить.

            ## 2. Starvation vs deadlock
            | | Starvation | Deadlock (классика ASP.NET Framework) |
            |---|---|---|
            | Механизм | пул занят blocking-work | `.Result` ждёт контекст, который ждёт тот же поток |
            | ASP.NET Core | нет SyncContext по умолчанию | реже, но `.GetAwaiter().GetResult()` всё равно вреден |
            | Симптом | очередь thread pool растёт, latency «внезапно» | полный стоп запроса |

            ## 3. Диагностика
            `ThreadPool.GetAvailableThreads`, EventCounter `threadpool-queue-length`, `dotnet-dump` / `dotnet-stack`, `clrthreads`. Ищите `Monitor.Wait`, `Task.Wait`, sync I/O, `lock` вокруг `await` (не компилируется, но эквивалент через `.Result`).

            ## 4. Code review
            Запретить `.Result`/`.Wait()` на async API, `Task.Run` «чтобы сделать async» вокруг уже асинхронного I/O, длинный CPU без `Task.Run`/`Channel` на выделенном лимите.

            ```csharp
            // плохо
            var data = http.GetStringAsync(url).Result;

            // лучше
            var data = await http.GetStringAsync(url, ct);
            ```
            """
        ),
        (
            "Как ExecutionContext и AsyncLocal<T> протекают через await в ASP.NET Core? Чем это опасно для HttpContext, логирования и tenant-id, и когда Capture/SuppressExecutionContext имеет смысл?",
            """
            ## 1. ExecutionContext
            При `await` CLR по умолчанию **захватывает** ExecutionContext: `AsyncLocal`, security, culture, `IHttpContextAccessor` через AsyncLocal.

            ## 2. Утечки
            Фоновая `Task.Run` без изоляции уносит tenant/user предыдущего запроса. Кэш «синглтон + AsyncLocal» даёт кросс-tenant баги.

            ## 3. Suppress
            `Task.Factory.StartNew(..., TaskCreationOptions.DenyChildAttach)` не отключает EC. Нужен `ExecutionContext.SuppressFlow()` или явно передать значения аргументами, а не через AsyncLocal.

            ```csharp
            var tenant = _tenant.Value;
            _ = Task.Run(() => Process(tenant), ct); // копия значения, не AsyncLocal
            ```

            ## 4. HttpContext
            Не использовать `HttpContext` после того, как запрос завершился; не захватывать его в singleton. Accessor безопасен только внутри запроса.

            ## 5. Code review
            Искать `AsyncLocal` в static/singleton, fire-and-forget без копии данных, `ConfigureAwait(false)` как «защиту» от EC (это про SyncContext, не про AsyncLocal).
            """
        ),
        (
            "Как устроены поколения GC, LOH и POH в .NET, и как pinned handles / LOH-фрагментация убивают latency сервиса? Что вы измерите перед тем как трогать GCSettings / Server GC?",
            """
            ## 1. Поколения
            Gen0/1 — эфемерные; Gen2 — полный обход. Server GC: куча на логический CPU, выше throughput, хуже на маленьком контейнере.

            ## 2. LOH / POH
            Объекты ≥ ~85 КБ → LOH, собирается с Gen2. POH — для pinned (GC 5+), чтобы не держать LOH фрагментированным.

            ## 3. Прод-симптомы
            Пилы pause time, рост Gen2, LOH fragmentation, `GC.GetGCMemoryInfo()`. Pinned буферы сокетов без пула.

            ## 4. Что не делать
            Не выключать GC и не звать `GC.Collect` «на всякий случай». Сначала: аллокации на RPS (`dotnet-counters`, `dotMemory`/`PerfView`), `ArrayPool`/`IMemoryOwner`, `pipeline`/`Span`.

            ```csharp
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try { /* I/O */ }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
            ```
            """
        ),
        (
            "Когда Span<T>/stackalloc оправданы в hot path, и какие ограничения ref struct ломают async, итераторы и поля классов? Как не устроить use-after-return буфера на стеке?",
            """
            ## 1. Зачем Span
            Срез без копии: парсинг, UTF-8, SIMD. `stackalloc` — без кучи, но лимит стека и опасность побега ссылки.

            ## 2. ref struct
            `Span<T>` нельзя положить в поле класса, в async state machine, в `yield`, в массив. Поэтому `ReadOnlySequence<T>` / `IMemoryOwner<T>` на границе async.

            ## 3. Ловушка
            Возврат `Span` на `stackalloc` из метода — дыра. Держать span только в синхронном кадре.

            ```csharp
            int Sum(ReadOnlySpan<int> xs)
            {
                var s = 0;
                foreach (var x in xs) s += x;
                return s;
            }
            ```

            ## 4. Code review
            `stackalloc` в цикле на неограниченном размере, `MemoryMarshal` без проверки длины, смешение `Span` и async без копии в `Memory<T>`.
            """
        ),
        (
            "Как в EF Core отличить клиентскую фильтрацию от SQL, где N+1 и tracking съедают память, и когда compiled query / AsNoTrackingWithIdentityResolution оправданы? Приведите опасный LINQ, который «выглядит нормально».",
            """
            ## 1. IQueryable vs клиент
            Всё, что не транслируется (произвольный метод C#, `DateTime.Now` неаккуратно, навигация после `ToList`) уезжает в память.

            ## 2. N+1
            Ленивые навигации или цикл `foreach` + `await query.Where(x => x.Id == id)` без `Include`/`Select` проекции.

            ## 3. Tracking
            Change tracker держит снимки; на read-only API — `AsNoTracking()`. Identity resolution нужен, если граф сущностей без трекинга, но с повторяющимися ключами.

            ```csharp
            // плохо: клиент + полная таблица
            db.Orders.ToList().Where(o => IsActive(o));

            // лучше: проекция + SQL
            await db.Orders.AsNoTracking()
                .Where(o => o.Status == Status.Active)
                .Select(o => new OrderListItem(o.Id, o.Total))
                .ToListAsync(ct);
            ```

            ## 4. Compiled query
            Горячий путь с постоянной формой LINQ — снимает повторную трансляцию. Не для ад-хок фильтров с динамическим деревом.
            """
        ),
        (
            "Как спроектировать outbox (или inbox) вместо распределённой транзакции между БД и брокером? Какие идемпотентность, порядок, at-least-once и дедуп вы заложите, и почему двухфазный commit обычно хуже?",
            """
            ## 1. Проблема
            `SaveChanges` + `Publish` не атомарны: сообщение без строки или строка без события.

            ## 2. Outbox
            В одной транзакции БД: бизнес-строка + запись outbox. Отдельный publisher читает outbox и шлёт в брокер, помечает sent.

            ## 3. Гарантии
            At-least-once → потребитель идемпотентен (inbox по message-id). Порядок не гарантирован между партициями. Retry с backoff, не бесконечный цикл яда.

            ## 4. Почему не 2PC
            DTC хрупкий, долгие блокировки, плохая облачная история. Outbox масштабируется обычной БД.

            ## 5. Code review
            «Fire-and-forget publish после SaveChanges», уникальный индекс на inbox, идемпотентный handler, корреляция `trace-id`.
            """
        ),
        (
            "Чем System.Threading.Channels отличается от BlockingCollection для backpressure между producer и consumer в .NET-сервисе? Когда BoundedChannelFullMode.Wait vs DropOldest, и как отмена и SingleReader влияют на throughput?",
            """
            ## 1. Channel
            Асинхронный, без блокировки потока на `await Reader.ReadAsync`. `BlockingCollection` — синхронные `Take`/`Add`, ест worker thread.

            ## 2. Backpressure
            Bounded channel: producer ждёт (`Wait`), дропает (`DropOldest`/`DropWrite`) или кидает. Для телеметрии часто DropOldest; для платежей — Wait + лимит, иначе теряем деньги.

            ## 3. Опции
            `SingleReader`/`SingleWriter` снимают синхронизацию. `AllowSynchronousContinuations` — осторожно (реентрантность).

            ```csharp
            var ch = Channel.CreateBounded<Job>(new BoundedChannelOptions(256)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true
            });
            ```

            ## 4. Отмена
            Прокидывать `CancellationToken` в Read/Write, complete writer при shutdown, дочитать остаток или явно Drop.
            """
        ),
        (
            "Когда ValueTask оправдан вместо Task, какие инварианты (однократный await, GetResult, IValueTaskSource) ломают код, и как это связано с IValueTaskSource пулами на hot path сокетов?",
            """
            ## 1. Зачем
            Снять аллокацию `Task` когда результат часто уже готов (кэш, completed I/O). Hot path Kestrel/Sockets.

            ## 2. Инварианты
            `ValueTask` нельзя await дважды, нельзя `.GetAwaiter().GetResult()` после await, нельзя забыть consume. После `AsTask()` исходный ValueTask больше не трогать.

            ## 3. IValueTaskSource
            Объект-источник переиспользуется пулом; повторное использование до завершения await — use-after-free логики.

            ```csharp
            ValueTask<int> ReadAsync() => _cache.TryGet(out var n)
                ? new ValueTask<int>(n)
                : new ValueTask<int>(LoadAsync());
            ```

            ## 4. Правило
            Публичный API библиотеки — чаще `Task`. `ValueTask` — измеренный hot path. Не «оптимизировать всё».
            """
        )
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

    public async Task<BankQuestionDto> GenerateExpectedAsync(
        GenerateExpectedRequest request,
        CancellationToken cancellationToken)
    {
        var text = RequireText(request.Text, "Введите текст вопроса.");
        var nicheId = string.IsNullOrWhiteSpace(request.NicheId) ? "csharp" : request.NicheId.Trim();
        var niche = await db.Niches.FirstOrDefaultAsync(x => x.Id == nicheId, cancellationToken)
            ?? throw new InvalidOperationException("Ниша не найдена.");

        if (!llm.IsConfigured)
        {
            throw new InvalidOperationException("Нет API-ключа LLM. Задайте CURSOR_API_KEY (user-secrets).");
        }

        var raw = await llm.CompleteAsync(
            """
            Ты — Principal .NET. Язык: технический русский, без лозунгов.
            Дан готовый вопрос. Напиши ТОЛЬКО эталонный ответ. question не выдумывай заново.

            Отвечай ТОЛЬКО JSON без обёртки:
            {"expectedAnswer":"полный эталон Markdown"}

            expectedAnswer обязателен и той же глубины, что эталоны банка Data/*.md:
            1) Сразу **Что.** **Где.** **Когда.** (механизм, место, момент исполнения).
            2) Затем ## 1. … ## 6. (не меньше шести разделов).
            3) Минимум одна таблица Markdown и один блок ```csharp.
            4) Инварианты и failure modes. Длинный текст (тысячи символов), не абзац.
            """,
            $"Ниша: {niche.Name}. Вопрос:\n{text}",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(
                "Cursor не вернул текст ответа. Если агент ещё RUNNING — подождите и нажмите ещё раз (опрос продолжится). Это не отсутствие ключа.");
        }

        var expected = "";
        var parsed = TryParseExpectedOnly(raw, out expected);
        if (!parsed || !IsBankDepthExpected(expected))
        {
            logger.LogWarning(
                "Генерация эталона: LLM не дал банк-глубину (len={Length}).",
                expected.Length);
            throw new InvalidOperationException(
                "LLM не вернул эталон нужной глубины (Что/Где/Когда, шесть разделов, csharp). Смотрите лог опроса агента.");
        }

        var existing = await FindBankQuestionAsync(nicheId, text, cancellationToken);
        if (existing is not null)
        {
            return await UpdateBankQuestionAsync(
                existing.Id,
                new BankQuestionWriteRequest(nicheId, text, expected),
                cancellationToken);
        }

        return await CreateBankQuestionAsync(
            new BankQuestionWriteRequest(nicheId, text, expected),
            cancellationToken);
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
            (string Question, string Expected)? generated = null;
            try
            {
                generated = await TryGenerateWithLlmAsync(
                    niche.Name,
                    contextQuestion,
                    used.Concat(bankTexts).ToList(),
                    cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Новый вопрос: LLM отменён по таймауту, переход к запасному списку.");
            }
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
                logger.LogWarning("Новый вопрос: LLM не вернул вопрос (ошибка, таймаут или пустой ответ). Запасной путь.");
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
            ? $"{diagnostics.ProviderName} не успел или не дал уникальный вопрос за отведённое время. RUNNING-run не отменяется — подождите и повторите. Показан запасной вопрос."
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
            Ты — Principal .NET interviewer. Уровень Senior/Staff. Язык: технический русский, без лозунгов.

            Отвечай ТОЛЬКО JSON без обёртки:
            {"question":"один новый вопрос на русском","expectedAnswer":"полный эталон Markdown"}

            question без expectedAnswer НЕДОПУСТИМ. expectedAnswer обязателен и должен быть таким же подробным, как эталоны банка (LinqDeferredAnswer.md и остальные Data/*.md).

            Структура expectedAnswer строго:
            1) Сразу после заголовка три абзаца:
               **Что.** механизм / тип / контракт (не метафора).
               **Где.** процесс, куча/стек/куча поколений, SQL, kernel, поток.
               **Когда.** момент исполнения или критерий применения.
            2) Затем полные разделы ## 1. … ## 6. (не меньше шести).
            3) Минимум одна таблица Markdown и минимум один блок ```csharp с компилируемым фрагментом.
            4) Инварианты, failure modes, аллокации/потоки/SQL vs CLR — не краткий абзац.
            5) Объём: длинный Markdown (тысячи символов), сопоставимый с банком. Не «краткий ответ», не список тезисов без кода.

            Вопрос — production: CLR/runtime, GC, память, threading, async, EF/SQL, границы сервисов, backpressure, дампы/метрики.

            ЗАПРЕЩЕНО:
            - пустой или короткий expectedAnswer;
            - junior-словари («что такое class», «перечислите ключевые слова»);
            - лозунги («важно помнить», «на senior-уровне ждут»);
            - копировать junior-контекст — подними тему.
            Не повторяй запрещённый список вопросов.
            """,
            $"Ниша: {nicheName}. Тема-ориентир (не копируй уровень, только направление): {contextQuestion}\n{avoid}",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (TryParseGenerated(raw, out var parsed))
        {
            if (IsBankDepthExpected(parsed.Expected))
            {
                return parsed;
            }

            logger.LogWarning(
                "Новый вопрос: эталон LLM не дотягивает до банка (expectedLength={Length}), ответ отброшен.",
                parsed.Expected.Length);
        }

        return null;
    }

    private static (string Text, Guid SourceId, string Expected)? BuildUniqueFallback(
        IReadOnlyList<Question> bank,
        string contextQuestion,
        HashSet<string> usedNormalized)
    {
        foreach (var item in SeniorFallbackQuestions.OrderBy(_ => Random.Shared.Next()))
        {
            if (!usedNormalized.Contains(Normalize(item.Text)))
            {
                return (item.Text, Guid.Empty, item.Expected);
            }
        }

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
                Ты — экзаменатор Senior/Staff .NET. Эталоны банка начинаются с Что/Где/Когда, затем механизмы, таблицы, код.
                Сначала проверь тезис: точные определения (механизм, место в runtime/процессе, момент исполнения). Без что/где/когда — не выше partial.
                Лозунги без терминов CLR/API — incorrect или partial.
                Дальше: инварианты, failure modes, аллокации, потоки, SQL vs CLR.
                Отвечай ТОЛЬКО JSON:
                {"status":"correct"|"partial"|"incorrect","text":"технический разбор на русском; без лозунгов"}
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
            if (string.IsNullOrWhiteSpace(question) || string.IsNullOrWhiteSpace(expected))
            {
                return false;
            }

            result = (question, expected);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseExpectedOnly(string raw, out string expected)
    {
        expected = "";
        try
        {
            using var doc = JsonDocument.Parse(ExtractJson(raw));
            if (doc.RootElement.TryGetProperty("expectedAnswer", out var expectedEl))
            {
                expected = expectedEl.GetString()?.Trim() ?? "";
            }

            return !string.IsNullOrWhiteSpace(expected);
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

    internal static bool IsBankDepthExpected(string expected)
    {
        if (string.IsNullOrWhiteSpace(expected) || expected.Length < 800)
        {
            return false;
        }

        var hasThesis =
            expected.Contains("**Что.", StringComparison.Ordinal)
            && expected.Contains("**Где.", StringComparison.Ordinal)
            && expected.Contains("**Когда.", StringComparison.Ordinal);
        var headings = Regex.Matches(expected, @"^##\s+", RegexOptions.Multiline).Count;
        var hasCsharp = expected.Contains("```csharp", StringComparison.Ordinal);
        return hasThesis && headings >= 6 && hasCsharp;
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
