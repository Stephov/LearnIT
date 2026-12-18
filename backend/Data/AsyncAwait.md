# async/await

**Что.** `async` метод компилируется в state machine (`IAsyncStateMachine`). `await` на незавершённом awaitable сохраняет состояние, возвращает незавершённый `Task`/`ValueTask` вызывающему и регистрирует continuation. Это не создание потока и не `Thread.Sleep`.

**Где.** State machine — структура/класс в сборке вызывающего метода. I/O (`HttpClient`, сокет, EF) регистрируется в OS / IOCP; worker thread pool **не занят** на время ожидания. CPU-код до/после await выполняется на потоке, который взял continuation (часто пул; в ASP.NET Core нет `SynchronizationContext` по умолчанию). `ExecutionContext` / `AsyncLocal` протекают через await, если не `SuppressFlow`.

**Когда.** На `await` completed awaitable continuation идёт сразу (часто синхронно). На incomplete — после завершения задачи, через планировщик. `.Result` / `.Wait()` / `GetAwaiter().GetResult()` блокируют **текущий** поток до конца задачи.

## 1. State machine

```csharp
async Task<string> LoadAsync(HttpClient http, CancellationToken ct)
{
    var bytes = await http.GetByteArrayAsync(url, ct);
    return Encoding.UTF8.GetString(bytes);
}
```

Пока сокет ждёт, метод уже вернул `Task`; поток свободен для другого запроса.

## 2. Поток во время ожидания

| Операция | Поток |
|---|---|
| `await` I/O | не удерживается на время сети |
| `await Task.Delay` | таймер |
| `Thread.Sleep` / `.Wait()` / `.Result` | worker заблокирован |
| CPU без `Task.Run` | тот же поток считает |

```csharp
var json = http.GetStringAsync(url).Result;      // блокировка
var json = await http.GetStringAsync(url, ct);   // нет
```

В classic ASP.NET / UI `SynchronizationContext` + `.Result` даёт deadlock: continuation не может вернуться на занятый контекст. В ASP.NET Core контекста нет; остаётся **thread-pool starvation**: все workers в `.Result` / sync I/O, IOCP-колбэкам некому выполниться.

## 3. ConfigureAwait и контекст

`ConfigureAwait(false)`: не захватывать `SynchronizationContext` / `TaskScheduler`. В библиотеках без UI — норма. `AsyncLocal` это не отключает.

## 4. Нарушения контракта

**async void** — исключение не наблюдается вызывающим; допустимо только для event handler.

**Забытый await** — `Task` уходит в fire-and-forget; отказ и порядок не контролируются.

**CPU в Kestrel-потоке** — тяжёлый разбор без лимита держит worker; вынос в bounded `Channel` / отдельный пул.

```csharp
_ = SaveAsync(entity);
```

## 5. Отмена

Токен должен доходить до I/O API.

```csharp
using var cts = CancellationTokenSource.CreateLinkedTokenSource(httpContext.RequestAborted);
cts.CancelAfter(TimeSpan.FromSeconds(5));
using var resp = await http.SendAsync(req, cts.Token);
```

`Task.WhenAll` сам не отменяет соседей при первой ошибке: нужен общий CTS.

## 6. Инварианты

1. `await` I/O не занимает worker на ожидании.
2. `.Result`/`.Wait()` занимают worker; в Core это starvation, не обязательно deadlock.
3. `async void` вне событий — дефект.
4. `CancellationToken` на границе запроса обязателен.
5. Не `lock` вокруг `await`.

```csharp
public string Get() => _db.Users.FirstAsync().Result.Name;

public async Task<string> Get(CancellationToken ct)
    => (await _db.Users.AsNoTracking().FirstAsync(ct)).Name;
```
