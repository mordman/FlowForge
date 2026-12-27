# Tool: GitHub

Основной канал поставки этапов (§20.2 v3.2). В текущем окружении — **git CLI**
(авторизация настроена в окружении пользователя); `gh` CLI может отсутствовать —
PR тогда создаётся через GitHub Web UI. GitHub API/плагин — допустимая альтернатива.

## Команды (git CLI)

```bash
git checkout -b feature/<этап>-<тема> main     # ветка этапа от main
git add <пути> && git commit -m "feat(sdk): …" # атомарные конвейерные коммиты
git push -u origin feature/<этап>-<тема>       # push ветки
# PR: GitHub Web UI (или gh pr create --title "M<N> — <тема>" --body "чек-лист + Closes #N")
git log --oneline main..feature/<этап>-<тема>  # самопроверка истории перед PR
```

Если доступен GitHub API/плагин: `create_branch`, `push_files`, `create_pull_request`,
`merge_pull_request` (без squash), `issue_write`, `list_commits`, `get_file_contents`.

## Процесс

1. Работать только в feature-ветке; `main` не трогать напрямую.
2. Коммиты группируются по смыслу: `docs(m0): …`, `feat(sdk): …`, `fix(db): …`, `chore(ci): …`.
3. Перед PR: самопроверка чек-листа §18 для этапа; в PR-описании таблица «критерий → артефакт».
4. Merge — обычный (сохраняет историю коммитов этапа в `git log`); после merge — закрыть issue,
   обновить реестр (maturity), milestone, тег релиза.
5. После merge: verify (`git log`, файлы на месте).

## Безопасность

- Токены/credentials не печатаются в логах, командах и отчётах; не хранятся в файлах репозитория.
- Push только от аккаунта владельца репозитория; сторонние push-ключи не используются.
- `git push` по HTTPS может зависать на запросе Git Credential Manager — при зависании
  проверить credential-helper, не имитировать результат.
