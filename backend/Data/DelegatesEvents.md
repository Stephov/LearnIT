# Делегаты и события

**Что.** Делегат — ссылочный тип (`MulticastDelegate`): список пар (целевой объект, указатель на метод) с фиксированной сигнатурой. Вызов исполняет цепочку по порядку; для ненулевого возвращаемого типа результат — **последний** метод. `event` — языковая обёртка над делегатом: снаружи только `+=`/`-=`, `Invoke` доступен владельцу.

**Где.** Экземпляр делегата — объект кучи. Поле `event` хранится в издателе. Цепочка держит сильные ссылки на подписчиков: незакрытая подписка удерживает subscriber от GC.

**Когда.** `+=` добавляет метод в цепочку (новая immutable-копия списка). Вызов — в момент `Invoke` на потоке издателя (синхронно). `Action`/`Func`/`EventHandler` — готовые типы делегатов; отдельный `delegate X` нужен только для уникальной сигнатуры.

## 1. Multicast

```csharp
delegate int Adder(int a, int b);
Adder d = Add;
d += (a, b) => a * b;
Console.WriteLine(d(2, 3)); // результат последнего подписчика
```

`+=`/`-=` создают новую цепочку, не мутируют старую. Перед вызовом копируйте поле:

```csharp
var handler = _changed;
handler?.Invoke(this, EventArgs.Empty);
```

Иначе гонка: другой поток сделает `-=` между чтением и Invoke.

## 2. Action, Func, Predicate

| Тип | Сигнатура |
|---|---|
| `Action` | `void()` |
| `Action<T>` | `void(T)` |
| `Func<TResult>` | `TResult()` |
| `Func<T, TResult>` | `TResult(T)` |
| `Predicate<T>` | `bool(T)` |

```csharp
Func<int, int, int> add = (a, b) => a + b;
Action<string> log = Console.WriteLine;
```

`Enumerable.Where` принимает `Func<T, bool>`, не `Predicate<T>` (разные типы делегатов).

## 3. event

```csharp
sealed class Door
{
    public event EventHandler<DoorEventArgs>? Opened;

    public void Open() => Opened?.Invoke(this, new DoorEventArgs(DateTime.UtcNow));
}
```

Снаружи нельзя `Opened = null` и нельзя `Opened.Invoke`. `EventHandler` = `(object? sender, EventArgs e)`.

Публичное поле `public Action? Tick` позволяет обнулить цепочку и вызвать извне — это не event.

## 4. Срок жизни подписки

Нет `-=` — publisher удерживает subscriber (часто Gen2).

```csharp
timer.Tick += OnTick;
public void Dispose() => timer.Tick -= OnTick;
```

Исключение в одном подписчике при `Invoke` всей цепочки прерывает остальных. Обход: `GetInvocationList()` и вызов по одному.

## 5. Синхронность

`event` выполняется на потоке издателя. Долгий I/O в handler блокирует его. Асинхронный список:

```csharp
public event Func<Order, CancellationToken, Task>? Placed;

public async Task Raise(Order o, CancellationToken ct)
{
    var handlers = Placed;
    if (handlers is null) return;
    foreach (var h in handlers.GetInvocationList().Cast<Func<Order, CancellationToken, Task>>())
        await h(o, ct);
}
```

Межмодульные факты — очередь сообщений, не multicast в одном процессе.

## 6. Инварианты

1. Делегат = типизированная цепочка методов.
2. `Action`/`Func` — стандартные сигнатуры.
3. `event` скрывает `Invoke` и присваивание.
4. Копия поля перед Invoke.
5. Симметричный `-=` в `Dispose`.

```csharp
public Action? Tick;              // обнуляемо снаружи
public event EventHandler? Tick;  // только += / -=
```
