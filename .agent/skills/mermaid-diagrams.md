# Skill: диаграммы Mermaid для FlowForge

Правило §20.4 v3.2: схемы — только Mermaid-код внутри `.md`; бинарные картинки архитектуры запрещены.

## Когда какая диаграмма

| Тип | Когда | Где |
|---|---|---|
| `flowchart` | C4 Level 1/2 (системы/контейнеры), HA-топология | `docs/m0/architecture-c4.md` |
| `flowchart TB` + `classDef` | Сквозной call-flow с цветовыми слоями (клиенты/Gateway/ядро/блоки/БД/obs) | `docs/architecture/call-flow.md`, README |
| `sequenceDiagram` | Исполнение блока через конвейер §12, жизненный цикл Run, вебхук-респонд, DLQ-replay | `docs/m0/sequence-block-execution.md`, `docs/architecture/call-flow.md` |
| `stateDiagram-v2` | Жизненный цикл Run, активация триггера | `docs/m0/run-state-machine.md` |
| `flowchart TB` | Зависимости проектов solution | `docs/m0/solution-structure.md` |

## Правила

1. Терминология канвы: **Блок**, **Сценарий**, **Запуск (Run)** — в подписи каждой диаграммы.
2. sequence конвейера обязан показывать **все 10 middleware в порядке §12** (нумерованные шаги).
3. `stateDiagram-v2`: переходы соответствуют `RunStateTransitions` в `src/shared/FlowForge.Contracts/RunState.cs`
   (расхождение = баг либо ADR).
4. В `flowchart` для C4 обязательно лейблы с ролью узла; data-tier — формы `[(…)]`.
5. Синтаксис проверяется рендером (GitHub превью / mermaid.live) перед PR — невыполнившийся блок = ошибка сборки этапа.
6. Никаких внешних картинок: всё, что нельзя выразить Mermaid-кодом, описывается таблицей.
