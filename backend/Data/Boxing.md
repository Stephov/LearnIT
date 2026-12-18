# Boxing и unboxing

**Что.** Boxing — копирование экземпляра value type в новый объект managed heap (заголовок метода + payload). Unboxing — проверка runtime-типа объекта и копирование payload обратно в value type. Unbox допустим только в тот же тип (или `Nullable<T>` того же `T`); `(long)(object)int` бросает `InvalidCastException`.

**Где.** Источник — стек / регистр / inline-поле. Приёмник boxing — куча (Gen0). Возникает при приведении value type к `object`, `ValueType`, негенерик-коллекции, `params object[]`, интерфейсному типу без constraint.

**Когда.** В момент присваивания/передачи, требующего ссылочное представление значения. `List<int>`, `Span<int>`, `int.ToString()` boxing не делают. Цикл с boxing даёт аллокацию на каждую итерацию.

## 1. Механика

```csharp
int n = 42;
object boxed = n;   // new object в куче
int m = (int)boxed; // type check + копия 42
```

| Шаг | Размещение |
|---|---|
| `int n = 42` | стек / регистр |
| `object boxed = n` | куча |
| `(int)boxed` | снова значение |

## 2. Скрытые места

| Конструкция | Boxing |
|---|---|
| `object o = 1` | да |
| `ArrayList.Add(1)` | да |
| `string.Format("{0}", 1)` | часто да |
| `int.ToString()` | нет |
| `List<int>.Add(1)` | нет |
| `IEquatable<T>` через переменную интерфейса на struct | да |
| `enum` → `object` | да |

```csharp
void Log(object o) => Console.WriteLine(o);
Log(3); // boxing

int Sum(params object[] xs)
{
    var s = 0;
    foreach (var x in xs) s += (int)x;
    return s;
}
Sum(1, 2, 3); // 3 boxing + 3 unboxing
```

## 3. Стоимость

1. Аллокация + object header.
2. Давление Gen0 на hot path.
3. Потеря locality: значение ушло со стека в кучу.
4. Unbox: type check, не бесплатный cast.

## 4. Устранение

```csharp
void Log<T>(T value) => Console.WriteLine(value);
void WriteInts(ReadOnlySpan<int> xs) { }

void Touch<T>(ref T x) where T : struct, IInc => x.Inc(); // JIT часто без boxing
```

Constraint `where T : IInc` вызывает интерфейс как constrained call, без коробки.

## 5. Nullable и enum

`int?` — `Nullable<int>` (struct). `object o = (int?)1` обычно боксит `int`. `object o = (int?)null` — настоящий `null`, без объекта. Enum как ключ `Dictionary<object, _>` боксит.

## 6. Инварианты

1. Boxing = value type → объект кучи.
2. Unboxing = check + копия в тот же тип.
3. Триггеры: `object`, негенерик API, `params object[]`, интерфейс без constraint.
4. `List<T>` / `Span<T>` / generic constraint boxing не делают.

```csharp
ArrayList list = new();
for (var i = 0; i < 1_000_000; i++) list.Add(i);

var list = new List<int>(1_000_000);
for (var i = 0; i < 1_000_000; i++) list.Add(i);
```
