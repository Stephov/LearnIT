# Отложенное выполнение LINQ (deferred execution)

**Что.** Операторы LINQ, возвращающие `IEnumerable<T>` или `IQueryable<T>` (`Where`, `Select`, `Skip`, `Take`, `OrderBy`, …), строят объект-конвейер. Они не читают источник и не выделяют результирующую коллекцию в момент записи выражения.

**Где.** Конвейер живёт в памяти процесса: LINQ to Objects — цепочка итераторов/`Func`; LINQ to Entities / `IQueryable` — дерево `Expression`, которое провайдер (EF) может транслировать в SQL. Данные остаются в источнике (`List<T>`, курсор БД), пока конвейер не начнут перечислять.

**Когда.** Исполнение начинается при enumeration: `GetEnumerator()` / `MoveNext()`. Триггеры: `foreach`, `ToList`/`ToArray`/`ToDictionary`, `Count`/`Any`/`First`/`Single`/`Sum`. Операторы, возвращающие скаляр или уже построенную коллекцию, **immediate**: они запускают конвейер в том же вызове.

## 1. Конвейер vs коллекция

```csharp
var numbers = new List<int> { 1, 2, 3, 4, 5 };

IEnumerable<int> query = numbers
    .Where(n => n % 2 == 0)
    .Select(n => n * 10);
```

`query` — не `List<int>`. Предикат `n % 2 == 0` не вызывался.

| Запись | Эффект |
|---|---|
| `Where` / `Select` / `Skip` / `Take` | сохранить шаг конвейера |
| `foreach`, `ToList()`, `Count()`, `First()` | выполнить шаги |

Отложенность относится только к операторам с возвращаемым типом последовательность. `int`, `List<T>`, `bool` — immediate.

## 2. Момент enumeration

```csharp
var source = new List<int> { 1, 2, 3, 4, 5 };
var query = source.Where(n => n > 2);

Console.WriteLine("построен"); // Where ещё не бежал

foreach (var n in query)       // GetEnumerator + MoveNext
{
    Console.WriteLine(n);      // 3, 4, 5
}

var list = query.ToList();     // второй полный проход
```

Каждый проход по тому же `IEnumerable` заново читает источник, пока результат не материализовали.

## 3. Deferred vs immediate

| Оператор | Класс | Возвращает | Когда считает |
|---|---|---|---|
| `Where`, `Select`, `SelectMany` | deferred | `IEnumerable<T>` | при перечислении |
| `Skip`, `Take`, `OrderBy`, `GroupBy` | deferred | последовательность | при перечислении |
| `Join`, `GroupJoin`, `Distinct` | deferred | последовательность | при перечислении |
| `ToList`, `ToArray`, `ToDictionary` | immediate | коллекция | сразу |
| `Count`, `Any`, `All` | immediate | скаляр | сразу |
| `First`, `FirstOrDefault`, `Single` | immediate | элемент | сразу |
| `Sum`, `Average`, `Min`, `Max`, `Aggregate` | immediate | скаляр | сразу |

`GroupBy` / `OrderBy` в LINQ to Objects отложены, но при первом `MoveNext()` буферизуют.

```csharp
var q = people.Where(p => p.Age >= 18).OrderBy(p => p.Name);
var adults = q.ToList(); // один проход: фильтр + сортировка + List
```

## 4. Живой источник и повтор

### 4.1. Изменение источника до материализации

```csharp
var numbers = new List<int> { 1, 2, 3 };
var query = numbers.Where(n => n > 1);
numbers.Add(4);
Console.WriteLine(string.Join(", ", query)); // 2, 3, 4
```

Конвейер читает текущее состояние `numbers`.

### 4.2. Два enumeration = два выполнения

```csharp
IEnumerable<int> query = GetNumbersFromDb().Where(n => n > 0);
var count = query.Count();  // выполнение 1 (часто отдельный SQL)
var list  = query.ToList(); // выполнение 2
```

Фиксация снимка:

```csharp
var list = GetNumbersFromDb().Where(n => n > 0).ToList();
var count = list.Count;
```

### 4.3. Побочные эффекты в лямбдах

```csharp
int calls = 0;
var query = Enumerable.Range(1, 3).Select(n => { calls++; return n * n; });
_ = query.ToList();
_ = query.ToList();
Console.WriteLine(calls); // 6
```

Лямбда — часть конвейера; число вызовов = число проходов × число элементов.

## 5. IEnumerable vs IQueryable

| | `IEnumerable<T>` | `IQueryable<T>` |
|---|---|---|
| Представление | делегаты / итераторы | `Expression` |
| Место исполнения | CLR | провайдер (часто SQL) |
| Старт | enumeration | enumeration / материализация провайдером |

```csharp
IQueryable<User> users = db.Users.Where(u => u.IsActive); // SQL нет
var page = users.Skip(20).Take(10).ToList();              // один SQL

var bad = db.Users.ToList().Where(u => u.IsActive);       // вся таблица, фильтр в CLR
```

`AsEnumerable()` обрывает `IQueryable`: дальше LINQ to Objects.

## 6. Инварианты

1. Deferred = конвейер построен, источник не читался.
2. Старт = enumeration (`foreach` / `ToList` / `Count` / `First`).
3. Повторный проход по deferred-запросу повторяет работу.
4. Снимок = `ToList`/`ToArray` в точке, где набор должен замереть.
5. Не вставлять I/O и счётчики в `Select`/`Where` отложенного конвейера.
6. В EF не вызывать `ToList` до фильтров, которые должны уйти в SQL.

```csharp
if (items.Any())
    return items.ToList(); // два enumeration

var materialized = items.ToList();
return materialized;
```
