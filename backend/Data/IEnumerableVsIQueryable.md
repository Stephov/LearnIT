# IEnumerable vs IQueryable

**Что.** `IEnumerable<T>` — последовательность, чьи операторы LINQ — делегаты/`Func`, исполняемые в CLR. `IQueryable<T>` — запрос, чьи операторы — дерево `Expression`; провайдер (EF Core, LINQ to SQL) может транслировать дерево в SQL (или иной backend).

**Где.** `IEnumerable`: итерация в памяти процесса над уже загруженными объектами. `IQueryable`: дерево хранится в процессе, исполнение — у провайдера (сервер БД), пока его не оборвали `AsEnumerable`/`ToList`.

**Когда.** Enumeration / материализация: `foreach`, `ToListAsync`, `Count`, `Any`, `First`. До этого `IQueryable` SQL не отправляет. Вызов `ToList()` **до** фильтров переносит оставшийся LINQ на клиент.

## 1. Представление

```csharp
IEnumerable<User> mem = usersInMemory.Where(u => u.IsActive); // Func
IQueryable<User> db = ctx.Users.Where(u => u.IsActive);       // Expression
```

| | `IEnumerable<T>` | `IQueryable<T>` |
|---|---|---|
| Узел LINQ | делегат | `Expression` |
| Исполнитель | CLR | провайдер |
| Старт | enumeration | enumeration / `ToListAsync` |

## 2. Трансляция и клиентская фильтрация

Метод CLR, которого нет у провайдера, либо падает при трансляции, либо (после `AsEnumerable` / раннего `ToList`) выполняется на клиенте по полной выборке.

```csharp
bool IsNice(User u) => u.Name.StartsWith("A") && HeavyScore(u) > 10;
var bad = ctx.Users.Where(u => IsNice(u)).ToList(); // не SQL-функция
```

В дереве `IQueryable` допустимы свойства колонок, константы, `EF.Functions`.

```csharp
var page = await ctx.Users
    .AsNoTracking()
    .Where(u => u.IsActive && u.Name.StartsWith("A"))
    .OrderBy(u => u.Name)
    .Skip(20).Take(10)
    .Select(u => new UserListItem(u.Id, u.Name))
    .ToListAsync(ct);
```

Один SQL: `WHERE`, `ORDER BY`, `OFFSET`/`FETCH`, проекция колонок.

## 3. Обрыв IQueryable

| Вызов | Эффект |
|---|---|
| `ToList` / `ToArray` / `Count` / `Any` / `First` | SQL + материализация |
| `AsEnumerable()` | дальше только CLR |
| `AsQueryable()` на `List<T>` | по-прежнему память |
| `foreach` по `DbSet` | неявный SQL |

```csharp
ctx.Orders.ToList().Where(o => o.Total > 100);     // вся таблица
ctx.Orders.Where(o => o.Total > 100).ToList();     // фильтр в SQL
```

## 4. N+1 и tracking

```csharp
var orders = await ctx.Orders.ToListAsync(ct);
foreach (var o in orders)
    await ctx.OrderItems.Where(i => i.OrderId == o.Id).ToListAsync(ct);
```

N+1 round-trip. Замена: `Include`, проекция, явно выбранный split query.

`AsNoTracking()` на read-only: change tracker не держит снимки.

Повторный enumeration того же `IQueryable` = повторный SQL (deferred execution).

## 5. Expression vs Func

```csharp
Expression<Func<User, bool>> expr = u => u.Age >= 18;
Func<User, bool> del = u => u.Age >= 18;

ctx.Users.Where(expr); // дерево → SQL
users.Where(del);      // делегат в памяти
```

Композиция спецификаций — через `Expression.AndAlso`, не через `Func`.

## 6. Инварианты

1. `IEnumerable` — CLR; `IQueryable` — дерево → часто SQL.
2. Ранний `ToList` отключает серверные фильтры.
3. Нетранслируемый метод C# уезжает на клиент или бросает.
4. `Select` сужает payload до колонок.
5. Read-only запросы: `AsNoTracking`.

```csharp
ctx.Users.ToList().Where(u => u.IsActive).Select(u => u.Email);
ctx.Users.Where(u => u.IsActive).Select(u => u.Email).ToList();
```
