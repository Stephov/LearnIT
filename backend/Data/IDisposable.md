# IDisposable и using / await using

**Что.** `IDisposable.Dispose()` — контракт детерминированного освобождения unmanaged / внешних ресурсов (OS handle, файл, сокет, соединение БД), не сбора managed-памяти. `IAsyncDisposable.DisposeAsync()` — тот же контракт без блокировки потока на async-очистке.

**Где.** Ресурс принадлежит объекту-владельцу в процессе CLR; `Dispose` закрывает handle в OS / пуле. GC собирает только память кучи. DI-контейнер вызывает `Dispose` у созданных им scoped/singleton в конце scope / остановки хоста.

**Когда.** Сразу, как только объект больше не нужен: выход из `using` / `await using` (разворачивается в `try/finally`), конец HTTP-scope, `Dispose` владельца. Финализатор (`~T`) выполняется позже, на потоке финализаторов, без гарантии момента — не стратегия для дефицитных ресурсов.

## 1. Семантика using

```csharp
using var stream = File.OpenRead(path);
var n = stream.ReadByte();
```

Эквивалент:

```csharp
var stream = File.OpenRead(path);
try { var n = stream.ReadByte(); }
finally { stream.Dispose(); }
```

`await using` вызывает `DisposeAsync` в `finally` (через `IAsyncDisposable`).

## 2. GC vs Dispose

| Механизм | Объект воздействия | Момент |
|---|---|---|
| GC | managed heap | недетерминирован |
| `Dispose` / `using` | handle / соединение | сразу, в `finally` |
| финализатор | тот же объект, отложенно | очередь финализации |

```csharp
sealed class Connection : IDisposable
{
    private bool _disposed;
    private readonly SqlConnection _inner = new("…");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _inner.Dispose();
        GC.SuppressFinalize(this);
    }
}
```

`Dispose` идемпотентен: второй вызов — no-op.

## 3. Владение

Владеете ресурсом — вызываете `Dispose`. Получили чужой `Stream` «посмотреть» — не закрываете.

В DI:

| Lifetime | Кто вызывает Dispose |
|---|---|
| Transient / Scoped, созданы контейнером | контейнер в конце scope |
| Singleton | остановка хоста |
| `new` в вашем коде | ваш `using` |

Не регистрируйте в контейнере объект, которым владеет другой код: получите двойной `Dispose`.

## 4. Ошибки

**После Dispose.** `ObjectDisposedException` на I/O. Флаг `_disposed` + обнуление полей.

**HttpClient.** `using var client = new HttpClient()` в цикле исчерпывает исходящие порты (TIME_WAIT). Нужен `IHttpClientFactory` или долгоживущий клиент с `PooledConnectionLifetime`.

**Sync-over-async в Dispose.** `.GetAwaiter().GetResult()` на `DisposeAsync` блокирует worker. Если очистка async — публикуйте `IAsyncDisposable`, не синхронный `Dispose`, который ждёт.

```csharp
await using var conn = new SqlConnection(cs);
await conn.OpenAsync(ct);
```

## 5. IAsyncDisposable

```csharp
sealed class Pipe : IAsyncDisposable
{
    private Stream? _stream = new MemoryStream();

    public async ValueTask DisposeAsync()
    {
        if (_stream is null) return;
        await _stream.DisposeAsync();
        _stream = null;
    }
}
```

Не держать `Monitor`/`lock` через `await` внутри `DisposeAsync`.

## 6. Инварианты

1. `IDisposable` закрывает внешний ресурс, не «память».
2. `using` = `try/finally` + `Dispose`.
3. Финализатор не заменяет `Dispose` для сокетов и файлов.
4. `Dispose` идемпотентен.
5. Контейнер диспозит только то, что создал.

```csharp
var fs = File.OpenWrite(path);
fs.Write(buffer); // утечка handle при исключении

await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
await fs.WriteAsync(buffer, ct);
```
