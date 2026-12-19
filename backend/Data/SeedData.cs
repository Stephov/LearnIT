using LearnIT.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace LearnIT.Api.Data;

public static class SeedData
{
    public const string LinqDeferredQuestion =
        "Что такое отложенное выполнение LINQ (deferred execution)? Когда запрос выполняется фактически?";

    public static async Task EnsureSeededAsync(
        AppDbContext db,
        string contentRoot,
        CancellationToken cancellationToken = default)
    {
        var bank = Bank(contentRoot);

        if (!await db.Niches.AnyAsync(x => x.Id == "csharp", cancellationToken))
        {
            var csharp = new Niche { Id = "csharp", Name = "C#" };
            csharp.Questions = bank.Select(item => Q(csharp, item)).ToList();
            db.Niches.Add(csharp);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var byText = bank.ToDictionary(x => x.Text, StringComparer.Ordinal);
        foreach (var item in bank)
        {
            var existing = await db.Questions.FirstOrDefaultAsync(x => x.Text == item.Text, cancellationToken);
            if (existing is null)
            {
                db.Questions.Add(new Question
                {
                    Id = Guid.NewGuid(),
                    NicheId = "csharp",
                    Text = item.Text,
                    Keywords = item.Keywords,
                    ExpectedAnswer = item.Expected
                });
            }
            else
            {
                existing.ExpectedAnswer = item.Expected;
                existing.Keywords = item.Keywords;
            }
        }

        var extras = await db.Questions.Where(x => x.NicheId == "csharp").ToListAsync(cancellationToken);
        foreach (var extra in extras)
        {
            if (byText.ContainsKey(extra.Text))
            {
                continue;
            }

            extra.ExpectedAnswer = BankMarkdown.Normalize(extra.ExpectedAnswer);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static Question Q(Niche niche, (string Text, string Keywords, string Expected) item) =>
        new()
        {
            Id = Guid.NewGuid(),
            NicheId = niche.Id,
            Niche = niche,
            Text = item.Text,
            Keywords = item.Keywords,
            ExpectedAnswer = item.Expected
        };

    private static (string Text, string Keywords, string Expected)[] Bank(string contentRoot) =>
        Spec.Select(item => (item.Text, item.Keywords, LoadAnswer(contentRoot, item.File))).ToArray();

    private static readonly (string Text, string Keywords, string File)[] Spec =
    [
        (
            "Чем в C# отличается class от struct? Когда уместно выбирать структуру?",
            "class,struct,value type,reference,стек,куча,копирование",
            "ClassVsStruct.md"
        ),
        (
            "Что такое IDisposable и зачем нужен using (или await using)?",
            "idisposable,using,dispose,finally,ресурс,неуправляем",
            "IDisposable.md"
        ),
        (
            "В чём разница между IEnumerable и IQueryable? Как это влияет на LINQ к базе данных?",
            "ienumerable,iqueryable,linq,sql,отложенн,expression",
            "IEnumerableVsIQueryable.md"
        ),
        (
            "Как работает async/await? Что происходит с потоком, пока ожидается Task?",
            "async,await,task,поток,state machine,continuation",
            "AsyncAwait.md"
        ),
        (
            "Что такое boxing и unboxing? Почему это может быть дорого?",
            "boxing,unboxing,object,куча,value type,аллокац",
            "Boxing.md"
        ),
        (
            "Чем Task отличается от ValueTask? Когда ValueTask оправдан?",
            "task,valuetask,кэш,hot path,ienvaluetasksource,повторн",
            "TaskVsValueTask.md"
        ),
        (
            "Что означает принцип единственной ответственности (SRP) из SOLID? Приведите пример нарушения в C#.",
            "solid,srp,ответственност,класс,причина изменения",
            "Srp.md"
        ),
        (
            "Как устроена сборка мусора в .NET: поколения, Large Object Heap, финализация?",
            "gc,поколени,loh,финализатор,gen0,gen2",
            "Gc.md"
        ),
        (
            "В чём разница между ref, out и in? Чем ref struct отличается от обычной структуры?",
            "ref,out,in,ref struct,stackalloc,span",
            "RefOutIn.md"
        ),
        (
            "Что такое делегаты и события? Как с ними связаны Action, Func и EventHandler?",
            "делегат,событи,action,func,eventhandler,multicast",
            "DelegatesEvents.md"
        ),
        (
            "Чем lock отличается от Monitor? Когда лучше SemaphoreSlim, а когда Mutex?",
            "lock,monitor,semaphoreslim,mutex,синхронизац,deadlock",
            "LockMonitor.md"
        ),
        (
            LinqDeferredQuestion,
            "linq,deferred,отложенн,foreach,tolist,enumeration",
            "LinqDeferredAnswer.md"
        )
    ];

    private static string LoadAnswer(string contentRoot, string fileName)
    {
        foreach (var path in new[]
                 {
                     Path.Combine(contentRoot, "Data", fileName),
                     Path.Combine(AppContext.BaseDirectory, "Data", fileName)
                 })
        {
            if (File.Exists(path))
            {
                return BankMarkdown.Normalize(File.ReadAllText(path));
            }
        }

        return $"Эталон `{fileName}` не найден рядом с API. Проверьте CopyToOutputDirectory.";
    }
}
