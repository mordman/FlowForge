# M2 — Интеграции (issue #13, milestone M2)

ТЗ §17: SND/RCV/NET/MQ/AUN/AUZ, DB-группа 30 L2, OAuth2-брокер, формы/согласования,
чат-триггер, сценарии ошибок, окружения + Git, шаблоны, ExecutionGroups.

## План срезами

| Срез | Состав | Статус |
|---|---|---|
| **M2.1a** | **DB-ядро (15)**: StoredProc (CALL/EXEC по диалекту), DeleteRows (батчинг + dry-run + confirmAll-guard), TableTruncate (confirm-guard, сброс sequence), TableExists (ветвление), DbHealthCheck, ConnectionTest (ok=false без исключения), SchemaIntrospect (pragma/information_schema → единая модель), ExplainPlan (EXPLAIN QUERY PLAN/EXPLAIN), IndexMaintenance (reindex/analyze), CdcRead (монотонный курсор + батч + мета-item со следующим курсором), AdvisoryLock (pg_advisory_lock / sqlite BEGIN IMMEDIATE-эмуляция), DeadlockRetry (экспоненциальный повтор при deadlock-сигнатурах), SequenceNext (nextval / атомарная таблица-эмуляция `_ff_sequences`), JsonbQuery (json_extract / #>>), FullTextSearch (tsquery / LIKE-фолбэк с пометкой method). Диалект-диспетчер `DbDialect` (postgres/sqlite/mssql), квотирование идентификаторов | ✅ |
| **M2.1b** | **DB-данные (8)**: BulkCopy (батч-INSERT только параметрами), BulkExport (SELECT→CSV в хранилище), CopyTable (where+truncateTarget), SyncTables **SCD1** (diff/upsert/deleteMissing), DbMigration (.sql из хранилища + журнал schema_migrations + dry-run, транзакция на скрипт), BackupDatabase (SQL-дамп схемы+данных; pg_dump — M2.x), RestoreDatabase (destructive guard confirm), LookupCache (аннотация items справочником, defaultValue). RedisCache/MongoQuery → M2.2 (инфраструктура) | ✅ |
| **M2.2a** | **AUN/AUZ (12)**: ValidateCredentials (проверка полей креда), **OAuth2ClientCredentials** (client_credentials grant, Basic-auth, fake-HTTP-тест), **OAuth2AuthCode** (authorize-URL + code→token), **OidcSso** (discovery .well-known + issuer-сверка), LdapAd (порт ILdapProvider + реализация Novell.Directory.Ldap 2.2.1), JwtIssue/JwtValidate (HS256 ≥256 бит, claims-интерполяция), ApiKey (generate + timing-safe verify), **TotpMfa (RFC 6238, тест-вектор 94287082)**, AUZ-01/02/03 CheckPermission/Role/Policy через IPermissionEvaluator (порты main/denied) | ✅ |
| M2.2b | NET-группа (9): SoapCall, GraphQL, HttpDownload, Ftp/Sftp, S3, Smb, TcpSocket, WakeOnLan | ⬜ |
| M2.3 | OAuth2-брокер + AUN/AUZ | ⬜ |
| M2.4 | Формы/согласования + чат-триггер | ⬜ |
| M2.5 | Окружения + Git-синк, шаблоны, ExecutionGroups | ⬜ |

## Тестирование DB-блоков

- Реальные тесты на SQLite (ADO через `IDbProviderFactory`): анти-инъекционные параметры,
  destructive guard'ы, батчинг, курсоры, диалектные ветки.
- Форма PG-команд — через fake-ADO (фиксация CommandText/параметров).
- Полный Testcontainers-PG/Rabbit/Redis — интеграционная матрица §16 (этап M5) или при
  появлении docker в среде исполнения.
