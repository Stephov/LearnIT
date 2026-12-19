# IEnumerable vs IQueryable

**Что.** `IEnumerable<T>` — последовательность: LINQ — делегаты/`Func`, исполняемые в CLR. `IQueryable<T>` — запрос: LINQ — дерево `Expression`; провайдер (EF Core) может транслировать его в SQL.

**Где.** `IEnumerable` — итерация в памяти процесса. `IQueryable` — дерево в процессе, исполнение у провайдера (сервер БД), пока его не оборвали `AsEnumerable` / ранний `ToList`.

**Когда.** Старт — enumeration / материализация: `foreach`, `ToListAsync`, `Count`, `Any`, `First`. До этого `IQueryable` SQL не шлёт. `ToList()` **до** фильтров переносит остаток LINQ на клиент.

## 1. Представление

```csharp
IEnumerable<User> mem = users.Where(u => u.IsActive); // Func
IQueryable<User> db = ctx.Users.Where(u => u.IsActive); // Expression
```

| | `IEnumerable<T>` | `IQueryable<T>` |
|---|---|---|
| Узел LINQ | делегат | `Expression` |
| Исполнитель | CLR | провайдер |
| Старт | enumeration | enumeration / `ToListAsync` |

## 2. Клиентская фильтрация

Метод CLR, которого нет у провайдера, либо падает при трансляции, либо после `AsEnumerable`/`ToList` бежит по полной выборке.

## 3. Практика EF

Фильтры, сортировка, `Skip`/`Take` и проекция `Select` — до материализации. `AsNoTracking()` на read-only. Произвольный `IsNice(u)` в `Where` по `IQueryable` — не SQL.
