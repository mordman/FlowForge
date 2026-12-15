# Skill: реестр блоков

Файл: `registry/block-catalog.json`. Числа — инварианты: **202 блока / 20 групп / 45 M1** (Приложение А).

## Структура

- `groups.{CODE}`: `title`, `count`, `m1` — суммы сходятся: Σcount=202, Σm1=45.
- `blocks[]`: `id` (`GROUP-NN`), `type` (`GROUP.Name`), `group`, `title`, `ru`, `maturity`
  (`L0`..`L3`), у M1-блоков `"m1": true`.
- `maturityScale`: L0 только спецификация / L1 контракт+schema+mock (dev-badge, prod запрещён) /
  L2 реализация+тесты / L3 hardened.

## Правила

1. **Добавление блока** = issue (`L0`) → спецификация в реестре → реализация двигает `maturity`.
2. **Двигать maturity** только с PR, где есть доказательство: L1 — контракт+JSON Schema+mock в dev;
   L2 — код+тесты; L3 — HA/наблюдаемость/безопасность (§17).
3. Идентификаторы стабильны: `id`/`type` не переименовываются (DSL и версии пиннят их).
4. Сверка чисел перед PR:

```bash
python3 - <<'PY'
import json, collections
r = json.load(open("registry/block-catalog.json"))
b = r["blocks"]
assert r["totalBlocks"] == len(b) == 202
assert r["m1Blocks"] == sum(1 for x in b if x.get("m1")) == 45
assert len(r["groups"]) == 20
per = collections.Counter(x["group"] for x in b)
assert all(r["groups"][g]["count"] == per[g] for g in r["groups"])
print("registry OK: 202/45/20")
PY
```

5. М1-набор фиксирован Приложением А v3.1 (§20): расширение — только через ADR + промпт-версию.
