# Гайд: свой блок за 5 шагов (пример — «Проверка ИНН», §5.2)

> Полный код: `examples/InnValidator/InnValidatorBlock.cs` (+ встроенная JSON Schema рядом).

## 1. Класс блока — только бизнес-логика

Сквозную функциональность (таймауты, retry, аудит, идемпотентность) добавляет конвейер §12 —
в блоке её **не пишут**. Блок получает `BlockContext`, возвращает `BlockResult` с портами:

```csharp
[Block("CUSTOM.InnValidator", "1.0.0", Category = "CUSTOM", DisplayName = "Проверка ИНН")]
public sealed class InnValidatorBlock : IBlock
{
    public string TypeId => "CUSTOM.InnValidator";
    public string Version => "1.0.0";
    public BlockSchema Schema => BlockSchema.FromResource("CUSTOM.InnValidator.schema.json");

    public Task<BlockResult> ExecuteAsync(BlockContext ctx, CancellationToken ct)
    {
        var field = ctx.Config.Get<string>("field") ?? "inn";
        var valid = new List<Item>();
        var invalid = new List<Item>();
        foreach (var item in ctx.Input.Items)
        {
            ct.ThrowIfCancellationRequested();
            var ok = InnChecksum.IsValid(item.Json[field]?.ToString());
            (ok ? valid : invalid).Add(item.WithJson(j => j["innValid"] = ok));
        }
        return Task.FromResult(new BlockResult(new Dictionary<string, List<Item>>
        {
            ["valid"] = valid, ["invalid"] = invalid,
        }));
    }
}
```

Отличие от листинга §5.2 ТЗ одно: `new BlockResult(new() {...})` заменён на явный
`new Dictionary<string, List<Item>>` — target-typed `new()` не конструирует интерфейс
`IReadOnlyDictionary` (позиционный параметр записи). Семантика идентична.

## 2. JSON Schema параметров — форма генерируется автоматически (§5.1)

`examples/InnValidator/CUSTOM.InnValidator.schema.json` подключается в csproj как
`EmbeddedResource` с явным `LogicalName = "{AssemblyName}.CUSTOM.InnValidator.schema.json"` —
именно по `{AssemblyName}.{resourceId}` его ищет `BlockSchema.FromResource`.

## 3. Регистрация

```csharp
services.AddBlock<InnValidatorBlock>();   // singleton: блоки stateless (§5.1)
```

После этого блок виден в `BlockRegistry` (GET /api/v1/blocks) и в `$`-песочнице конвейера.
**Важно (фикс M1.1):** `AddBlock<T>` теперь регистрирует `IBlock` через `AddSingleton`,
а не `TryAddSingleton` — иначе в реестр попадал бы только первый блок.

## 4. Тесты (L2 = реализован + тесты, §17)

- валидные 10/12-значные ИНН с корректными контрольными цифрами → порт `valid`;
- неверная контрольная, не-цифры, неверная длина → порт `invalid`;
- Schema реально читается из встроенного ресурса.

## 5. Границы

- Композит из группы — отдельный вид артефакта `COMP.*` (§5.3, редактор M1.4): `.ffblock`
  с автопортами и exposedParams — это НЕ C#-класс.
- Внешние пакеты (§5.4) грузятся в изолированный `AssemblyLoadContext` с проверкой подписи — M4.
