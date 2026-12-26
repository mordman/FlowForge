# Tool: docker compose (dev-стенд и наблюдаемость)

Два compose-файла:

| Файл | Назначение |
|---|---|
| `deploy/docker-compose.yml` | dev-стенд инфраструктуры: PostgreSQL 16 + RabbitMQ 4 + Redis 7 |
| `infra/observability/docker-compose.yml` | стек наблюдаемости §11: otel-collector + Prometheus + Grafana |

## Использование

```bash
docker compose -f deploy/docker-compose.yml up -d          # PG + RabbitMQ + Redis
docker compose -f deploy/docker-compose.yml --profile observability up -d   # + базовый obs-профиль
docker compose -f infra/observability/docker-compose.yml up -d              # полный obs-стек (Grafana :3000)
```

## Что внутри

| Сервис | Зачем | Примечание |
|---|---|---|
| `postgres` | БД платформы (EF Core 10, Npgsql) | Gateway по умолчанию работает на SQLite; PG — прод-провайдер |
| `rabbitmq` | брокер для MQ-блоков (RabbitMQ.Client 7.x) | quorum queues + DLQ — политикой при прод-миграции |
| `redis` | кэш/локи/сессии (StackExchange.Redis) | Sentinel — прод-стенд |
| `otel-collector` | приём OTLP (4317/4318) | конфиг `infra/observability/otel-collector.yaml` |
| `prometheus` | метрики (§11.3 allow-list) | `infra/observability/prometheus.yml` |
| `grafana` | дашборды | provisioning as code: `infra/observability/grafana/` |

Шина платформы: ADR-0001 выбирал Wolverine поверх RabbitMQ; фактический runtime M5 —
durable-оркестрация на PostgreSQL (ADR-0004) + in-process движок в co-host Gateway,
RabbitMQ используется MQ-блоками напрямую (RabbitMQ.Client). Расхождение зафиксировано;
смена транспортной модели — новый ADR.

Пароли dev-only; продакшн-секреты через Vault/CredentialHub (§7, §13) — в compose их нет.
