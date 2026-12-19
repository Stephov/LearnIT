# Отложенное выполнение LINQ (deferred execution)

**Что.** Операторы LINQ с результатом `IEnumerable<T>` / `IQueryable<T>` (`Where`, `Select`, `Skip`, `Take`) строят конвейер. Источник не читается и коллекция не выделяется в момент записи выражения.

**Где.** LINQ to Objects — цепочка итераторов/`Func` в CLR. `IQueryable` — дерево `Expression`, которое провайдер (EF) может перевести в SQL. Данные остаются в источнике, пока конвейер не перечисляют.

**Когда.** Старт — enumeration: `GetEnumerator` / `MoveNext` (`foreach`, `ToList`/`ToArray`, `Count`/`Any`/`First`/`Sum`). Операторы со скаляром или уже готовой коллекцией — immediate, в том же вызове.

## 1. Конвейер vs коллекция

```csharp
var numbers = new List<int> { 1, 2, 3, 4, 5 };
IEnumerable<int> query = numbers.Where(n => n % 2 == 0).Select(n => n * 10);
```

`query` — не `List<int>`. Предикат ещё не вызывался.

## 2. Момент enumeration

Каждый проход по тому же deferred-запросу снова читает источник, пока результат не материализовали.

| Запись | Эффект |
|---|---|
| `Where` / `Select` / `Skip` / `Take` | шаг конвейера |
| `foreach`, `ToList()`, `Count()`, `First()` | выполнить шаги |

## 3. Immediate и повтор

`ToList` / `Count` / `First` / `Sum` запускают конвейер сразу. Два `ToList()` — два прохода (или два SQL). Снимок: материализовать один раз и дальше работать с коллекцией.
