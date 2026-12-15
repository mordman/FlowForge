# Skill: JSON Schema DSL Сценария

Файл: `schemas/workflow-dsl.schema.json` (draft 2020-12, `$id` = flowforge.dev/schemas/workflow-dsl-1.0).

## Инварианты схемы

- корень: `schemaVersion` (const "1.0"), `metadata`, `graph` — обязательны; `additionalProperties:false` на **всех** уровнях (ловит опечатки).
- `$defs`: metadata (semver `^\d+\.\d+\.\d+$`), param, varDef (scope: run/workflowStatic/project/env), settings
  (timezone, executionTimeoutMs, webhookResponseMode, rateLimit), node (activation any/all,
  missingBranchPolicy wait/skip/empty, itemMode, onError 3 режима, policies, idempotencyKey, checkpoint,
  group-поля mode/concurrency/children/overrides), edge (endpoint `nodeId:port`, condition), layout
  (visualGroups), eventHandler.
- endpoint: `nodeId` либо `nodeId:port`, `[a-zA-Z][a-zA-Z0-9_-]{0,63}`.

## Правила изменений

1. **Совместимость**: добавление поля = optional + default; смена семантики = новая `schemaVersion` + миграция `schemas/migrations/` + ADR.
2. **Примеры** `schemas/examples/*.workflow.json` — всегда проходят валидацию; ломающий пример = блокирующая ошибка PR.
3. Проверка локально (перед PR):

```bash
python3 - <<'PY'
import jsonschema, json, glob
s = json.load(open("schemas/workflow-dsl.schema.json"))
jsonschema.Draft202012Validator.check_schema(s)
v = jsonschema.Draft202012Validator(s)
for f in glob.glob("schemas/examples/*.workflow.json"):
    errs = list(v.iter_errors(json.load(open(f))))
    assert not errs, (f, errs)
    print("OK:", f)
PY
```

4. DSL не содержит секретов: у credential-параметров только `credentialRef: "cred://…"` (§13).
5. Webhook-узлы обязаны указывать `webhookResponseMode` в settings (§18.27).
