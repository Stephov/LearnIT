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
            **Что.** Starvation: все worker'ы пула заняты блокирующей работой, I/O-продолжениям некому выполниться. `async/await` сам по себе пул не расширяет.

            **Где.** Thread pool процесса ASP.NET Core. По умолчанию нет `SynchronizationContext`; классический deadlock на контексте — другой механизм.

            **Когда.** Симптом — рост `threadpool-queue-length` и latency, пока `.Result` / sync I/O держат workers.

            ## 1. Starvation vs deadlock

            | | Starvation | Deadlock (SyncContext) |
            |---|---|---|
            | Механизм | пул в blocking-work | `.Result` ждёт контекст, занятый тем же запросом |
            | ASP.NET Core | типичный | редок: контекста нет |

            ## 2. Диагностика

            `ThreadPool.GetAvailableThreads`, `dotnet-counters` `threadpool-queue-length`, `dotnet-stack`. Ищите `.Result`, `.Wait()`, sync I/O.

            ## 3. Code review

            ```csharp
            var data = await http.GetStringAsync(url, ct); // не .Result
            ```

            Запретить `.Result`/`.Wait()` на async API и `Task.Run` вокруг уже асинхронного I/O.
            """
        ),
        (
            "Как ExecutionContext и AsyncLocal<T> протекают через await в ASP.NET Core? Чем это опасно для HttpContext, логирования и tenant-id, и когда Capture/SuppressExecutionContext имеет смысл?",
            """
            **Что.** При `await` CLR захватывает `ExecutionContext`: `AsyncLocal`, culture, security. `ConfigureAwait(false)` это не отключает.

            **Где.** Поток continuation в процессе ASP.NET Core. `IHttpContextAccessor` тоже сидит на AsyncLocal.

            **Когда.** Фоновая `Task.Run` без копии значений уносит tenant предыдущего запроса. `HttpContext` после конца запроса невалиден.

            ## 1. Поток значений

            | Канал | Протекает через await |
            |---|---|
            | `AsyncLocal<T>` | да |
            | `SynchronizationContext` | нет в ASP.NET Core по умолчанию |
            | `HttpContext` accessor | да, пока запрос жив |

            ## 2. Изоляция

            ```csharp
            var tenant = _tenant.Value;
            _ = Task.Run(() => Process(tenant), ct);
            ```

            ## 3. Suppress

            `ExecutionContext.SuppressFlow()` — редкий fire-and-forget. Не хранить `AsyncLocal` в singleton-кэше.
            """
        ),
        (
            "Как устроены поколения GC, LOH и POH в .NET, и как pinned handles / LOH-фрагментация убивают latency сервиса? Что вы измерите перед тем как трогать GCSettings / Server GC?",
            """
            **Что.** Поколенческий GC: Gen0/1 эфемерные, Gen2 — полный обход. LOH — объекты ≥ ~85 КБ; POH — pinned.

            **Где.** Managed heaps процесса; Server GC — куча на логический CPU.

            **Когда.** Pause и фрагментация видны на RPS с pinned-буферами и крупными массивами без пула. `GC.Collect` «на всякий случай» не чинит latency.

            ## 1. Куча

            | Область | Порог / роль |
            |---|---|
            | Gen0/1 | короткие объекты |
            | Gen2 | долгожители |
            | LOH | ≥ ~85 КБ, с Gen2 |

            ## 2. Пул вместо LOH

            ```csharp
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try { /* I/O */ }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
            ```

            ## 3. Замер

            Сначала `dotnet-counters` / `GC.GetGCMemoryInfo()`, потом флаги Server GC. Не трогать `GCSettings` без p99.
            """
        ),
        (
            "Когда Span<T>/stackalloc оправданы в hot path, и какие ограничения ref struct ломают async, итераторы и поля классов? Как не устроить use-after-return буфера на стеке?",
            """
            **Что.** `Span<T>` — срез без копии; `stackalloc` — буфер в кадре стека. Это `ref struct`: жить в куче нельзя.

            **Где.** Только синхронный кадр. Через `await` / поле `class` — `Memory<T>` / `IMemoryOwner<T>`.

            **Когда.** Парсинг, UTF-8, SIMD на hot path. Возврат `Span` на `stackalloc` из метода — use-after-return.

            ## 1. Запреты ref struct

            | Нельзя | Почему |
            |---|---|
            | поле `class` | побег в кучу |
            | `async` / `yield` | state machine в куче |
            | boxing | объект кучи |

            ## 2. Кадр

            ```csharp
            int Sum(ReadOnlySpan<int> xs)
            {
                var s = 0;
                foreach (var x in xs) s += x;
                return s;
            }
            ```

            ## 3. Code review

            `stackalloc` в цикле без верхней границы и смешение `Span` с async без копии в `Memory<T>`.
            """
        ),
        (
            "Как в EF Core отличить клиентскую фильтрацию от SQL, где N+1 и tracking съедают память, и когда compiled query / AsNoTrackingWithIdentityResolution оправданы? Приведите опасный LINQ, который «выглядит нормально».",
            """
            **Что.** `IQueryable` — дерево `Expression`; не транслируемое уезжает в CLR после материализации.

            **Где.** Провайдер EF / SQL Server vs память процесса после `ToList`/`AsEnumerable`.

            **Когда.** `ToList()` до фильтра, произвольный метод C# в `Where`, цикл с новым запросом на id — N+1 или полная таблица.

            ## 1. Клиент vs SQL

            ```csharp
            db.Orders.ToList().Where(o => IsActive(o)); // вся таблица
            await db.Orders.AsNoTracking()
                .Where(o => o.Status == Status.Active)
                .Select(o => new OrderListItem(o.Id, o.Total))
                .ToListAsync(ct);
            ```

            ## 2. Tracking

            | Режим | Память |
            |---|---|
            | tracking | снимки change tracker |
            | `AsNoTracking()` | read-only API |

            ## 3. Compiled query

            Постоянная форма LINQ на hot path. Не для динамического дерева фильтров.
            """
        ),
        (
            "Как спроектировать outbox (или inbox) вместо распределённой транзакции между БД и брокером? Какие идемпотентность, порядок, at-least-once и дедуп вы заложите, и почему двухфазный commit обычно хуже?",
            """
            **Что.** `SaveChanges` + `Publish` не атомарны. Outbox: бизнес-строка и запись сообщения в **одной** транзакции БД.

            **Где.** Таблица outbox в той же БД, что агрегат; отдельный publisher шлёт в брокер.

            **Когда.** После commit publisher читает pending и помечает sent. Потребитель — at-least-once + inbox по message-id.

            ## 1. Гарантии

            | Свойство | Как |
            |---|---|
            | at-least-once | retry publisher |
            | идемпотентность | inbox / уникальный message-id |
            | порядок | не между партициями |

            ## 2. Почему не 2PC

            DTC держит долгие блокировки и плохо живёт в облаке. Outbox масштабируется обычной БД.

            ## 3. Code review

            ```csharp
            await db.SaveChangesAsync(ct); // вместе с OutboxRow, не Publish после
            ```
            """
        ),
        (
            "Чем System.Threading.Channels отличается от BlockingCollection для backpressure между producer и consumer в .NET-сервисе? Когда BoundedChannelFullMode.Wait vs DropOldest, и как отмена и SingleReader влияют на throughput?",
            """
            **Что.** `Channel<T>` — асинхронная очередь: `ReadAsync` не держит worker. `BlockingCollection` — синхронные `Take`/`Add`.

            **Где.** Память процесса между producer и consumer. Bounded channel задаёт backpressure.

            **Когда.** Платежи — `Wait` и лимит (нельзя терять). Телеметрия — часто `DropOldest`. Shutdown: CT + complete writer.

            ## 1. Режимы полной очереди

            | `FullMode` | Эффект |
            |---|---|
            | `Wait` | producer ждёт слот |
            | `DropOldest` | теряем старое |
            | `DropWrite` | теряем новое |

            ## 2. Опции

            ```csharp
            var ch = Channel.CreateBounded<Job>(new BoundedChannelOptions(256)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true
            });
            ```

            ## 3. Отмена

            Прокидывать `CancellationToken` в Read/Write; `SingleReader` снимает лишнюю синхронизацию.
            """
        ),
        (
            "Когда ValueTask оправдан вместо Task, какие инварианты (однократный await, GetResult, IValueTaskSource) ломают код, и как это связано с IValueTaskSource пулами на hot path сокетов?",
            """
            **Что.** `ValueTask` — struct-awaitable: готовое значение, `Task` или `IValueTaskSource`. Цель — не выделять `Task` на sync-complete.

            **Где.** Hot path Kestrel/сокеты/`PipeReader`. Публичный API сервиса — чаще `Task`.

            **Когда.** Кэш hit / completed I/O после замера Gen0. Повторный await pooled-слота — чужие данные.

            ## 1. Контракт

            | Действие | ValueTask |
            |---|---|
            | await дважды | запрещён |
            | `AsTask()` | исходный больше не трогать |
            | consume | ровно один раз |

            ## 2. Пример

            ```csharp
            ValueTask<int> ReadAsync() => _cache.TryGet(out var n)
                ? new ValueTask<int>(n)
                : new ValueTask<int>(LoadAsync());
            ```

            ## 3. Правило

            `IValueTaskSource` пулится; не копить незавершённые ValueTask. Без профиля — `Task`.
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
            .OrderByDescending(x => x.IsFavorite)
            .ThenBy(x => x.Niche!.Name)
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
        var expected = BankMarkdown.Normalize(
            RequireText(request.ExpectedAnswer, "Эталонный ответ не может быть пустым."));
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

    public async Task<GeneratedExpectedDto> GenerateExpectedAsync(
        GenerateExpectedRequest request,
        CancellationToken cancellationToken)
    {
        var text = RequireText(request.Text, "Введите текст вопроса.");
        var nicheId = string.IsNullOrWhiteSpace(request.NicheId) ? "csharp" : request.NicheId.Trim();
        var niche = await db.Niches.FirstOrDefaultAsync(x => x.Id == nicheId, cancellationToken)
            ?? throw new InvalidOperationException("Ниша не найдена.");

        if (!llm.IsConfigured)
        {
            throw new InvalidOperationException("Нет API-ключа LLM. Задайте XaI:ApiKey (user-secrets) или CURSOR_API_KEY.");
        }

        var raw = await llm.CompleteAsync(
            """
            Ты — Principal .NET. Язык: технический русский, без лозунгов.
            Дан готовый вопрос. Напиши ТОЛЬКО эталонный ответ. question не выдумывай заново.

            Отвечай ТОЛЬКО JSON без обёртки:
            {"expectedAnswer":"полный эталон Markdown"}

            expectedAnswer — глубина по типу вопроса, не всегда 3:
            Простой вывод/трассировка («Что вернёт код?», «Что выведет Console?»):
            сразу **Что.** — конкретный результат. Затем 1–2 коротких раздела (результат, почему). Таблица не нужна. ```csharp — только крошечный фрагмент, по необходимости.
            Концепция/сравнение («чем отличается», «как работает»):
            **Что.** **Где.** **Когда.** Затем до трёх разделов ## 1.–## 3. Небольшая таблица и/или csharp — по необходимости, не обязательно.
            Не раздувай простой вопрос. Технический русский, без лозунгов. Код только в ```csharp.
            """,
            $"Ниша: {niche.Name}. Вопрос:\n{text}",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException("Cursor CLI не вернул текст ответа.");
        }

        var expected = "";
        var parsed = TryParseExpectedOnly(raw, out expected);
        expected = BankMarkdown.Normalize(expected);
        if (!parsed || !IsBankDepthExpected(expected, text))
        {
            logger.LogWarning(
                "Генерация эталона: LLM не дал нужную глубину (len={Length}, simple={Simple}).",
                expected.Length,
                IsSimpleOutputQuestion(text));
            throw new InvalidOperationException(
                "LLM не вернул эталон нужной глубины для этого вопроса (простой: результат+почему; концепция: Что/Где/Когда, до трёх разделов).");
        }

        return new GeneratedExpectedDto(expected);
    }

    public async Task<BankQuestionDto> SetFavoriteAsync(
        Guid id,
        SetFavoriteRequest request,
        CancellationToken cancellationToken)
    {
        var question = await db.Questions.Include(x => x.Niche)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new InvalidOperationException("Вопрос не найден.");
        question.IsFavorite = request.IsFavorite;
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Банк: избранное {Id} = {Favorite}", question.Id, question.IsFavorite);
        return ToDto(question, question.Niche?.Name ?? question.NicheId);
    }

    public async Task<BankQuestionDto> UpdateBankQuestionAsync(
        Guid id,
        BankQuestionWriteRequest request,
        CancellationToken cancellationToken)
    {
        var text = RequireText(request.Text, "Текст вопроса не может быть пустым.");
        var expected = BankMarkdown.Normalize(
            RequireText(request.ExpectedAnswer, "Эталонный ответ не может быть пустым."));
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
            "Новый вопрос: llmConfigured={Configured} keySource={KeySource} provider={Provider} route={Route} XaI:ApiKey={Xai} CURSOR_API_KEY={Cursor} CURSOR_AGENT_ID={Agent} CURSOR_REPO_URL={Repo} OPENAI_API_KEY={OpenAi} LEARNIT_LLM_API_KEY={LearnIt} alreadyShown={ShownCount}",
            diagnostics.IsConfigured,
            diagnostics.KeySourceName ?? "none",
            diagnostics.ProviderName,
            diagnostics.LlmRoute,
            diagnostics.XaiApiKeyPresent ? "present" : "absent",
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
            catch (LlmCanceledException)
            {
                throw;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Новый вопрос: LLM отменён по таймауту, переход к запасному списку.");
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning("Новый вопрос: Cursor CLI {Message}", ex.Message);
            }
            if (generated is not null && !usedSet.Contains(Normalize(generated.Value.Question)))
            {
                logger.LogInformation("Новый вопрос: использован {Provider}, вопрос уникален.", diagnostics.ProviderName);
                var okNote = diagnostics.CursorApiKeyPresent
                    ? "Вопрос сгенерирован через Cursor Agent CLI."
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
                "Новый вопрос: LLM не вызывался — ключ не задан (проверены XaI:ApiKey, CURSOR_API_KEY, OPENAI_API_KEY, LEARNIT_LLM_API_KEY). Запасной вопрос из банка.");
        }

        var fallback = BuildUniqueFallback(niche.Questions, contextQuestion, usedSet);
        if (fallback is null)
        {
            logger.LogWarning("Новый вопрос: запасные уникальные формулировки закончились.");
            throw new InvalidOperationException("Все запасные «новые вопросы» уже были показаны. Выберите вопрос из списка или очистите банк.");
        }

        var note = llm.IsConfigured
            ? $"{diagnostics.ProviderName} не успел или не дал уникальный вопрос. Показан запасной вопрос."
            : "Ключ API не задан (XaI:ApiKey, CURSOR_API_KEY, OPENAI_API_KEY или LEARNIT_LLM_API_KEY). LLM не вызывался. Показан запасной вопрос в том же контексте.";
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

            question без expectedAnswer НЕДОПУСТИМ. Глубина эталона зависит от вопроса, не всегда 3.

            Простой вывод/трассировка («Что вернёт код?», «Что выведет Console?»):
            сразу **Что.** — конкретный результат (значение, исключение, вывод). Затем 1–2 коротких раздела: результат и почему. Без таблицы. Без лонгрида. ```csharp только если нужен крошечный фрагмент.

            Концепция / сравнение:
            **Что.** **Где.** **Когда.** Затем до трёх разделов ## 1.–## 3. Небольшая таблица и/или ```csharp — по необходимости, не обязательно.

            Весь код только внутри ```csharp. Технический русский, без лозунгов.

            Вопрос — production: CLR/runtime, GC, память, threading, async, EF/SQL, границы сервисов. Можно простой «что вернёт этот фрагмент», если эталон короткий.

            ЗАПРЕЩЕНО:
            - пустой expectedAnswer;
            - junior-словари («что такое class», «перечислите ключевые слова») — кроме честного «что вернёт этот код»;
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
            parsed = (parsed.Question, BankMarkdown.Normalize(parsed.Expected));
            if (IsBankDepthExpected(parsed.Expected, parsed.Question))
            {
                return parsed;
            }

            logger.LogWarning(
                "Новый вопрос: эталон LLM не подошёл по глубине (len={Length}, simple={Simple}), ответ отброшен.",
                parsed.Expected.Length,
                IsSimpleOutputQuestion(parsed.Question));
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
                Ты — экзаменатор Senior/Staff .NET. Глубина эталона зависит от вопроса, не всегда 3.
                Простой «что вернёт код / что выведет»: достаточно верного результата и причины. Не штрафуй за отсутствие таблицы, трёх разделов или Что/Где/Когда.
                Концепция/сравнение: сначала тезис (механизм, место, момент). Без сути механизма — не выше partial.
                Лозунги без терминов CLR/API — incorrect или partial.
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
            logger.LogInformation("Оценка: пропущена — нет XaI:ApiKey / CURSOR_API_KEY / OPENAI_API_KEY. Локальная эвристика.");
        }

        var heuristic = GradeByKeywords(answer, keywords);
        var prefix = llm.IsConfigured
            ? $"{llm.Diagnostics.ProviderName} недоступен, использована локальная эвристика. "
            : "Нет API-ключа (XaI:ApiKey / CURSOR_API_KEY), использована локальная эвристика. ";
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

    internal static bool IsSimpleOutputQuestion(string? question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return false;
        }

        var q = Normalize(question);
        string[] needles =
        [
            "что вернёт",
            "что вернет",
            "что выведет",
            "что напечатает",
            "что выведет код",
            "что вернет код",
            "какой результат",
            "чему равно",
            "результат выполнения",
            "что будет выведено",
            "what does this return",
            "what will this print",
            "output of"
        ];
        return needles.Any(n => q.Contains(n, StringComparison.Ordinal));
    }

    internal static bool IsBankDepthExpected(string expected, string? question = null)
    {
        if (string.IsNullOrWhiteSpace(expected))
        {
            return false;
        }

        var headings = Regex.Matches(expected, @"^##\s+", RegexOptions.Multiline).Count;
        var hasWhat = expected.Contains("**Что.", StringComparison.Ordinal);

        if (IsSimpleOutputQuestion(question))
        {
            if (expected.Length < 60 || headings > 2)
            {
                return false;
            }

            return hasWhat || headings >= 1;
        }

        if (expected.Length < 180)
        {
            return false;
        }

        var hasThesis = hasWhat
            && expected.Contains("**Где.", StringComparison.Ordinal)
            && expected.Contains("**Когда.", StringComparison.Ordinal);
        return hasThesis && headings is >= 1 and <= 3;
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
            ExpectedAnswer = BankMarkdown.Normalize(expected.Trim()),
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
        new(
            question.Id,
            question.NicheId,
            nicheName,
            question.Text,
            question.ExpectedAnswer,
            ShortTitle(question.Text),
            question.IsFavorite);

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
