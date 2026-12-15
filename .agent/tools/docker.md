# Tool: docker compose (dev-стенд)

Файл: `src/docker-compose.yml` — инфраструктура разработки M0.

## Использование

```bash
cd src
docker compose up -d          # PG + RabbitMQ + Redis
```

## Что внутри

| Сервис | Зачем | Примечание |
|---|---|---|
| `postgres` | БД платформы (EF Core 10) | схемы M1: workflows, runs, checkpoints, … |
| `rabbitmq` | шина (ADR-0001: Wolverine поверх) | quorum queues + DLQ — политикой при M1-миграции |
| `redis` | кэш/локи/сессии | Sentinel — прод-стенд, M5 |

Observability-стек (§11: OTLP → collector → Prometheus/Tempo/Loki) — M5, конфиги provisioned as code.
Пароли dev-only; продакшн-секреты через Vault/CredentialHub (§7, §13) — в compose их нет.
