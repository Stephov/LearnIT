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
        var linqAnswer = LoadLinqAnswer(contentRoot);

        if (!await db.Questions.AnyAsync(cancellationToken))
        {
            var csharp = new Niche { Id = "csharp", Name = "C#" };
            csharp.Questions = Bank(linqAnswer).Select(item => Q(csharp, item)).ToList();
            db.Niches.Add(csharp);
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        foreach (var item in Bank(linqAnswer))
        {
            var existing = await db.Questions.FirstOrDefaultAsync(x => x.Text == item.Text, cancellationToken);
            if (existing is null)
            {
                continue;
            }

            var forceLinq = item.Text == LinqDeferredQuestion;
            if (forceLinq || string.IsNullOrWhiteSpace(existing.ExpectedAnswer) || existing.Keywords != item.Keywords)
            {
                existing.ExpectedAnswer = item.Expected;
                existing.Keywords = item.Keywords;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static string LoadLinqAnswer(string contentRoot)
    {
        foreach (var path in new[]
                 {
                     Path.Combine(contentRoot, "Data", "LinqDeferredAnswer.md"),
                     Path.Combine(AppContext.BaseDirectory, "Data", "LinqDeferredAnswer.md")
                 })
        {
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }

        return "Большинство LINQ-операторов отложены: выполнение начинается при перечислении (`foreach`, `ToList`, `Count`).";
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

    private static (string Text, string Keywords, string Expected)[] Bank(string linqAnswer) =>
    [
        (
            "Чем в C# отличается class от struct? Когда уместно выбирать структуру?",
            "class,struct,value type,reference,стек,куча,копирование",
            "class — ссылочный тип (в куче, копируется ссылка). struct — тип значения (копируется само значение; мелкие неизменяемые данные без наследования). Структуру выбирают для небольших иммутабельных моделей, иначе легко получить лишние копии и неожиданное поведение."
        ),
        (
            "Что такое IDisposable и зачем нужен using (или await using)?",
            "idisposable,using,dispose,finally,ресурс,неуправляем",
            "IDisposable помечает объект с детерминированным освобождением ресурсов (файлы, соединения). using вызывает Dispose в finally даже при исключении. await using — то же для IAsyncDisposable. Финализатор не замена: он позже и ненадёжен для дефицитных ресурсов."
        ),
        (
            "В чём разница между IEnumerable и IQueryable? Как это влияет на LINQ к базе данных?",
            "ienumerable,iqueryable,linq,sql,отложенн,expression",
            "IEnumerable выполняется в памяти делегатами. IQueryable хранит дерево выражений и может транслироваться в SQL. Если вызвать IEnumerable слишком рано, фильтрация уйдёт на клиент (лишняя выборка). Фильтры, проекции и сортировку лучше оставлять на IQueryable до материализации."
        ),
        (
            "Как работает async/await? Что происходит с потоком, пока ожидается Task?",
            "async,await,task,поток,state machine,continuation",
            "async/await строит машину состояний: при await незавершённого Task метод возвращает управление, поток не блокируется. Продолжение планируется после завершения (часто через контекст синхронизации). I/O не занимает поток на время ожидания; .Result/Wait могут дать deadlock."
        ),
        (
            "Что такое boxing и unboxing? Почему это может быть дорого?",
            "boxing,unboxing,object,куча,value type,аллокац",
            "Boxing кладёт значение в объект в куче; unboxing извлекает его обратно с проверкой типа. Это аллокации и нагрузка на GC, особенно в циклах и нетипизированных коллекциях. Дженерики и Span помогают избегать boxing."
        ),
        (
            "Чем Task отличается от ValueTask? Когда ValueTask оправдан?",
            "task,valuetask,кэш,hot path,ienvaluetasksource,повторн",
            "Task — ссылочный тип, удобен и безопасен для повторного await. ValueTask — структура, чтобы не аллоцировать Task на горячем пути, когда результат часто уже готов. ValueTask нельзя await дважды и нельзя игнорировать без осторожности; без профилирования лучше Task."
        ),
        (
            "Что означает принцип единственной ответственности (SRP) из SOLID? Приведите пример нарушения в C#.",
            "solid,srp,ответственност,класс,причина изменения",
            "SRP: у модуля должна быть одна причина для изменения. Нарушение — класс OrderService, который и считает скидку, и пишет в БД, и шлёт email, и рисует HTML. Лучше разделить расчёт, сохранение и уведомления."
        ),
        (
            "Как устроена сборка мусора в .NET: поколения, Large Object Heap, финализация?",
            "gc,поколени,loh,финализатор,gen0,gen2",
            "Объекты живут в поколениях 0/1/2: молодые собирают чаще. Крупные объекты (обычно ≥85 КБ) попадают в LOH и собираются реже. Финализатор откладывает освобождение на очередь финализации — лучше IDisposable, чем полагаться на финализатор."
        ),
        (
            "В чём разница между ref, out и in? Чем ref struct отличается от обычной структуры?",
            "ref,out,in,ref struct,stackalloc,span",
            "ref — аргумент передаётся по ссылке и должен быть инициализирован. out — только для записи, обязан быть присвоен в методе. in — по ссылке только для чтения. ref struct (Span) живёт на стеке, её нельзя класть в кучу, в массивы обычных struct и в асинхронные стейт-машины."
        ),
        (
            "Что такое делегаты и события? Как с ними связаны Action, Func и EventHandler?",
            "делегат,событи,action,func,eventhandler,multicast",
            "Делегат — типизированная ссылка на метод (часто multicast). Action/Func — готовые делегаты без/с результатом. Событие — обёртка над делегатом: снаружи только подписка, вызвать может только владелец. EventHandler — стандартная пара (sender, EventArgs)."
        ),
        (
            "Чем lock отличается от Monitor? Когда лучше SemaphoreSlim, а когда Mutex?",
            "lock,monitor,semaphoreslim,mutex,синхронизац,deadlock",
            "lock — синтаксис вокруг Monitor.Enter/Exit на одном процессе. Monitor даёт Pulse/Wait. SemaphoreSlim ограничивает N одновременных входов и умеет async. Mutex — именованная блокировка между процессами, она дороже. Не блокировать поток с lock вокруг await."
        ),
        (
            LinqDeferredQuestion,
            "linq,deferred,отложенн,foreach,tolist,enumeration",
            linqAnswer
        )
    ];
}
