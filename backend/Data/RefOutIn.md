# ref, out, in и ref struct

**Что.** `ref` — алиас той же ячейки. `out` — `ref`, который калле обязан записать; вызывающий может не инициализировать. `in` — `ref` только для чтения (без копии большого struct). `ref struct` запрещено жить в куче (`Span<T>`).

**Где.** Аргументы `ref`/`out`/`in` — алиасы локали, поля или элемента массива. `ref struct` — только кадр стека (или inline в другом `ref struct`). `stackalloc` — буфер в кадре; `Span` на него нельзя сохранить в поле `class`.

**Когда.** `ref`/`out` — запись в ячейку вызывающего (`TryParse`). `in` — большой `readonly struct`. `Span`/`stackalloc` — синхронный парсинг. Через `await` — `Memory<T>`, не `Span<T>`.

## 1. Параметры

| Модификатор | До вызова | Калле | Копия struct |
|---|---|---|---|
| (нет) | да | копия | да |
| `ref` | обязательна | чтение и запись | нет |
| `out` | не обязательна | обязан присвоить | нет |
| `in` | да | только чтение | нет |

```csharp
void Swap(ref int a, ref int b) => (a, b) = (b, a);
bool TryParse(string s, out int n) => int.TryParse(s, out n);
```

## 2. in и копия

`in` на `int` не ускоряет. На мутабельном struct JIT может скопировать экземпляр. Нужен `readonly struct`.

## 3. ref struct

Нельзя: поле `class`, boxing, `async` state machine, `yield`. Причина — возможная ссылка на стек (use-after-return).
