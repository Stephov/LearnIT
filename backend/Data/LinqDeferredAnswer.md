# Отложенное выполнение LINQ (deferred execution)

LINQ почти никогда не «бежит» в момент, когда вы написали запрос. Он **описывает**, *что* нужно получить. Само чтение данных случается позже — когда результат **материализуют**. Это и есть deferred execution.

Ниже — развёрнутый разбор, как на собеседовании и в code review.

## 1. Что это такое

**Deferred execution** значит: выражение LINQ строит *pipeline* (цепочку операторов), а не сразу считает коллекцию.

```csharp
var numbers = new List<int> { 1, 2, 3, 4, 5 };

// Здесь ещё НИЧЕГО не фильтруется и не выделяется новый список
IEnumerable<int> query = numbers
    .Where(n => n % 2 == 0)
    .Select(n => n * 10);
```

`query` — это объект-запрос. Пока никто не начал его перечислять, предикат `n % 2 == 0` не вызывался.

Имеет смысл думать так:

| Когда пишете | Что происходит |
|---|---|
| `Where` / `Select` / `Skip` / `Take` | Сохраняется описание шагов |
| `foreach`, `ToList()`, `Count()`, `First()` | Шаги реально выполняются |

Отложенность относится к операторам, которые возвращают `IEnumerable<T>` / `IQueryable<T>`. Операторы, которые возвращают **готовое значение** (`int`, `List<T>`, `bool`…), выполняются **сразу**.

## 2. Когда запрос выполняется фактически

Запрос «просыпается» в момент **enumeration** — когда у последовательности вызывают `GetEnumerator()` / `MoveNext()`.

Типичные триггеры:

1. `foreach`
2. Материализация: `ToList()`, `ToArray()`, `ToDictionary()`, `ToHashSet()`
3. Агрегаты и элементы: `Count()`, `Any()`, `First()`, `Single()`, `Sum()`, `Max()`, `Average()`
4. Явный enumerator: `.GetEnumerator()`, LINQ-to-Objects внутри `new List<T>(query)`

```csharp
var source = new List<int> { 1, 2, 3, 4, 5 };
var query = source.Where(n => n > 2);

Console.WriteLine("запрос построен"); // фильтрации ещё нет

foreach (var n in query)              // ВОТ ЗДЕСЬ Where начинает работать
{
    Console.WriteLine(n);             // 3, 4, 5
}

var list = query.ToList();            // выполняется ЕЩЁ РАЗ
```

Важно: **каждый** проход по `query` может выполнить операторы заново. Это не кэш, пока вы сами не материализовали результат.

## 3. Deferred vs immediate — таблица операторов

| Оператор | Тип выполнения | Возвращает | Когда считает |
|---|---|---|---|
| `Where`, `Select`, `SelectMany` | deferred | `IEnumerable<T>` | при перечислении |
| `Skip`, `Take`, `OrderBy`, `GroupBy` | deferred | последовательность | при перечислении |
| `Join`, `GroupJoin`, `Distinct` | deferred | последовательность | при перечислении |
| `ToList`, `ToArray`, `ToDictionary` | **immediate** | коллекция | сразу |
| `Count`, `Any`, `All` | **immediate** | скаляр | сразу |
| `First`, `FirstOrDefault`, `Single` | **immediate** | элемент | сразу |
| `Sum`, `Average`, `Min`, `Max`, `Aggregate` | **immediate** | скаляр | сразу |

`GroupBy` в LINQ to Objects отложен, но при первом перечислении обычно **буферизует** все группы в память. `OrderBy` тоже отложен, а сортировка случается при первом `MoveNext()`.

```csharp
var q = people.Where(p => p.Age >= 18).OrderBy(p => p.Name);
// ни фильтра, ни сортировки ещё нет

var adults = q.ToList();
// один проход: фильтр + сортировка + копия в List
```

## 4. Примеры на C#: «живые» данные и повторный проход

### 4.1. Запрос видит изменения источника

Пока вы не сделали `ToList()`, запрос смотрит на **текущее** состояние коллекции.

```csharp
var numbers = new List<int> { 1, 2, 3 };
var query = numbers.Where(n => n > 1);

numbers.Add(4);

Console.WriteLine(string.Join(", ", query)); // 2, 3, 4  — четвёрка уже внутри
```

Это удобно (данные всегда свежие) и опасно (неожиданный повторный I/O или другой набор строк).

### 4.2. Двойное перечисление

```csharp
IEnumerable<int> query = GetNumbersFromDb()  // допустим, каждый раз ходит в БД
    .Where(n => n > 0);

var count = query.Count();   // запрос №1
var list  = query.ToList();  // запрос №2
```

Два выполнения. Если это `IQueryable` к SQL, часто будет **два** SQL-запроса.

Правильный паттерн — материализовать один раз:

```csharp
var list = GetNumbersFromDb()
    .Where(n => n > 0)
    .ToList();          // один round-trip

var count = list.Count; // уже в памяти
```

### 4.3. Side effects внутри лямбд

```csharp
int calls = 0;
var query = Enumerable.Range(1, 3).Select(n =>
{
    calls++;
    return n * n;
});

_ = query.ToList();
_ = query.ToList();
Console.WriteLine(calls); // 6, не 3
```

Лямбда — часть pipeline. Сколько раз перечислили, столько раз вызвали.

## 5. IEnumerable vs IQueryable: где выполняется код

Это частый follow-up на собеседовании.

| | `IEnumerable<T>` | `IQueryable<T>` |
|---|---|---|
| Где бежит | в памяти CLR (делегаты) | как дерево выражений, часто → SQL |
| Когда | при enumeration | при enumeration / материализации провайдером |
| Опасность | повторный проход по уже загруженным данным | случайно вызвать клиентскую фильтрацию (`ToList` слишком рано) |

```csharp
IQueryable<User> users = db.Users.Where(u => u.IsActive); // SQL ещё нет
var page = users.Skip(20).Take(10).ToList();              // один SQL с WHERE + OFFSET/FETCH

var bad = db.Users.ToList().Where(u => u.IsActive);       // выгрузили всю таблицу, потом фильтр в памяти
```

`AsEnumerable()` намеренно «обрывает» `IQueryable` и дальше всё идёт как LINQ to Objects.

## 6. Практика, ловушки, что отвечать на собеседовании

**Запомнить:**

1. Deferred = «построили запрос, ещё не выполнили».
2. Выполнение = enumeration (`foreach` / `ToList` / `Count` / `First`…).
3. Повторный `foreach` по тому же `IEnumerable` может выполнить работу **снова**.
4. Для стабильного снимка — `ToList()` / `ToArray()` в осмысленной точке.
5. Не кладите побочные эффекты (логи, HTTP, счётчики) в `Select`/`Where` отложенного запроса.
6. В EF / SQL не вызывайте `ToList()` до фильтров, которые должны уйти в базу.

Короткий эталон для интервьюера:

> Большинство LINQ-операторов отложены: они возвращают объект запроса. Фактическое выполнение начинается при перечислении — `foreach`, `ToList`, `Count`, `First` и т.д. Immediate-операторы (`ToList`, `Count`, `First`…) запускают pipeline сразу. Один и тот же deferred-запрос можно выполнить несколько раз, и каждый раз источник читается заново; поэтому для снимка данных его материализуют.

Мини-чеклист code review:

```csharp
// плохо: два enumeration
if (items.Any())
    return items.ToList();

// лучше
var materialized = items.ToList();
if (materialized.Count == 0)
    return materialized;
return materialized;
```
