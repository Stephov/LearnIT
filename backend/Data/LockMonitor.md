# lock, Monitor, SemaphoreSlim, Mutex

**Что.** `Monitor` — взаимное исключение **внутри одного процесса** на объекте-воротах. `lock` — `Monitor.Enter`/`Exit` с `finally`. `SemaphoreSlim` — счётный семафор процесса, `WaitAsync` не держит поток. `Mutex` — объект ядра, может быть именованным между процессами.

**Где.** `lock`/`Monitor`/`SemaphoreSlim` — память процесса. `Mutex` — kernel handle. Секция защищает инвариант данных за тем же `_gate`.

**Когда.** Короткая CPU-секция без `await` — `lock`. Ограничить N async I/O — `SemaphoreSlim`. Два процесса / named lock — `Mutex`. `lock` вокруг `await` не компилируется.

## 1. lock = Monitor

```csharp
lock (_gate) { _count++; }
```

Ворота: `private readonly object _gate = new();`. Запрещено `lock(this)`, `lock(typeof(T))`, `lock("string")`.

## 2. Ограничения

| Сценарий | Почему нельзя |
|---|---|
| `await` внутри | нет across async |
| Другой процесс | монитор процесса |
| Длинный I/O под lock | держит исключение на syscall |

Реентерабелен на том же потоке: повторный `lock(_gate)` себя не дедлочит.

## 3. SemaphoreSlim vs Mutex

`SemaphoreSlim.WaitAsync(ct)` — лимит параллельных await. `Mutex` — cross-process, дороже user/kernel. Для очередей внутри процесса обычно `Channel<T>`, не `Monitor.Wait`.
