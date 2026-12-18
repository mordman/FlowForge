# M5 — финальный этап (ТЗ §17: все 202 L2/L3, HA, наблюдаемость, безопасность, нагрузка, документация)

| Срез | Состав | Статус |
|---|---|---|
| **M5.1a** | ETL 9 (ParseXml+XPath, XsltTransform, SortRows, Aggregate, JoinDatasets inner/left/lookup, UnionDatasets+dedupe, ConditionalSplit multi-port, ValidateSchema мини-JSON Schema, HtmlExtract CSS) + VAR 2 (AppendToList, Counter); runtime 148 → 159 | ✅ |
| **M5.1b** | FS 7 (AppendFile, MoveFile, FileExists found/missing, CreateFolder, DeleteFolder, FileInfo size/MIME/sha256, WatchFolder poll-diff) + ZIP 4 (AddToZip, ZipPassword AES-256 SharpZipLib, Gzip±); IFileStorage +5 методов; runtime 159 → 170 | ✅ |
| **M5.1c** | SEC 7 (Hash SHA-256/512+HMAC, AES-GCM 256, RsaSign/Verify PKCS#1 PEM, GetSecret через IVaultClient+HttpVaultClient, MaskData авто email/phone/инн + custom regex) + OPS 3 (Metric counter/gauge/histogram через IMetricsRecorder+InMemory, HealthCheck http/tcp с латентностью и портами healthy/unhealthy, OpsAlert webhook severity); runtime 170 → 180 | ✅ |
| **M5.1d** | DOC 12: HtmlToPdf (PdfSharp мини-рендер h1-h3/p/b/br), PdfMergeSplit (pdfpig merge/split 1-3,5), PdfExtractText (по страницам), PdfSign (RSA-SHA256 по хэшу PDF; PAdES — M5+), Ocr (OpenAI-совместимый vision по креде/url), ExcelRead/Write (OpenXML), DocxTemplate ({{}}-merge), ImageConvert (ImageSharp resize/format), Watermark (текст+прозрачность), QrGenerate (QRCoder)/QrDecode (ZXing); runtime 180 → 192 | ✅ |
| **M5.1e** | FLW 6 (Sequence passthrough, While итератор-до-условия с maxIterations, BreakContinue порты break/continue/pass, Throw WorkflowException код+сообщение, Compensate регистрация в vars.__compensations, RemoveDuplicates по ключу), TIM 3 (IntervalTrigger nextRun, ScheduleOnce пора/не-пора, BusinessCalendar workdays/holidays ISO), SCR 2 (CSharpScript Roslyn 4.14 globals, PowerShell через Sandbox pwsh -Command); **runtime 192 → 202 — ЦЕЛЬ §17 «все 202 L2»** | ✅ |
| **M5.2a** | Наблюдаемость §11: OpenTelemetry в Gateway (ActivitySource/Meter FlowForge.Blocks + AspNetCore; OTLP по OTEL_EXPORTER_OTLP_ENDPOINT), тесты эмиссии InMemory-экспортёром, стек as code: otel-collector+prometheus+grafana (docker-compose, дашборд 7 панелей: executions/errors rate, p95 duration, успех%, ретраи, таймауты, HTTP) | ✅ |
| **M5.2b** | Безопасность §13 escape-тесты: Roslyn-блок без файлов/сети (References ограничены), allow-list метрик §11.3 (run.id/block.id запрещены), root-jail FS — покрыт LocalFileStorageTests (M5.1b) | ✅ |
| **M5.2c** | HA §9: сага-откат в RunExecutor — при Failed регистрации __compensations (FLW.Compensate) исполняются суб-сценариями в обратном порядке; сбой компенсации не маскирует исходную ошибку и не прерывает откат; успех/отмена откат не запускают | ✅ |

## Сводка M5 (финал)

| Срез | Состав | Статус |
|---|---|---|
| **M5.1a** | ETL 9 (ParseXml+XPath, XsltTransform, SortRows, Aggregate, JoinDatasets inner/left/lookup, UnionDatasets+dedupe, ConditionalSplit multi-port, ValidateSchema мини-JSON Schema, HtmlExtract CSS) + VAR 2 (AppendToList, Counter); runtime 148 → 159 | ✅ |
| **M5.1b** | FS 7 (AppendFile, MoveFile, FileExists, CreateFolder, DeleteFolder, FileInfo, WatchFolder poll-diff) + ZIP 4 (AddToZip, ZipPassword AES-256, Gzip±); IFileStorage +5; runtime 159 → 170 | ✅ |
| **M5.1c** | SEC 7 (Hash SHA-256/512+HMAC, AES-GCM 256, RsaSign/Verify, GetSecret, MaskData) + OPS 3 (Metric, HealthCheck, OpsAlert); runtime 170 → 180 | ✅ |
| **M5.1d** | DOC 12 (HtmlToPdf, PdfMergeSplit, PdfExtractText, PdfSign, Ocr, ExcelRead/Write, DocxTemplate, ImageConvert, Watermark, QrGenerate/QrDecode); runtime 180 → 192 | ✅ |
| **M5.1e** | FLW 6 (Sequence, While, BreakContinue, Throw, Compensate, RemoveDuplicates), TIM 3 (IntervalTrigger, ScheduleOnce, BusinessCalendar), SCR 2 (CSharpScript Roslyn, PowerShell через Sandbox); **runtime 192 → 202 — все 202 L2 §17** | ✅ |
| **M5.2a** | Наблюдаемость §11: OTel в Gateway (OTLP по env), InMemory-тесты эмиссии, стек as code (otel-collector+prometheus+grafana, дашборд 7 панелей) | ✅ |
| **M5.2b** | Безопасность §13: честные границы Roslyn-изоляции (платформенные типы недоступны — тест), allow-list метрик §11.3; root-jail — M5.1b | ✅ |
| **M5.2c** | HA §9: сага-откат __compensations в RunExecutor (обратный порядок, ошибки не маскируют и не прерывают) | ✅ |
| **M5.3a** | Нагрузка §17: smoke CI — 64 параллельных рана через REST-стек (изоляция runId/сценариев); полный k6-профиль (load/k6 + README) | ✅ |
| **M5.3b** | Документация: корневой README (карта, запуск, этапы M0-M5), docs/m5 — сводка | ✅ |

Ограничения (честно): ValidateSchema — подмножество JSON Schema; полный CSS-рендер
HTML→PDF и PAdES-подпись — по возможностям инфраструктуры; tesseract/pwsh в песочнице CI
нет — OCR через облачный провайдер, PowerShell через Sandbox-процесс (fake-HTTP тесты);
изоляция CSharpScript — границы в процессе платформы задокументированы (полная — Sandbox-режим).
| **M5.3c** | Финальный аудит §18: матрица 30 критериев (22 ✅ / 8 ⚠️ / 0 ❌), обзор §0-§20, честные ограничения — [audit_§18.md](audit_§18.md); OpenAPI /openapi/v1.json + тест (§18-10) | ✅ |
