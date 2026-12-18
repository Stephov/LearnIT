# SRP (Single Responsibility Principle)

**Что.** Модуль (класс, сборка, bounded context) должен иметь одну **причину для изменения**: один актор / один инвариант. Это не «один метод на класс» и не «максимум файлов».

**Где.** Граница модуля в кодовой базе и в зависимостях: пакет ценообразования не ссылается на SMTP и Razor; persistence не знает HTML. Оркестратор сценария (`Handler`) может вызывать несколько модулей, не вбирая их детали.

**Когда.** Резать, если два актора независимо требуют правок одного типа (бухгалтерия меняет формулу скидки, эксплуатация — формат письма). Склеивать, если поля и инварианты меняются **вместе** (агрегат заказа и его строка в одной транзакции).

## 1. Причина изменения

```csharp
sealed class OrderService
{
    public decimal Discount(Order o) { /* цены */ return 0; }
    public void Save(Order o) { /* SQL */ }
    public void Mail(Order o) { /* SMTP */ }
    public string Html(Order o) { /* UI */ return ""; }
}
```

Четыре актора, один тип: любое изменение цен рискует задеть SMTP.

## 2. Разнесение по модулям

```csharp
sealed class PricingPolicy
{
    public decimal Discount(Order o) => o.Lines.Sum(l => l.Qty) > 10 ? 0.05m : 0m;
}

sealed class OrderRepository
{
    public Task SaveAsync(Order o, CancellationToken ct) => _db.SaveChangesAsync(ct);
}

sealed class OrderNotifier
{
    public Task PaidAsync(Order o, CancellationToken ct)
        => _bus.PublishAsync(new OrderPaid(o.Id), ct);
}

sealed class PlaceOrderHandler
{
    public async Task Handle(PlaceOrder cmd, CancellationToken ct)
    {
        var order = Order.Place(cmd, _pricing);
        await _repo.SaveAsync(order, ct);
        await _notifier.PaidAsync(order, ct);
    }
}
```

Handler согласует порядок; формула скидки и транспорт сообщений ему неизвестны.

## 3. Что SRP не запрещает

| Утверждение | Факт |
|---|---|
| Класс с несколькими методами | допустимо, одна причина изменения |
| Handler вызывает репозиторий | допустимо |
| Больше классов = лучше SOLID | нет: анаемичная модель и циклические DTO |
| Сохранить заказ и outbox-строку в одной транзакции | одна ответственность персистентности факта |

## 4. Смежные границы

- **OCP:** новый способ оплаты — новый тип, не `switch` в том же боге.
- **ISP:** не публиковать `IOrderGod` с десятками методов.
- Outbox: запись бизнес-строки и outbox — одна БД-транзакция; SMTP — другой модуль и другой момент.

## 5. Признаки смешения

1. Using одновременно на EF, SMTP, Razor, HttpClient, PDF.
2. Имя `*Manager`/`*Service` без доменного существительного.
3. Тест требует 12 моков.
4. Несвязанные `#region` в одном файле.

```csharp
void Process()
{
    var rows = Parse(File.ReadAllText(path));
    _db.BulkInsert(rows);
    _smtp.Send("готово");
    File.WriteAllText(report, Html(rows));
}
```

Четыре модуля: parse, persist, notify, report.

## 6. Инварианты

1. Одна причина изменения = один актор / один инвариант.
2. Оркестрация ≠ бог-класс.
3. Резать по независимо меняющимся причинам, не по числу строк.
4. 12 моков в тесте — смешение ответственностей.

```csharp
PricingPolicy / OrderRepository / OrderNotifier / PlaceOrderHandler
```
