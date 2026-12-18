# Task vs ValueTask

**Что.** `Task`/`Task<T>` — ссылочный awaitable (класс). `ValueTask`/`ValueTask<T>` — awaitable-структура: либо уже готовое значение, либо обёртка над `Task`, либо `IValueTaskSource`. Цель ValueTask — не выделять объект `Task`, когда результат синхронно completed.

**Где.** `Task` — объект кучи (исключения: кэш `Task.CompletedTask`, часть `FromResult` для мелких значений). `ValueTask` при синхронном результате живёт в кадре стека вызывающего. `IValueTaskSource` (Kestrel, pipes) пулит состояние в куче и **переиспользует** слот после consume.

**Когда.** `Task` — публичный API сервисов, код без профиля аллокаций, любой путь, где awaitable могут await/сохранить дважды. `ValueTask` — измеренный hot path (кэш hit, `PipeReader.ReadAsync`), где >доля вызовов completed синхронно и аллокация `Task` видна в Gen0.

## 1. Сравнение

| | `Task` / `Task<T>` | `ValueTask` / `ValueTask<T>` |
|---|---|---|
| Тип | class | struct |
| Аллокация при sync-complete | часто объект | нет |
| Повторный await | определён | запрещён |
| `.AsTask()` | уже Task | копирует; исходный ValueTask дальше не использовать |

```csharp
ValueTask<int> FromCache(int id)
    => _map.TryGetValue(id, out var n)
        ? new ValueTask<int>(n)
        : new ValueTask<int>(LoadAsync(id));
```

## 2. Контракт ValueTask

1. Consume ровно один раз (`await` или `.AsTask()` или `.Result` до завершения — одно из).
2. Не await дважды.
3. Не `GetAwaiter().GetResult()` параллельно с await.
4. После `AsTask()` исходный `ValueTask` не трогать.
5. Не складывать незавершённые `ValueTask` в список «на потом», если источник pooled.

```csharp
ValueTask<int> vt = ReadAsync();
var a = await vt;
// await vt; // не определено, на IValueTaskSource может вернуть чужой слот
```

Повтор: `var t = vt.AsTask(); await t; await t;`.

## 3. Когда не нужен ValueTask

MVC/minimal API раз на запрос, прикладной CRUD, `Task.WhenAll` без дисциплины consume. Публичный метод домена: `Task`.

## 4. Пример кэша

```csharp
sealed class Cache
{
    private readonly Dictionary<string, byte[]> _map = new();

    public ValueTask<byte[]> GetAsync(string key, CancellationToken ct)
    {
        if (_map.TryGetValue(key, out var bytes))
            return new ValueTask<byte[]>(bytes);
        return new ValueTask<byte[]>(LoadCoreAsync(key, ct));
    }

    private async Task<byte[]> LoadCoreAsync(string key, CancellationToken ct)
    {
        var data = await File.ReadAllBytesAsync(key, ct);
        _map[key] = data;
        return data;
    }
}
```

## 5. IValueTaskSource

Пул слотов: `GetResult` + `Reset` после consume. Await после reset — чужие данные. Это уровень библиотек I/O, не прикладного сервиса.

`Task.CompletedTask` — синглтон. На кэш `Task<int>` мелких значений не опирайтесь в контракте API.

## 6. Инварианты

1. `Task` — безопасный дефолт.
2. `ValueTask` — один consume.
3. Вводить после профиля аллокаций, не заранее.
4. Публичный сервисный API: `Task`.

```csharp
public ValueTask<User> GetUser(Guid id) => new(LoadUserAsync(id));

public Task<User> GetUser(Guid id, CancellationToken ct) => LoadUserAsync(id, ct);
```
