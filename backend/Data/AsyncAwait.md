# async/await

**Что.** `async` метод компилируется в state machine. `await` на незавершённом awaitable сохраняет состояние, возвращает незавершённый `Task`/`ValueTask` и регистрирует continuation. Это не новый поток и не `Thread.Sleep`.

**Где.** State machine — в сборке вызывающего. I/O (`HttpClient`, сокет, EF) ждёт в OS/IOCP; worker **не занят**. Код до/после await идёт на потоке continuation (часто пул; в ASP.NET Core нет `SynchronizationContext` по умолчанию). `ExecutionContext` / `AsyncLocal` протекают через await.

**Когда.** Completed awaitable — continuation сразу. Incomplete — после завершения задачи. `.Result` / `.Wait()` / `GetAwaiter().GetResult()` блокируют **текущий** поток.

## 1. State machine

```csharp
async Task<string> LoadAsync(HttpClient http, CancellationToken ct)
{
    var bytes = await http.GetByteArrayAsync(url, ct);
    return Encoding.UTF8.GetString(bytes);
}
```

Пока сокет ждёт, метод уже вернул `Task`; поток свободен.

## 2. Поток во время ожидания

| Операция | Поток |
|---|---|
| `await` I/O | не удерживается |
| `Thread.Sleep` / `.Result` | worker заблокирован |
| CPU без `Task.Run` | тот же поток считает |

## 3. Deadlock и starvation

Classic ASP.NET / UI: SyncContext + `.Result` → deadlock. ASP.NET Core: контекста нет; остаётся **thread-pool starvation**, если все workers в `.Result` / sync I/O. `ConfigureAwait(false)` не отключает `AsyncLocal`.
