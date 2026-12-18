# class vs struct

**Что.** `class` — ссылочный тип: переменная хранит ссылку на экземпляр. `struct` — тип значения: переменная хранит поля экземпляра (копия при присваивании и передаче по значению). `class` допускает `null` и наследование; `struct` — нет (есть `Nullable<T>` / `T?` и только реализация интерфейсов).

**Где.** Экземпляр `class` размещается в managed heap. Экземпляр `struct`: локаль/параметр без `ref` — обычно кадр стека; поле ссылочного объекта или элемент массива — **inline в куче** содержащего объекта. Boxing (`object o = s`) копирует struct в отдельный объект кучи.

**Когда.** `struct` уместен, если размер мал (ориентир ≤ ~16 байт), нет идентичности («этот же объект»), нет наследования, данные иммутабельны (`readonly` / `readonly record struct`). Иначе — `class`: сущности, мутабельный граф, >16 байт копий на hot path.

## 1. Копирование

```csharp
class PointC { public int X; public int Y; }
struct PointS { public int X; public int Y; }

var c1 = new PointC { X = 1, Y = 1 };
var c2 = c1;
c2.X = 9;
Console.WriteLine(c1.X); // 9 — тот же объект

var s1 = new PointS { X = 1, Y = 1 };
var s2 = s1;
s2.X = 9;
Console.WriteLine(s1.X); // 1 — копия полей
```

| | `class` | `struct` |
|---|---|---|
| Хранит переменная | ссылку | значение полей |
| Присваивание | копия ссылки | копия полей |
| `null` | да | нет (`T?`) |
| Наследование | да | нет (интерфейсы — да) |

## 2. Размещение в памяти

Утверждение «struct всегда на стеке» ложно.

```csharp
struct Sample { public long A, B, C, D; } // 32 байта

void Run()
{
    Sample local = default;              // кадр стека
    var list = new List<Sample>(10_000); // массив в куче, элементы inline
}

class Player { public Sample Origin; }   // Origin внутри объекта Player в куче
object boxed = new Sample();             // boxing → отдельный объект кучи
```

## 3. Критерии выбора

Брать `struct`, если одновременно:

1. Малый размер, копирование дешевле или сопоставимо со ссылкой.
2. Нет идентичности (два с одинаковыми полями неразличимы).
3. Нет иерархии типов и финализатора.
4. Иммутабельность: `readonly struct` / `readonly record struct`.

Не брать `struct`, если:

1. Много полей / ссылочные поля (`string`, массивы) — копируется заголовок, ссылки делятся.
2. Нужна мутация элемента `List<T>` «через точку» (`list[i].X = 1` не компилируется).
3. Частые приведения к интерфейсу/`object` → boxing.

```csharp
readonly record struct Money(decimal Amount, string Currency);
var prices = new List<Money>(100_000);
```

## 4. Мутация копии и boxing

```csharp
struct Counter { public int N; public void Inc() => N++; }

var arr = new Counter[1];
arr[0].Inc(); // массив даёт managed ref

var list = new List<Counter> { new() };
// list[0].Inc(); // CS1612
var tmp = list[0];
tmp.Inc();
list[0] = tmp;
```

```csharp
interface IInc { void Inc(); }
struct Counter : IInc { public int N; public void Inc() => N++; }

IInc boxed = new Counter(); // boxing
boxed.Inc();                // мутация коробки, не исходного значения
```

`new PointS[100]` не вызывает пользовательский конструктор: элементы — default (нули). Инварианты «Id > 0 всегда» на голом struct не держатся.

## 5. Equality

| Конструкция | Назначение |
|---|---|
| `readonly struct` | запрет мутации instance-методами |
| `record struct` | value equality, `with` |
| `readonly record struct` | value object без идентичности |

Мутабельный struct как ключ `Dictionary`: изменение полей после вставки ломает хэш-таблицу.

## 6. Инварианты

1. `class` — идентичность + куча; `struct` — значение + копии.
2. Поле struct в class и `T[]` живут в куче.
3. Интерфейс/`object` на struct = boxing.
4. Не мутировать struct через не-ref индексатор `List<T>`.

```csharp
struct User { public Guid Id; public string Name; public byte[] Avatar; } // плохо как сущность

sealed class User { public Guid Id { get; init; } public required string Name { get; init; } }
```
