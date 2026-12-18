# ref, out, in и ref struct

**Что.** `ref` — передача/возврат **той же** ячейки памяти (алиас). `out` — `ref`, который калле **обязан** записать до возврата; вызывающий может не инициализировать переменную. `in` — `ref` только для чтения (чтобы не копировать большой struct). `ref struct` — value type, которому запрещено жить в куче (`Span<T>`, `ReadOnlySpan<T>`, `Utf8JsonReader`).

**Где.** `ref`/`out`/`in` аргументы — алиасы стековой локали, поля или элемента массива в текущем кадре. `ref struct` существует только в кадре стека (или inline в другом `ref struct`). `stackalloc` выделяет буфер в кадре; указатель/`Span` на него нельзя сохранить в поле `class`.

**Когда.** `ref`/`out` — когда нужна запись в ячейку вызывающего (`TryParse`, `Interlocked`-подобные API). `in` — большой `readonly struct` на hot path. `Span`/`stackalloc` — синхронный парсинг/копирование без аллокации. Через `await` и в полях class — `Memory<T>` / `IMemoryOwner<T>`, не `Span<T>`.

## 1. Таблица параметров

| Модификатор | Инициализация до вызова | Калле | Копия value type |
|---|---|---|---|
| (нет) | да | видит копию значения / копию ссылки | да для struct |
| `ref` | обязательна | чтение и запись ячейки | нет |
| `out` | не обязательна | обязан присвоить | нет |
| `in` | да | только чтение | нет (если нет скрытой копии) |

```csharp
void Swap(ref int a, ref int b) => (a, b) = (b, a);
bool TryParse(string s, out int n) => int.TryParse(s, out n);
decimal Sum(in Money m) => m.Amount;
```

## 2. Скрытая копия у in

JIT передаёт мелкие struct в регистрах; `in` на `int` не ускоряет. На **мутабельном** struct `in` может скопировать экземпляр, чтобы калле не испортил оригинал. Нужен `readonly struct` + `in`.

## 3. Запреты ref struct

`ref struct` нельзя:

- полем `class`;
- элементом обычного массива как `object`;
- боксить;
- захватывать в `async` state machine;
- использовать в `yield return` итераторе.

Причина: может ссылаться на стек; побег в кучу = use-after-return после свёртывания кадра.

```csharp
int Sum(ReadOnlySpan<int> xs)
{
    var s = 0;
    foreach (var x in xs) s += x;
    return s;
}
```

## 4. stackalloc и async

`stackalloc` — только синхронный кадр, фиксированный малый размер. Неограниченный размер в цикле — переполнение стека.

```csharp
async Task ParseAsync(CancellationToken ct)
{
    var owner = MemoryPool<byte>.Shared.Rent(64);
    try { await ReadAsync(owner.Memory, ct); }
    finally { owner.Dispose(); }
}
```

`Span<byte> buf = stackalloc byte[64]; await ReadAsync(buf);` не компилируется: `Span` не живёт в state machine.

## 5. ref return

```csharp
ref int Find(int[] xs, int i) => ref xs[i];
ref int r = ref Find(arr, 0);
r = 42; // запись в arr[0]
```

`ref readonly` — алиас без записи. Нельзя вернуть `ref` на локальную переменную кадра.

## 6. Инварианты

1. `ref` — инициализированная ячейка, чтение/запись.
2. `out` — обязательная запись калле.
3. `in` — чтение, имеет смысл на большом `readonly struct`.
4. `ref struct` только стек; не поле class, не async.
5. I/O через await: `Memory<T>`.
