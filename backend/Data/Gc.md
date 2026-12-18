# Сборка мусора в .NET

**Что.** Трассирующий поколенческий GC: объекты без корней (стек, регистры, статика, `GCHandle`, финализационная очередь) считаются мёртвыми. Поколения: Gen0 (молодые), Gen1 (промежуточные), Gen2 (долгожители). LOH — large object heap для больших массивов; POH — pinned object heap (.NET 5+) для pinned объектов.

**Где.** Managed heaps процесса: ephemeral + Gen2; при Server GC — отдельная куча на логический CPU. Финализаторы исполняются на dedicated finalizer thread, не на потоке, вызвавшем `new`.

**Когда.** Gen0 — часто, при исчерпании бюджета молодых аллокаций. Gen2 / LOH — реже, обход большой кучи, длиннее pause. Финализатор — после того как объект стал недостижим, не в момент выхода из scope. `Dispose` — явно, сразу; GC память, не OS handle.

## 1. Поколения

| Поколение | Содержимое | Частота сбора |
|---|---|---|
| Gen0 | короткоживущие | высокая |
| Gen1 | выжили один сбор | средняя |
| Gen2 | кэши, статика, долгожители | низкая, дорого |

Выживший объект повышается. `GC.GetGCMemoryInfo()` даёт `HeapSizeBytes`, `PauseDurations`.

## 2. Workstation vs Server

| | Workstation | Server |
|---|---|---|
| Куча | одна | на логический CPU |
| Throughput | ниже | выше |
| 1 vCPU контейнер | часто короче pause | может удлинить pause |

Флаги: `DOTNET_gcServer`, `GCHeapCount`. Не включать Server GC «по умолчанию» на 1 CPU без замера p99.

## 3. LOH и POH

Порог LOH — обычно **≥ 85 000 байт** (массив). Сбор вместе с Gen2; исторически слабая компакция → фрагментация. POH выносит pinned из LOH.

```csharp
var huge = new byte[85_000]; // кандидат в LOH
```

`ArrayPool<byte>.Shared` вместо `new byte[1<<20]` на каждый запрос. Не держать `GCHandle.Alloc(..., Pinned)` дольше I/O.

## 4. Финализация vs Dispose

`~T()` ставит объект в очередь финализации: он живёт минимум ещё один цикл, занимает finalizer thread.

| | `Dispose` | Финализатор |
|---|---|---|
| Момент | вызов в `finally` | не специфицирован |
| Поток | вызывающий | finalizer |
| Сокет/файл | да | нет как стратегия |

`SafeHandle` + `IDisposable`, `GC.SuppressFinalize(this)` после `Dispose`.

## 5. Наблюдаемость

Не вызывать `GC.Collect()` периодически в проде.

Метрики: `dotnet-counters` — `gc-heap-size`, `gen-0/1/2-collections`, `time-in-gc`, alloc/RPS, pinned handles, LOH size.

```csharp
var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
try { await stream.ReadAsync(buffer.AsMemory(0, 64 * 1024), ct); }
finally { ArrayPool<byte>.Shared.Return(buffer); }
```

## 6. Инварианты

1. Gen0 часто, Gen2 дорого.
2. ≥ ~85 КБ → LOH.
3. Pinned → POH / пул буферов, не вечный pin в LOH.
4. Финализатор не закрывает соединения вовремя.
5. Сначала alloc rate и pauses, потом `GCLatencyMode`.

```csharp
~FileHolder() { _fs.Dispose(); } // поздно и на чужом потоке

sealed class FileHolder : IDisposable
{
    private readonly FileStream _fs = File.OpenRead(path);
    public void Dispose() => _fs.Dispose();
}
```
