# IDisposable и using / await using

**Что.** `IDisposable.Dispose()` — детерминированное освобождение unmanaged / внешних ресурсов (handle, файл, сокет, соединение), не сбор managed-памяти. `IAsyncDisposable.DisposeAsync()` — тот же контракт без блокировки потока.

**Где.** Ресурс принадлежит владельцу в процессе CLR; `Dispose` закрывает handle в OS / пуле. GC собирает только кучу. DI вызывает `Dispose` у созданных им scoped/singleton в конце scope / остановки хоста.

**Когда.** Сразу, как объект больше не нужен: выход из `using` / `await using` (`try/finally`), конец HTTP-scope. Финализатор (`~T`) — позже, на потоке финализаторов, без гарантии момента.

## 1. using

```csharp
using var stream = File.OpenRead(path);
var n = stream.ReadByte();
```

Эквивалент: `try` / `finally { stream.Dispose(); }`. `await using` вызывает `DisposeAsync`.

## 2. GC vs Dispose

| Механизм | Объект | Момент |
|---|---|---|
| GC | managed heap | недетерминирован |
| `Dispose` / `using` | handle / соединение | `finally` |
| финализатор | тот же объект | очередь финализации |

## 3. Контракт

Идемпотентный `Dispose`, `GC.SuppressFinalize(this)` после явного вызова, не бросать из `Dispose`. Не полагаться на финализатор для сокета/файла. `SafeHandle` — стандартный путь для OS handle.
