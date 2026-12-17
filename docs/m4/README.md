# M4 — HW-устройства, DeviceAgent, Sandbox, пакеты (ТЗ §17)

| Срез | Состав | Статус |
|---|---|---|
| **M4.1** | HW 10/10 L2: SDK-порт IHardwareGateway + SimulatedHardwareGateway (детерминированный), блоки HW-01..10, certification report `artifacts/hw-certification.json` (генерация `FF_GEN_HW_CERT=1`, CI-валидация) | ✅ |
| **M4.2** | DeviceAgent (§8): reverse-tunnel SignalR /hubs/agent, AgentRegistry (device-affinity, failover, heartbeat-TTL, reconnect-замена), AgentCommandDispatcher (корреляция commandId, таймаут), AgentHardwareGateway (маршрутизация + слияние перечислений; режим FlowForge:HardwareMode=agent), сервис DeviceAgent (SignalR-клиент, регистрация инвентаря, heartbeat, AgentCommandProcessor: дедуп + оффлайн-буфер с досылкой); Windows-драйверы — за IHardwareGateway (симулятор по умолчанию) | ✅ |
| **M4.3** | Sandbox-сервис: /api/v1/python + /api/v1/process — изоляция уровня ОС (python3 -I -B, чистый env, temp-cwd, таймаут Kill-дерево, RAM prlimit --as, вывод 256 КБ, whitelist команд), блоки SCR.Python/SCR.RunProcess (HTTP-клиенты); контейнер — M5 | ✅ |
| **M4.4** | Внешние пакеты (§5.4): манифест (permissions deny-by-default) + checksum sha256 + подпись HMAC-SHA256 → collectible AssemblyLoadContext → BlockRegistry.Add + обёртка PermissionGuardedBlock (запрещённые порты → throwing-заглушки), маркет-реестр BlockMarketplace; IPC-процесс и PKI-подписи — M5 | ✅ |
| **M4.5** | Закрытие M4: §18-чеклист, docs/m4 итог, милстоун | ⬜ |

Примечания по честности:
- Windows-специфика (winspool/LibUsbDotNet/TWAIN/WIA) не реализуема в Linux-песочнице —
  всё за портом IHardwareGateway / за драйвером агента; симулятор — dev/CI-поверхность.
- Полная контейнерная изоляция Python-sandbox (§4 SCR-03 «sandbox-контейнер») — M5;
  M4.3 даёт честный subprocess-уровень (таймаут/env/вывод) с документированными границами.
