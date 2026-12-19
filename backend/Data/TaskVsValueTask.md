# Task vs ValueTask

**Что.** `Task`/`Task<T>` — ссылочный awaitable (класс). `ValueTask`/`ValueTask<T>` — структура: готовое значение, обёртка над `Task` или `IValueTaskSource`. Цель ValueTask — не выделять `Task`, когда результат уже completed.

**Где.** `Task` — объект кучи (исключения: кэш `CompletedTask`, часть `FromResult`). `ValueTask` при sync-complete живёт в кадре стека. `IValueTaskSource` (Kestrel, pipes) пулит состояние и **переиспользует** слот после consume.

**Когда.** `Task` — публичный API, любой путь с повторным await. `ValueTask` — измеренный hot path (кэш hit, `PipeReader.ReadAsync`), где доля sync-complete видна в Gen0.

## 1. Сравнение

| | `Task` | `ValueTask` |
|---|---|---|
| Тип | class | struct |
| Аллокация при sync-complete | часто объект | нет |
| Повторный await | определён | запрещён |

```csharp
ValueTask<int> FromCache(int id)
    => _map.TryGetValue(id, out var n)
        ? new ValueTask<int>(n)
        : new ValueTask<int>(LoadAsync(id));
```

## 2. Контракт ValueTask

Consume ровно один раз (`await` или `.AsTask()`). Не await дважды. После `AsTask()` исходный `ValueTask` не трогать. Не копить незавершённые pooled-слоты.

## 3. Правило

Публичный API — чаще `Task`. `ValueTask` — после профиля. Нарушение контракта на `IValueTaskSource` даёт чужой слот, не «просто лишнюю аллокацию».
