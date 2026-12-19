# Boxing и unboxing

**Что.** Boxing — копия value type в новый объект managed heap (заголовок + payload). Unboxing — проверка runtime-типа и копия payload обратно. Unbox только в тот же тип (или `Nullable<T>` того же `T`).

**Где.** Источник — стек / регистр / inline-поле. Приёмник boxing — куча (Gen0). Возникает при приведении к `object` / `ValueType` / негенерик-коллекции / интерфейсу без constraint.

**Когда.** В момент присваивания, требующего ссылочное представление. `List<int>`, `Span<int>`, `int.ToString()` boxing не делают. Цикл с boxing — аллокация на итерацию.

## 1. Механика

```csharp
int n = 42;
object boxed = n;   // объект в куче
int m = (int)boxed; // type check + копия
```

| Шаг | Размещение |
|---|---|
| `int n = 42` | стек / регистр |
| `object boxed = n` | куча |
| `(int)boxed` | снова значение |

## 2. Скрытые места

`object o = 1`, `ArrayList.Add(1)`, часто `string.Format("{0}", 1)`, `enum` → `object`, struct через переменную негенерик-интерфейса.

## 3. Цена

Аллокация + давление Gen0; unbox — проверка типа (`InvalidCastException` при `(long)(object)int`). Генерики (`List<T>`, `IEquatable<T>`) убирают boxing на hot path.
