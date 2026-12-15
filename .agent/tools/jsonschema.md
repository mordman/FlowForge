# Tool: python3 + jsonschema

Валидация артефактов M0 без .NET — обязательна перед каждым PR (CI-вариант в README).

## Команды

```bash
# 1) схема DSL валидна как Draft 2020-12
python3 -c "import jsonschema,json; jsonschema.Draft202012Validator.check_schema(json.load(open('schemas/workflow-dsl.schema.json'))); print('schema OK')"

# 2) примеры сценариев проходят схему
python3 - <<'PY'
import jsonschema, json, glob
v = jsonschema.Draft202012Validator(json.load(open("schemas/workflow-dsl.schema.json")))
for f in glob.glob("schemas/examples/*.workflow.json"):
    errs = list(v.iter_errors(json.load(open(f))))
    assert not errs, (f, errs); print("OK:", f)
PY

# 3) реестр: 202 блока / 20 групп / 45 M1, суммы по группам
python3 - <<'PY'
import json, collections
r = json.load(open("registry/block-catalog.json"))
b = r["blocks"]
assert r["totalBlocks"] == len(b) == 202
assert r["m1Blocks"] == sum(1 for x in b if x.get("m1")) == 45
per = collections.Counter(x["group"] for x in b)
assert all(r["groups"][g]["count"] == per[g] for g in r["groups"]) and len(r["groups"]) == 20
print("registry OK: 202/45/20")
PY
```

## Когда применять

- после любого изменения `schemas/*` или `registry/*` (правило skill json-schema-dsl / block-registry);
- в CI на каждый PR (GitHub Actions — M1);
- при сборке промпт-версий (v3.2 и далее) — для самопроверки артефактов этапа.
