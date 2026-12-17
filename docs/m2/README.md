# M2 — Интеграции (issue #13, milestone M2)

ТЗ §17: SND/RCV/NET/MQ/AUN/AUZ, DB-группа 30 L2, OAuth2-брокер, формы/согласования,
чат-триггер, сценарии ошибок, окружения + Git, шаблоны, ExecutionGroups.

## План срезами

| Срез | Состав | Статус |
|---|---|---|
| **M2.1a** | **DB-ядро (15)**: StoredProc (CALL/EXEC по диалекту), DeleteRows (батчинг + dry-run + confirmAll-guard), TableTruncate (confirm-guard, сброс sequence), TableExists (ветвление), DbHealthCheck, ConnectionTest (ok=false без исключения), SchemaIntrospect (pragma/information_schema → единая модель), ExplainPlan (EXPLAIN QUERY PLAN/EXPLAIN), IndexMaintenance (reindex/analyze), CdcRead (монотонный курсор + батч + мета-item со следующим курсором), AdvisoryLock (pg_advisory_lock / sqlite BEGIN IMMEDIATE-эмуляция), DeadlockRetry (экспоненциальный повтор при deadlock-сигнатурах), SequenceNext (nextval / атомарная таблица-эмуляция `_ff_sequences`), JsonbQuery (json_extract / #>>), FullTextSearch (tsquery / LIKE-фолбэк с пометкой method). Диалект-диспетчер `DbDialect` (postgres/sqlite/mssql), квотирование идентификаторов | ✅ |
| **M2.1b** | **DB-данные (8)**: BulkCopy (батч-INSERT только параметрами), BulkExport (SELECT→CSV в хранилище), CopyTable (where+truncateTarget), SyncTables **SCD1** (diff/upsert/deleteMissing), DbMigration (.sql из хранилища + журнал schema_migrations + dry-run, транзакция на скрипт), BackupDatabase (SQL-дамп схемы+данных; pg_dump — M2.x), RestoreDatabase (destructive guard confirm), LookupCache (аннотация items справочником, defaultValue). RedisCache/MongoQuery → M2.2 (инфраструктура) | ✅ |
| **M2.2a** | **AUN/AUZ (12)**: ValidateCredentials (проверка полей креда), **OAuth2ClientCredentials** (client_credentials grant, Basic-auth, fake-HTTP-тест), **OAuth2AuthCode** (authorize-URL + code→token), **OidcSso** (discovery .well-known + issuer-сверка), LdapAd (порт ILdapProvider + реализация Novell.Directory.Ldap 2.2.1), JwtIssue/JwtValidate (HS256 ≥256 бит, claims-интерполяция), ApiKey (generate + timing-safe verify), **TotpMfa (RFC 6238, тест-вектор 94287082)**, AUZ-01/02/03 CheckPermission/Role/Policy через IPermissionEvaluator (порты main/denied) | ✅ |
| **M2.2b** | **NET-группа (9)**: SoapCall (конверт 1.1/1.2 + SOAPAction, интерполяция тела), GraphQL (query+variables → data в items), HttpDownload (GET → IBinaryStore, ref в item), FtpTransfer (порт IFtpTransfer + FluentFTP 55), SftpTransfer (порт ISftpTransfer + SSH.NET 2026), S3Object (порт IObjectStorage + MinIO 6.0.5: put/get/list/delete), SmbCopy (порт ISmbTransfer + UNC-реализация), **TcpSocket (реальный, sendReceive с таймаутом)**, **WakeOnLan (реальный UDP, magic-packet 6×FF+16×MAC)**; порты NetTransferPorts.cs | ✅ |
| **M2.2c** | **MQ + кэш/документы (8)**: RabbitPublish/RabbitConsume, KafkaProduce/KafkaConsume, MqttPublish/MqttSubscribe — порты IMqBroker + IMqBrokerRouter (kind = rabbit\|kafka\|mqtt\|memory; реализации RabbitMQ.Client 7.3.1 async, Confluent.Kafka 2.16, MQTTnet 5.2 — **реальный in-process e2e через MQTTnet.Server**); DB-08 RedisCache (IKeyValueCache + StackExchange.Redis 3.5, TTL); DB-07 MongoQuery (IDocumentStore + MongoDB.Driver 3.14, фильтр — выражения) | ✅ |
| **M2.2d** | **SND-остатки (7)**: SlackSend (Bot token chat.postMessage **или** Incoming Webhook), TeamsSend (webhook, title), WhatsAppSend (Cloud API /v{phoneId}/messages, Bearer), SmsSend (провайдер-независимый HTTP-шлюз, from), DiscordSend (webhook, username), WebPushNotify (**Web Push-протокол**: POST endpoint подписки + TTL/Urgency), MobilePushNotify (FCM legacy, key=) — SndHttpSupport (креды §7, интерполяция); fake-HTTP тесты URL/заголовков/тел | ✅ |
| **M2.2e** | **RCV-остатки (7)**: EmailReceive (порт IMailInbox + **MailKit 5.1 IMAP**), EmailGraph (MS Graph /me/messages), TelegramReceive (getUpdates + **offset-курсор** + nextOffset-мета), SlackEvents (conversations.history), WhatsAppReceive (Cloud API polling), SmsReceive (шлюз-агностик /inbox), TeamsReceive (Graph teams/…/messages); RcvHttpSupport (Bearer, понятные ошибки кредов) | ✅ |

| **M2.2f** | **DB.DbTransaction (движковый, §4.1)**: транзакционный регион — тело = нисходящий регион до Join/контейнера; SDK-порт **AmbientDbTransactions** (AsyncLocal, ключ provider+credential); **DbLease** в DbBlockSupport — SQL-блоки наследуют ambient-соединение+транзакцию (без dispose), owned — как раньше; LeaseTransaction (ambient → no-op commit/rollback); EngineConstructs + ExecuteDbTransactionAsync (commit при успехе региона, rollback при падении); sqlite-эмуляция лока уважает ambient; **DB-группа 30/30** | ✅ |
| **M2.3** | **OAuth2-брокер (§7) + AUN/AUZ**: IOAuth2TokenBroker/OAuth2TokenBroker — client_credentials + refresh_token grant'ы (Basic-auth как AUN), кэш по креду с ранним обновлением (60 с / половина lifetime), ротация refresh с write-back в хранилище; InMemoryCredentialHub.ResolveAsync обогащает OAuth2-креды accessToken; DI-регистрация. AUN/AUZ-блоки — в M2.2a | ✅ |
| **M2.4a** | **Формы/согласования (§4.16) — движковое ожидание**: FLW-13 WaitEvent + INT-01 FormTrigger + INT-05 ApprovalRequest; SDK IFormTicketStore (HMAC-подписанные single-use токены); RunState.WaitingNode/WaitingEventKey + ResumeAsync(externalEvent); Gateway: GET/POST /forms, GET/POST /approvals, POST /runs/{id}/events. Чат-триггер INT-02/03/04 — M2.4b | ⬜ |
| M2.5 | Окружения + Git-синк, шаблоны, ExecutionGroups | ⬜ |

## Тестирование DB-блоков

- Реальные тесты на SQLite (ADO через `IDbProviderFactory`): анти-инъекционные параметры,
  destructive guard'ы, батчинг, курсоры, диалектные ветки.
- Форма PG-команд — через fake-ADO (фиксация CommandText/параметров).
- Полный Testcontainers-PG/Rabbit/Redis — интеграционная матрица §16 (этап M5) или при
  появлении docker в среде исполнения.
