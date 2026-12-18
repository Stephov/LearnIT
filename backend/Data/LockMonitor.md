# lock, Monitor, SemaphoreSlim, Mutex

**Что.** `Monitor` — взаимное исключение внутри **одного** процесса CLR на объекте-воротах. `lock` — синтаксис `Monitor.Enter`/`Exit` с `finally`. `SemaphoreSlim` — счётный семафор в процессе; `WaitAsync` не блокирует поток на ожидании. `Mutex` — объект ядра OS, может быть именованным и разделяться **процессами**.

**Где.** `lock`/`Monitor`/`SemaphoreSlim` — память процесса. `Mutex` — kernel handle (переход user/kernel). Критическая секция защищает инвариант данных, на которые указывает тот же `_gate`.

**Когда.** In-process короткая CPU-секция без `await` — `lock`. Ограничить N одновременных async I/O — `SemaphoreSlim`. Два exe на машине / named lock — `Mutex`. `lock` вокруг `await` не компилируется: монитор нельзя удерживать через state machine.

## 1. lock = Monitor

```csharp
lock (_gate)
{
    _count++;
}
```

```csharp
bool taken = false;
try
{
    Monitor.Enter(_gate, ref taken);
    _count++;
}
finally
{
    if (taken) Monitor.Exit(_gate);
}
```

Ворота: `private readonly object _gate = new();`. Запрещено: `lock(this)`, `lock(typeof(T))`, `lock("string")` — чужой код может взять тот же объект.

`Monitor.Wait`/`Pulse`/`PulseAll` — условие на том же объекте. Для очередей обычно `Channel<T>`.

## 2. Ограничения lock

| Сценарий | Почему нельзя |
|---|---|
| `await` внутри | нет across async |
| Другой процесс | монитор процесса |
| Длинный I/O под lock | держит взаимное исключение на syscall |

`lock` реентерабелен **на том же потоке**: повторный `lock(_gate)` не дедлочит себя, но легко запутывает инвариант.

## 3. SemaphoreSlim

```csharp
private readonly SemaphoreSlim _pool = new(4, 4);

async Task Handle(CancellationToken ct)
{
    await _pool.WaitAsync(ct);
    try { await CallDownstream(ct); }
    finally { _pool.Release(); }
}
```

| | `lock` / Monitor | `SemaphoreSlim(1,1)` |
|---|---|---|
| `WaitAsync` | нет | да |
| Реентерабельность | да, тот же поток | нет: повторный Wait на том же потоке — self-deadlock |
| Межпроцессно | нет | нет |

## 4. Mutex

```csharp
using var mutex = new Mutex(false, @"Global\LearnIT.Job");
if (!mutex.WaitOne(TimeSpan.FromSeconds(1)))
    return;
try { RunOnce(); }
finally { mutex.ReleaseMutex(); }
```

Именованный Mutex — один экземпляр job на машину. `AbandonedMutexException`: процесс умер, держа замок. Для in-process Mutex дороже `lock`.

## 5. Смежные примитивы

| Примитив | Назначение |
|---|---|
| `ReaderWriterLockSlim` | много читателей, редкая запись |
| `Channel<T>` | producer/consumer, backpressure |
| `Interlocked` | атомарный счётчик без монитора |
| `SpinLock` | крошечная CPU-секция, не I/O |
| `Semaphore` (не Slim) | kernel, может быть named |

Порядок взятия нескольких lock фиксирован; HTTP/диск не вызывать под монитором.

## 6. Инварианты

1. `lock` = in-process Monitor, без `await`.
2. Приватный объект-ворота.
3. Async-лимит N: `SemaphoreSlim.WaitAsync`.
4. Межпроцессно: named Mutex.
5. Короткая секция; I/O снаружи.

```csharp
lock (_gate) { File.WriteAllText(path, payload); }

string snapshot;
lock (_gate) snapshot = _payload;
await File.WriteAllTextAsync(path, snapshot, ct);
```
