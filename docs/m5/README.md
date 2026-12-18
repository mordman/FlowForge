# M5 — финальный этап (ТЗ §17: все 202 L2/L3, HA, наблюдаемость, безопасность, нагрузка, документация)

| Срез | Состав | Статус |
|---|---|---|
| **M5.1a** | ETL 9 (ParseXml+XPath, XsltTransform, SortRows, Aggregate, JoinDatasets inner/left/lookup, UnionDatasets+dedupe, ConditionalSplit multi-port, ValidateSchema мини-JSON Schema, HtmlExtract CSS) + VAR 2 (AppendToList, Counter); runtime 148 → 159 | ✅ |
| **M5.1b** | FS 7 (AppendFile, MoveFile, FileExists found/missing, CreateFolder, DeleteFolder, FileInfo size/MIME/sha256, WatchFolder poll-diff) + ZIP 4 (AddToZip, ZipPassword AES-256 SharpZipLib, Gzip±); IFileStorage +5 методов; runtime 159 → 170 | ✅ |
| **M5.1c** | SEC 7 (Hash SHA-256/512+HMAC, AES-GCM 256, RsaSign/Verify PKCS#1 PEM, GetSecret через IVaultClient+HttpVaultClient, MaskData авто email/phone/инн + custom regex) + OPS 3 (Metric counter/gauge/histogram через IMetricsRecorder+InMemory, HealthCheck http/tcp с латентностью и портами healthy/unhealthy, OpsAlert webhook severity); runtime 170 → 180 | ✅ |
| **M5.1d** | DOC 12: HtmlToPdf (PdfSharp мини-рендер h1-h3/p/b/br), PdfMergeSplit (pdfpig merge/split 1-3,5), PdfExtractText (по страницам), PdfSign (RSA-SHA256 по хэшу PDF; PAdES — M5+), Ocr (OpenAI-совместимый vision по креде/url), ExcelRead/Write (OpenXML), DocxTemplate ({{}}-merge), ImageConvert (ImageSharp resize/format), Watermark (текст+прозрачность), QrGenerate (QRCoder)/QrDecode (ZXing); runtime 180 → 192 | ✅ |
| **M5.1e** | FLW 6 (Sequence passthrough, While итератор-до-условия с maxIterations, BreakContinue порты break/continue/pass, Throw WorkflowException код+сообщение, Compensate регистрация в vars.__compensations, RemoveDuplicates по ключу), TIM 3 (IntervalTrigger nextRun, ScheduleOnce пора/не-пора, BusinessCalendar workdays/holidays ISO), SCR 2 (CSharpScript Roslyn 4.14 globals, PowerShell через Sandbox pwsh -Command); **runtime 192 → 202 — ЦЕЛЬ §17 «все 202 L2»** | ✅ |
| **M5.2a** | Наблюдаемость §11: OpenTelemetry в Gateway (ActivitySource/Meter FlowForge.Blocks + AspNetCore; OTLP по OTEL_EXPORTER_OTLP_ENDPOINT), тесты эмиссии InMemory-экспортёром, стек as code: otel-collector+prometheus+grafana (docker-compose, дашборд 7 панелей: executions/errors rate, p95 duration, успех%, ретраи, таймауты, HTTP) | ✅ |
| **M5.2** | L3-hardening: HA, наблюдаемость §11, безопасность §13 | ⬜ |
| **M5.2b** | Безопасность §13 escape-тесты: Roslyn-блок без файлов/сети (References ограничены), allow-list метрик §11.3 (run.id/block.id запрещены), root-jail FS — покрыт LocalFileStorageTests (M5.1b) | ✅ |
| **M5.2c** | HA §9: сага-откат в RunExecutor — при Failed регистрации __compensations (FLW.Compensate) исполняются суб-сценариями в обратном порядке; сбой компенсации не маскирует исходную ошибку и не прерывает откат; успех/отмена откат не запускают | ✅ |
| **M5.3** | Нагрузка k6, chaos, Grafana as code, документация | ⬜ |

Ограничения (честно): ValidateSchema — подмножество JSON Schema; полный CSS-рендер
HTML→PDF и PAdES-подпись — по возможности инфраструктуры; tesseract/pwsh в песочнице
нет — OCR через облачный провайдер, PowerShell через Sandbox-процесс (fake-HTTP тесты).

| **M5.3a** | Нагрузка §17: smoke-профиль CI — 64 параллельных рана через REST-стек (все Succeeded, runId уникальны, изоляция сценариев успех/отказ); полный k6-профиль (load/k6/runs.js + README: 16 VU, пороги p95<5s, err<1%) | ✅ |
