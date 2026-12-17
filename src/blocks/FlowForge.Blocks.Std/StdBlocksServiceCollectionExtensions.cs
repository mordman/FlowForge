using FlowForge.Blocks;
using FlowForge.Blocks.Std.Infra;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FlowForge.Blocks.Std;

/// <summary>
/// Стандартные блоки M1 (§4, Приложение А) + runtime-реестр BlockRegistry.
/// Для FS/ZIP-блоков требуется IFileStorage (AddFlowForgeStorage, infra/FlowForge.Storage);
/// ISmtpClient по умолчанию — System.Net.Mail-адаптер.
/// </summary>
public static class StdBlocksServiceCollectionExtensions
{
    public static IServiceCollection AddStandardBlocks(this IServiceCollection services)
    {
        // ETL (9)
        services.AddBlock<ReadCsvBlock>();
        services.AddBlock<WriteCsvBlock>();
        services.AddBlock<ParseJsonBlock>();
        services.AddBlock<BuildJsonBlock>();
        services.AddBlock<MapFieldsBlock>();
        services.AddBlock<FilterRowsBlock>();
        services.AddBlock<SetFieldsBlock>();
        services.AddBlock<SplitOutBlock>();
        services.AddBlock<LimitBlock>();

        // FLW (9)
        services.AddBlock<StartBlock>();
        services.AddBlock<IfElseBlock>();
        services.AddBlock<SwitchBlock>();
        services.AddBlock<DelayBlock>();
        services.AddBlock<MergeBlock>();
        services.AddBlock<SplitInBatchesBlock>();
        services.AddBlock<RespondToWebhookBlock>();
        services.AddBlock<ErrorTriggerBlock>();
        services.AddBlock<NoOpBlock>();

        // VAR (2) + SCR (2) + OPS (1)
        services.AddBlock<SetVariableBlock>();
        services.AddBlock<GetVariableBlock>();
        services.AddBlock<JavaScriptBlock>();
        services.AddBlock<ExpressionBlock>();
        services.AddBlock<LogBlock>();
        services.AddBlock<AuditEventBlock>();

        // FS (5) + ZIP (2) — требуется IFileStorage
        services.AddBlock<ReadFileBlock>();
        services.AddBlock<WriteFileBlock>();
        services.AddBlock<CopyFileBlock>();
        services.AddBlock<DeleteFileBlock>();
        services.AddBlock<ListFilesBlock>();
        services.AddBlock<CreateZipBlock>();
        services.AddBlock<ExtractZipBlock>();

        // NET (1) + SND (2) + RCV (1)
        services.AddBlock<HttpRequestBlock>();
        services.AddBlock<EmailSendBlock>();
        services.AddBlock<TelegramSendBlock>();
        services.AddBlock<HttpWebhookBlock>();

        // DB (4)
        services.AddBlock<SqlQueryBlock>();
        services.AddBlock<StoredProcBlock>();
        services.AddBlock<DeleteRowsBlock>();
        services.AddBlock<TableTruncateBlock>();
        services.AddBlock<TableExistsBlock>();
        services.AddBlock<DbHealthCheckBlock>();
        services.AddBlock<ConnectionTestBlock>();
        services.AddBlock<SchemaIntrospectBlock>();
        services.AddBlock<ExplainPlanBlock>();
        services.AddBlock<IndexMaintenanceBlock>();
        services.AddBlock<CdcReadBlock>();
        services.AddBlock<AdvisoryLockBlock>();
        services.AddBlock<DeadlockRetryBlock>();
        services.AddBlock<SequenceNextBlock>();
        services.AddBlock<JsonbQueryBlock>();
        services.AddBlock<FullTextSearchBlock>();
        services.AddBlock<BulkCopyBlock>();
        services.AddBlock<BulkExportBlock>();
        services.AddBlock<CopyTableBlock>();
        services.AddBlock<SyncTablesBlock>();
        services.AddBlock<DbMigrationBlock>();
        services.AddBlock<BackupDatabaseBlock>();
        services.AddBlock<RestoreDatabaseBlock>();
        services.AddBlock<LookupCacheBlock>();
        services.AddBlock<ValidateCredentialsBlock>();
        services.AddBlock<OAuth2ClientCredentialsBlock>();
        services.AddBlock<OAuth2AuthCodeBlock>();
        services.AddBlock<OidcSsoBlock>();
        services.AddBlock<LdapAdBlock>();
        services.AddBlock<JwtIssueBlock>();
        services.AddBlock<JwtValidateBlock>();
        services.AddBlock<ApiKeyBlock>();
        services.AddBlock<TotpMfaBlock>();
        services.AddBlock<CheckPermissionBlock>();
        services.AddBlock<CheckRoleBlock>();
        services.AddBlock<CheckPolicyBlock>();
        services.AddBlock<SoapCallBlock>();
        services.AddBlock<GraphQlBlock>();
        services.AddBlock<HttpDownloadBlock>();
        services.AddBlock<FtpTransferBlock>();
        services.AddBlock<SftpTransferBlock>();
        services.AddBlock<S3ObjectBlock>();
        services.AddBlock<SmbCopyBlock>();
        services.AddBlock<TcpSocketBlock>();
        services.AddBlock<WakeOnLanBlock>();
        services.AddBlock<RabbitPublishBlock>();
        services.AddBlock<RabbitConsumeBlock>();
        services.AddBlock<KafkaProduceBlock>();
        services.AddBlock<KafkaConsumeBlock>();
        services.AddBlock<MqttPublishBlock>();
        services.AddBlock<MqttSubscribeBlock>();
        services.AddBlock<RedisCacheBlock>();
        services.AddBlock<MongoQueryBlock>();
        services.AddBlock<SlackSendBlock>();
        services.AddBlock<TeamsSendBlock>();
        services.AddBlock<WhatsAppSendBlock>();
        services.AddBlock<SmsSendBlock>();
        services.AddBlock<DiscordSendBlock>();
        services.AddBlock<WebPushNotifyBlock>();
        services.AddBlock<MobilePushNotifyBlock>();
        services.AddBlock<EmailReceiveBlock>();
        services.AddBlock<EmailGraphBlock>();
        services.AddBlock<TelegramReceiveBlock>();
        services.AddBlock<SlackEventsBlock>();
        services.AddBlock<WhatsAppReceiveBlock>();
        services.AddBlock<SmsReceiveBlock>();
        services.AddBlock<TeamsReceiveBlock>();
        services.AddBlock<DbTransactionBlock>();
        services.AddBlock<WaitEventBlock>();
        services.AddBlock<FormTriggerBlock>();
        services.AddBlock<ApprovalRequestBlock>();
        services.AddBlock<ChatTriggerBlock>();
        services.AddBlock<ChatMessageBlock>();
        services.AddBlock<ChatMemoryBlock>();
        services.AddBlock<ChatCompletionBlock>();
        services.AddBlock<StructuredOutputBlock>();
        services.AddBlock<PromptTemplateBlock>();
        services.AddBlock<EmbeddingsBlock>();
        services.AddBlock<VectorUpsertBlock>();
        services.AddBlock<VectorSearchBlock>();
        services.AddBlock<RagQueryBlock>();
        services.AddBlock<AgentLoopBlock>();
        services.AddBlock<McpToolCallBlock>();
        services.AddBlock<SummarizeBlock>();
        services.AddBlock<TranslateBlock>();
        services.AddBlock<ClassifyBlock>();
        services.AddBlock<ExtractEntitiesBlock>();
        services.AddBlock<ModerationBlock>();
        services.AddBlock<SpeechToTextBlock>();
        services.AddBlock<TextToSpeechBlock>();
        services.TryAddSingleton<IMailInbox, MailKitImapInbox>();
        var brokers = new Dictionary<string, IMqBroker>(StringComparer.OrdinalIgnoreCase)
        {
            ["memory"] = new InMemoryMqBroker(),
            ["rabbit"] = new RabbitMqBroker("localhost", 5672, "guest", "guest"),   // dev; прод-хост переопределяет
            ["kafka"] = new KafkaMqBroker("localhost:9092"),   // dev
            ["mqtt"] = new MqttMqBroker("localhost", 1883),   // dev
        };
        services.TryAddSingleton<IMqBrokerRouter>(new DefaultMqBrokerRouter(brokers));
        services.TryAddSingleton<IKeyValueCache, InMemoryKeyValueCache>();   // Redis-хост: RedisKeyValueCache
        services.TryAddSingleton<IDocumentStore, InMemoryDocumentStore>();   // Mongo-хост: MongoDocumentStore
        services.TryAddSingleton<IFtpTransfer, FluentFtpTransfer>();
        services.TryAddSingleton<ISftpTransfer, SshNetSftpTransfer>();
        services.TryAddSingleton<ISmbTransfer, UncSmbTransfer>();
        services.TryAddSingleton<IObjectStorage>(new MinioObjectStorage("localhost:9000", "minioadmin", "minioadmin"));   // dev-endpoint; прод-регистрация хостом
        services.AddSingleton<ILdapProvider, LdapProvider>();
        services.AddBlock<SqlExecuteBlock>();
        services.AddBlock<ExecuteScalarBlock>();
        services.AddBlock<UpsertBlock>();

        // FLW (9) + TIM (1) — контейнеры движка + триггер расписания
        services.AddBlock<ForEachBlock>();
        services.AddBlock<ParallelBlock>();
        services.AddBlock<JoinBlock>();
        services.AddBlock<SubWorkflowBlock>();
        services.AddBlock<TryCatchFinallyBlock>();
        services.AddBlock<RetryBlock>();
        services.AddBlock<CronTriggerBlock>();

        // HW (10) — §4 каталога, M4.1: доступ к аппаратуре через IHardwareGateway;
        // dev-дефолт — симулятор, DeviceAgent-шлюз подменяет регистрацию в прод (M4.2)
        services.TryAddSingleton<IHardwareGateway, SimulatedHardwareGateway>();
        services.AddBlock<PrintFileBlock>();
        services.AddBlock<PrinterInfoBlock>();
        services.AddBlock<UsbListBlock>();
        services.AddBlock<UsbBulkBlock>();
        services.AddBlock<UsbHidBlock>();
        services.AddBlock<SerialPortBlock>();
        services.AddBlock<ScanBlock>();
        services.AddBlock<BarcodeReadBlock>();
        services.AddBlock<CameraCaptureBlock>();
        services.AddBlock<SmartCardBlock>();

        // SCR-03/SCR-05 (M4.3): исполнение в Sandbox-сервисе (изолированный subprocess)
        services.AddBlock<PythonBlock>();
        services.AddBlock<RunProcessBlock>();

        // ETL (9) + VAR (2) — §4.3/§4.6, M5.1a
        services.AddBlock<ParseXmlBlock>();
        services.AddBlock<XsltTransformBlock>();
        services.AddBlock<SortRowsBlock>();
        services.AddBlock<AggregateBlock>();
        services.AddBlock<JoinDatasetsBlock>();
        services.AddBlock<UnionDatasetsBlock>();
        services.AddBlock<ConditionalSplitBlock>();
        services.AddBlock<ValidateSchemaBlock>();
        services.AddBlock<HtmlExtractBlock>();
        services.AddBlock<AppendToListBlock>();
        services.AddBlock<CounterBlock>();

        // FS (7) + ZIP (4) — §4.1/§4.4, M5.1b
        services.AddBlock<AppendFileBlock>();
        services.AddBlock<MoveFileBlock>();
        services.AddBlock<FileExistsBlock>();
        services.AddBlock<CreateFolderBlock>();
        services.AddBlock<DeleteFolderBlock>();
        services.AddBlock<FileInfoBlock>();
        services.AddBlock<WatchFolderBlock>();
        services.AddBlock<AddToZipBlock>();
        services.AddBlock<ZipPasswordBlock>();
        services.AddBlock<GzipCompressBlock>();
        services.AddBlock<GzipDecompressBlock>();

        // SEC (7) + OPS (3) — §4.17/§4.19, M5.1c
        services.TryAddSingleton<FlowForge.Blocks.IHttpClientFactory, BasicHttpClientFactory>();   // для HttpVaultClient; хост подменяет своей фабрикой
        services.AddSingleton<IVaultClient, HttpVaultClient>();
        services.AddSingleton<IMetricsRecorder, InMemoryMetrics>();
        services.AddBlock<HashBlock>();
        services.AddBlock<AesEncryptBlock>();
        services.AddBlock<AesDecryptBlock>();
        services.AddBlock<RsaSignBlock>();
        services.AddBlock<RsaVerifyBlock>();
        services.AddBlock<GetSecretBlock>();
        services.AddBlock<MaskDataBlock>();
        services.AddBlock<MetricBlock>();
        services.AddBlock<HealthCheckBlock>();
        services.AddBlock<OpsAlertBlock>();

        // DOC (12) — §4.13, M5.1d
        services.AddBlock<HtmlToPdfBlock>();
        services.AddBlock<PdfMergeSplitBlock>();
        services.AddBlock<PdfExtractTextBlock>();
        services.AddBlock<PdfSignBlock>();
        services.AddBlock<OcrBlock>();
        services.AddBlock<ExcelReadBlock>();
        services.AddBlock<ExcelWriteBlock>();
        services.AddBlock<DocxTemplateBlock>();
        services.AddBlock<ImageConvertBlock>();
        services.AddBlock<WatermarkBlock>();
        services.AddBlock<QrGenerateBlock>();
        services.AddBlock<QrDecodeBlock>();

        // FLW (6) + TIM (3) + SCR (2) — §4.2/§4.5/§4.15, M5.1e — финал каталога
        services.AddBlock<SequenceBlock>();
        services.AddBlock<WhileBlock>();
        services.AddBlock<BreakContinueBlock>();
        services.AddBlock<ThrowBlock>();
        services.AddBlock<CompensateBlock>();
        services.AddBlock<RemoveDuplicatesBlock>();
        services.AddBlock<IntervalTriggerBlock>();
        services.AddBlock<ScheduleOnceBlock>();
        services.AddBlock<BusinessCalendarBlock>();
        services.AddBlock<CSharpScriptBlock>();
        services.AddBlock<PowerShellBlock>();

        services.TryAddSingleton<ISmtpClient, SystemNetSmtpClient>();
        return services.AddBlockRegistry();
    }
}
