# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A .NET 10 worker (`Microsoft.Extensions.Hosting` `BackgroundService`) that bridges an **Alfen EV charger** (read/write over **Modbus TCP**) to a **KNX** building bus. It polls the charger's Modbus registers, publishes the readings onto KNX group addresses, and writes KNX commands (e.g. max charging current) back to the charger. It also serves a **read-only web dashboard** (Kestrel, default port **8080**) that live-streams every charger reading to the browser over Server-Sent Events. Intended to run on `linux-arm64` (e.g. a Raspberry Pi) as a long-lived service.

The host is an ASP.NET Core app (`Microsoft.NET.Sdk.Web` + `WebApplication`): the polling worker runs as a hosted service, and Kestrel binds only when the dashboard is enabled (`DashboardOptions.Enabled`). When disabled it binds no port and behaves like the original plain worker.

The codebase is organised as a **clean DDD / layered solution**: a single `Charging` bounded context (`AlfenHub.Domain`), application use cases (`AlfenHub.Application`), the Modbus + KNX adapters (`AlfenHub.Infrastructure`), and the host (`AlfenHub`). Dependency direction is **Domain ← Application ← Infrastructure ← Host**.

## Commands

All commands use PowerShell. Run from the repo root.

```powershell
dotnet build AlfenHub.sln                              # build
dotnet test AlfenHub.Tests                             # run unit tests (domain + infra conversions)
dotnet run --project AlfenHub                          # run locally (uses DOTNET_ENVIRONMENT=development); dashboard at http://localhost:8080
dotnet publish AlfenHub -c Release -r linux-arm64 --self-contained   # publish for the Pi
```

`AlfenHub.Tests` (xUnit) covers the domain value objects, the `Charger` aggregate's events, the Modbus register decode/encode (`ModbusRegisterExtensions`) and the register → domain mapping (`AlfenModbusGateway.MapSocket`/`MapCharger`), the KNX encoding (`KnxReadingEncoder`) and the dashboard projection (`DashboardSnapshot.FromCharger`). It also covers the output fan-out (`ChargerStateRefreshedNotificationHandler`). It reaches `internal` application and infrastructure types via `InternalsVisibleTo`. No linter is configured — `dotnet build` + `dotnet test` are the verification steps.

### Docker

A root `Dockerfile` builds a multi-stage, framework-dependent image. The runtime stage uses `mcr.microsoft.com/dotnet/aspnet:10.0` (the ASP.NET Core shared framework is required for the Kestrel dashboard) and `EXPOSE`s port 8080. The Dockerfile clears the base image's `ASPNETCORE_HTTP_PORTS` default because `Program.cs` binds Kestrel explicitly (`ConfigureKestrel(o => o.ListenAnyIP(DashboardOptions.Port))`); the bound port is logged at startup (`Dashboard listening on http://*:<port>`). If `DashboardOptions__Port` is changed, the published `-p` mapping and `EXPOSE` must change to match, or the dashboard is unreachable.

```powershell
docker build -t alfenhub:test .                        # build image locally (linux/amd64)
docker run --rm -p 8080:8080 -e AlfenModbusOptions__Host=192.168.0.19 alfenhub:test   # run; dashboard on :8080
```

Config is overridden at runtime via environment variables using .NET's `__` section separator (e.g. `AlfenModbusOptions__Host`, `KnxOptions__Host`, `DashboardOptions__Port`). No real hosts/secrets are baked into the image — `appsettings.development.json` is excluded via `.dockerignore`, and `DOTNET_ENVIRONMENT` defaults to `Production`.

`.github/workflows/docker.yml` builds and pushes the image to GHCR (`ghcr.io/thomasgodon/alfenhub`), authenticating with the built-in `GITHUB_TOKEN` (no extra secrets). Tagging depends on the trigger:

- **Push to `main`** touching image-relevant paths (the four source projects, `AlfenHub.sln`, `Dockerfile`, `.dockerignore`) → `:unstable`. Changes to tests, docs or CI config alone do not build. A new source project must be added to the workflow's `paths` list.
- **`workflow_dispatch`** → `:unstable`.
- **Published GitHub release** → `:<semver>` + `:latest`. `latest` is only ever moved by a release.

Configuration lives in `AlfenHub/appsettings.json` (committed defaults, empty hosts) and `appsettings.development.json` (local overrides, gitignored values). Both are copied to output on build. Environment is selected via `DOTNET_ENVIRONMENT` (`development` set in `launchSettings.json`).

## Architecture

Four projects plus tests, wired in `Program.cs` (`WebApplication.CreateBuilder`): the host registers `Worker`, then `AddApplication()` (MediatR + the polling service + the control buffer + the dashboard broadcaster) and `AddInfrastructure(configuration)` (the Modbus and KNX adapters), binds `ChargerPollingOptions`/`DashboardOptions`, points Kestrel at the dashboard port (only when enabled) and calls `app.MapDashboard()`. **MediatR** lives at the application layer and is the spine connecting the adapters and the dashboard — there are no direct calls between the Modbus, KNX and web sides.

- **`AlfenHub.Domain`** — the `Charging` bounded context. `Charger` aggregate root (station status **and** product-identification: name, serial, firmware, platform, clock, uptime, …), `Socket` entity, value objects (`ElectricCurrent`, `Voltage`, `Power`, `Energy`, `Frequency`, `PowerFactor`, `Temperature`, `SocketId`, `MaxCurrentSetpoint`), `Mode3State` + `MeterType` enums, the `ChargerStateRefreshed` domain event, and the `IChargerGateway` repository port. `EnergyMeasurements` carries the full per-phase (L1/L2/L3) + summed measurement set. No MediatR / FluentModbus / Knx.Falcon references.
- **`AlfenHub.Application`** — `ChargerPollingService` (the loop), the `IChargerOutput` port (one implementation per output; several run side by side), the `IChargerControlBuffer` (replaces the old shared-mutable bridge), MediatR commands/notifications and handlers, `MediatRDomainEventDispatcher` (republishes domain events as MediatR notifications so the domain stays messaging-free), and the **`Dashboard/`** projection: `DashboardOptions`, `DashboardSnapshot` (+ `SocketDto`, with the `FromCharger` mapper), `IChargerSnapshotBroadcaster`/`ChargerSnapshotBroadcaster` (in-memory SSE pub/sub) and `ChargerStateRefreshedDashboardHandler`.
- **`AlfenHub.Infrastructure`** — `AlfenModbusGateway : IChargerGateway` (Modbus TCP, register decode/encode in `ModbusRegisterExtensions`, constants in `AlfenModbusConstants`) and `KnxBuildingBus : IChargerOutput` (Falcon `KnxBus`, capability↔group-address maps, byte encoding in `KnxReadingEncoder`, the diff/last-sent buffer). The MQTT output lives in the `Mqtt/` folder (see below). The options classes (`AlfenModbusOptions`, `KnxOptions`, `MqttOptions`) live here.
- **`AlfenHub`** — host / composition root (ASP.NET Core `Microsoft.NET.Sdk.Web`): `Worker`, `Program.cs`, `appsettings*.json`, `Dashboard/DashboardEndpoints.cs` (`MapDashboard()` — static files + the `/events` SSE endpoint) and `wwwroot/index.html` (the self-contained dashboard page with a day/night toggle).

### Data flow (charger → KNX)

1. `Worker.ExecuteAsync` runs `ChargerPollingService.RunAsync` — a single long-lived loop (`ChargerPollingOptions.PollInterval`, ~1s).
2. Each tick: re-apply any pending setpoints via `IChargerGateway.WriteMaxCurrentAsync`, then read a fresh `Charger` snapshot via `IChargerGateway.GetAsync` (the `AlfenModbusGateway` reconnects lazily). Modbus I/O goes through `AlfenModbusGateway.InvokeAsync`, which on a transport-level failure (`TimeoutException`/`IOException`/`SocketException`/`ObjectDisposedException`/`InvalidOperationException`) tears the `ModbusTcpClient` down and replaces it with a fresh one (`ResetClient`) so the next tick reconnects from scratch. A mere `Disconnect()` is not enough: FluentModbus's `IsConnected` reads the disposed socket's `Connected`, which can report a stale `true`, so `EnsureConnectedAsync` would short-circuit and every subsequent transaction would hit the disposed `NetworkStream` with `ObjectDisposedException` — wedging the loop forever. A brand-new client reports `IsConnected == false` unambiguously, guaranteeing the reconnect. `ModbusException` (a valid protocol response) is left uncaught. The thrown exception is still logged by the polling loop.
3. Building the `Charger` raises a `ChargerStateRefreshed` domain event; `MediatRDomainEventDispatcher` publishes it as a `ChargerStateRefreshedNotification`.
4. `ChargerStateRefreshedNotificationHandler` receives it and hands the snapshot to every registered `IChargerOutput` whose `IsEnabled` is true, each in its own try/catch (one failing output never stops another, nor the dashboard handler). `KnxBuildingBus` diffs the readings against its buffer and sends only **changed** values to the bus.

### Data flow (charger → web dashboard)

1. The same `ChargerStateRefreshedNotification` (see above) is also handled by `ChargerStateRefreshedDashboardHandler`.
2. If `DashboardOptions.Enabled`, it projects the `Charger` into a flat `DashboardSnapshot` via `DashboardSnapshot.FromCharger` (units normalised: A/V/W/Hz/°C, energy → kWh; `Outputs` holds one `OutputStatusDto` — name, enabled, connected — per registered `IChargerOutput`, which the page shows as one three-state pill each: disabled / connecting… / connected. Known limit: the status travels with the snapshot, so while the charger is unreachable the pills keep their last value), serializes it (web/camelCase JSON) and publishes it to `IChargerSnapshotBroadcaster`.
3. The broadcaster fans the JSON out to every connected SSE client (drop-oldest bounded channel per client, plus a `Latest` cache).
4. `GET /events` (in `DashboardEndpoints`) streams `data: <json>` frames; `wwwroot/index.html` consumes them via `EventSource` and re-renders. The page is **read-only** — it only reads `/events`, never writes back.

> **Maintenance rule:** when new data is read from the charger (new Modbus registers / new domain fields), the web dashboard MUST be updated to surface it — extend `DashboardSnapshot`/`SocketDto`, the `FromCharger` mapper, and `wwwroot/index.html` in the **same change**.

### MQTT output (`AlfenHub.Infrastructure/Mqtt/`)

The MQTT output follows the shared MQTT contract in `docs/epics/2026-12-22-mqtt-home-assistant.md` (sections 5 and 6). It is off by default (`MqttOptions.Enabled`), the `MqttOptions` section may be absent, and it runs side by side with KNX.

- **MQTT never blocks the poll loop.** `MqttOutput : IChargerOutput` only stores the snapshot and its arrival time (one slot, newest wins) and sets a `WakeSignal`; `PublishAsync` completes synchronously. All network work happens in `MqttPublisherService` (a `BackgroundService` registered by `AddInfrastructure`).
- **`MqttPublisherService`** owns the connection: connect with the last will (`P/status` = `offline`, retained, QoS 1) and a clean session, run one `MqttSession` per connection, reconnect with `MqttBackoff` (1, 2, 4 … 30 s), and on shutdown publish `offline` and disconnect (bounded by a 5 s timeout, never throws). Disabled: nothing happens. Enabled without `Host`, or with an unreadable `CaCertificatePath`: exactly one error, then nothing.
- **`MqttSession`** is what the hub does on one connection. It has no loop, timer or thread of its own — the service calls `StartAsync` / `HandleMessageAsync` / `TickAsync` / `StopAsync` one at a time (inbound messages are queued by the service and handled on its loop) — so the contract's behaviour is tested with a fake connection and a fake clock. A new session per connect means "already sent" state starts from scratch after every reconnect.
- **`MqttEntityCatalog`** is the one table of every entity (key, platform, name, unit, classes, enabled-by-default, diagnostic, and how to read and round the value). The state JSON and the discovery payload are both built from it, so they cannot drift apart: component key = state JSON key = the `<key>` in `set/<key>`. Keys are `station_<name>` / `socket<n>_<name>`. Socket 2 rows exist only when the station reports two sockets (`MqttEntityCatalog.SocketCount`, from register 1105); if its read failed its values are `null`. **When new data is read from the charger and it means something to a user, add a catalogue row** (adding a key is not breaking). Values that change every second by nature (uptime, station clock, meter timestamp, setpoint valid time) stay out.
- **`ChargerStateJson.Build`** is the pure `Charger` → `P/charger/state` function: flat object, fixed key order, numbers already rounded to what the unit deserves (whole W/V/VA/var/varh/°C, 3 decimals for kWh, 1 for A/Hz, 2 for power factor — round after widening to `double`), `null` written out for unknown, the charging state as text (`Mode3StateNames`, public option values) and as `_code`.
- **Publish rules** live in two pure functions the session calls on every tick: `SourceAvailability.IsOnline` (`P/charger/availability` is `offline` from start-up until the first successful poll and 10 s after the last one — the MQTT side times the snapshots itself, no event from the poll loop) and `StatePublishPolicy.ShouldPublish` (when the JSON text differs, at most once per `MinPublishInterval`, at least once per `HeartbeatInterval`, never while the source is offline). State is retained QoS 0; availability and status retained QoS 1.
- **Discovery** (`DiscoveryPayloadBuilder`, pure): Home Assistant device-based discovery, one message on `<DiscoveryPrefix>/device/<device id>/config`, QoS 1, **not retained**. Sent once the first reading is in (serial/model are known only then), again 1–5 s (random) after Home Assistant's birth message on `<DiscoveryPrefix>/status`, again when the `DiscoveryInput` changes (device information, socket count, max-current limit), and after every reconnect. After every discovery message the session republishes status, availability and state. `unique_id` = `<device id>_<key>` and never changes; **the hub never sets entity ids** (no `default_entity_id` / `object_id`); the device id holds no serial number. Entity names get a "Socket 1 " / "Socket 2 " prefix only on a two-socket station. Binary sensors use `payload_on`/`payload_off` = `True`/`False` (how a template renders JSON booleans; `null` renders `None` = unknown); plain integer sensors carry `suggested_display_precision: 0` so `null` shows as unknown. `o.sw` is `HubInfo.Current.Version` (the assembly's informational version, stamped by the build).
- **`IMqttConnection`** is the hub's own small client interface; **`MqttNetConnection` is the only class that references MQTTnet**. Everything else is tested against `FakeMqttConnection`. No test needs a broker.
- **TLS:** the broker certificate is always checked (`MqttCertificates.IsTrusted`): against the system store, or against the CA in `CaCertificatePath`; the host name is checked in both cases; only `AllowUntrustedCertificates` skips the check (with a warning). `MqttSecurityCheck` yields one start-up warning for a password sent unencrypted to another machine ("own machine" = `localhost`, loopback addresses, `host.docker.internal`; fixed by the contract).
- **The password is never logged.** Connection settings are logged through `MqttConnectSettings.ToString()`, which leaves it out.
- `MqttTopics` derives every topic and the device id (`<TopicPrefix>_charger`) from the options. Topics, JSON keys, option values and unique ids are a **public interface**: renaming one is a breaking change and needs a major version; adding a key is not.
- Time comes from the injected `TimeProvider` everywhere in this folder (tests use `FakeTimeProvider`).

### Data flow (KNX → charger)

1. `KnxBuildingBus` subscribes to `GroupMessageReceived` on the KNX bus (on every (re)connect; a stale bus is unsubscribed and disposed before it is replaced).
2. `ValueRead` → answered directly from its own buffer (no MediatR round-trip) with a proper **`GroupValue_Response`** (`RespondGroupValueAsync`), not a spontaneous `GroupValue_Write`. `ValueWrite` → mapped to a capability string.
3. For `Socket1.SlaveMaxCurrent`, it decodes the float (reversing byte order) and sends a `SetSocketMaxCurrentCommand` via MediatR `ISender`.
4. `SetSocketMaxCurrentCommandHandler` stores the setpoint in `IChargerControlBuffer` — unless it is negative or above the max-current limit (see below). The polling loop re-asserts it to register 1210 on every tick.

### Data flow (MQTT → charger) and the max-current limit

1. `MqttSession.StartAsync` subscribes to `P/charger/set/+` (QoS 1, clean session) on every connect. The one command is `socket<n>_slave_max_current` (socket 2 only on a two-socket station).
2. `MqttSession.HandleCommandAsync` rejects — one warning each, nothing changed, nothing queued — a **retained** message, an unknown key, any command while the source is offline (`SourceAvailability`), a command while there is no limit, and a payload `MaxCurrentCommandParser.Parse` rejects (invariant culture, a decimal point; not a number / NaN / infinity / below 0 / above the limit). It never throws for a bad message; payloads are cut and stripped of control characters before they are logged.
3. A valid command takes **the same path as a KNX write**: `SetSocketMaxCurrentCommand` through `ISender` → the handler → `IChargerControlBuffer` → the poll loop. Every valid command is forwarded, also a repeated one. The number's state is the setpoint read back from the charger (`socket<n>_slave_max_current` in the state JSON), never optimistic.

**`IMaxCurrentLimit`** (`AlfenHub.Application/Control/`, implementation `MaxCurrentLimit`) is the single upper bound for every output: the option `AlfenModbusOptions:MaxCurrent` (`ChargerControlOptions`) when set and usable, otherwise the station's maximum current (register 1100-1101) from the **first reading that carries one**, kept until the hub restarts. `ChargerPollingService` calls `Observe(charger)` before dispatching the reading, so the outputs see the limit with the first snapshot. It is the number's `max` in discovery **and** what `SetSocketMaxCurrentCommandHandler` enforces (compared as `float`), so the two cannot disagree. No usable value: one warning naming `AlfenModbusOptions__MaxCurrent`, the MQTT number is not announced and MQTT commands are rejected; a KNX write is then accepted as before (only negatives rejected).

**Shutdown:** `KnxBuildingBus` is `IAsyncDisposable`; the DI container disposes it on host shutdown (after the hosted `Worker` has stopped — `Program.cs` uses `await app.RunAsync()`, which disposes the container asynchronously). `DisposeAsync` cancels inbound message handling, unsubscribes, and disposes the Falcon `KnxBus`, which closes the tunnel so the KNX/IP interface frees its tunnel slot immediately. The close is bounded by a 5 s timeout and never throws. Keep it async-only: a synchronous container dispose would throw for an `IAsyncDisposable`-only singleton.

The **`IChargerControlBuffer`** replaces the old `AlfenModbusClient.SocketWritableData` shared-mutable singleton. It **retains** the latest setpoint per socket (rather than draining it) because an Alfen charger falls back to its safe current once the Modbus max-current validity time elapses, so the loop must re-write it each cycle.

### Capability strings

Both directions key on dotted **capability strings** — the contract between charger readings and KNX group addresses. Station-level readings are keyed `Station.{name}` (e.g. `Station.Temperature`); per-socket readings `Socket{id}.{name}` (e.g. `Socket1.RealPowerSum`, `Socket2.CurrentSum`). Identity **strings** (name/serial/firmware/…) are deliberately **not** exposed to KNX — they appear on the dashboard only.

- In `appsettings.json` under `KnxOptions.ReadGroupAddresses` / `WriteGroupAddresses`, each capability maps to a KNX group address. **An empty group address means that capability is skipped** (see `KnxOptionsExtensions.GetReadGroupAddressesFromOptions`). The committed file lists every capability with an empty address.
- Capability suffixes live in `KnxCapabilities` (`StationNames` / `SocketNames`, with `ForStation`/`ForSocket` builders); `KnxReadingEncoder.Encode` emits the station block then every socket. The only **writable** capability is `Socket1.SlaveMaxCurrent`.
- `KnxReadingEncoder` produces **wire-order (big-endian) DPT payloads** via `KnxDpt`: DPT 14 (4-byte float) for analog values, energies as DPT 13 (4-byte signed) in their KNX base units (Wh / VAh / VARh — matching Home Assistant's `active_energy` / `apparent_energy` / `reactive_energy` types), 1-byte (DPT 5) for counts/enums/booleans, DPT 13 (4-byte signed) seconds for durations, DPT 8 for the time-zone offset and DPT 19 for the station clock. `KnxBuildingBus.SendValuesAsync` writes these bytes verbatim (no byte reversal); inbound writes still reverse to decode the float.

### Modbus register decoding

`AlfenModbusGateway.GetAsync` reads the **product-identification** block (slave 200, regs 100-178) and the **station-status** block (slave 200, regs 1100-1105), then per socket reads the **energy-measurement** (regs 300-425) and **status/transaction** (regs 1200-1215) blocks. Block addresses/counts are constants in `AlfenModbusConstants` (counts derived from start/end). `ReadRegistersAsync` splits a block into requests of ≤ 125 registers (the Modbus function-3 limit — the 126-register energy block is read as 125 + 1) and concatenates them. `ModbusRegisterExtensions.GetSection` slices a block by absolute register address, and `ToFloat`/`ToDouble`/`ToUshort`/`ToShort`/`ToMode3State`/`ToTimespan`/`ToULong`/`ToMilliseconds`/`ToAsciiString` decode the Alfen word/byte ordering. Register numbers, datatypes and counts come from the Alfen Modbus TCP/IP spec (NG9xx v2.3). The **SCN** register block (1400-1431) is intentionally not read.

**Unknown stays unknown.** A register the charger reports as unavailable is never decoded to `0`: `ToFloat`/`ToDouble` return `null` for NaN (and any non-finite value), and `ToMode3State` returns `null` for a string it does not know (not `F`). `ModbusQuantityExtensions` (`ToVoltage`/`ToElectricCurrent`/`ToPower`/`ToEnergy`/…) carry that into nullable value objects, so the NaN-capable members of `EnergyMeasurements`, `ChargingStatus`, `MaxCurrentSetpoint.Current` and the two station values on `Charger` are nullable. Every consumer must respect it: `KnxReadingEncoder` emits no reading for a `null` (no telegram; the bus buffer keeps the last known value), `DashboardSnapshot` carries `null` and the page shows "—". `AlfenModbusGateway.MapCharger`/`MapSocket` are `internal static` so the mapping is unit-tested from raw register blocks.

**Socket 2** is read only when the station status reports ≥ 2 sockets; the read is guarded so a single-socket station that rejects slave address 2 falls back to one socket. Note the spec correction baked into the decode: the Modbus-slave max-current **setpoint** is regs 1210-1211 (FLOAT32) while its **remaining valid time** is regs 1208-1209 (UNSIGNED32, s). The setpoint is also the write target (`ModbusSlaveMaxCurrentRegister` = 1210).

## Conventions

- Each non-domain layer exposes one DI entry point: `AddApplication()` and `AddInfrastructure(configuration)` in `Extensions/ServiceCollectionExtensions.cs`. New cross-adapter communication goes through a MediatR command/notification or a domain port, never a direct dependency.
- An output is an `IChargerOutput` registered in `AddInfrastructure`. Every output is optional and off by default, the hub must start with any output's configuration section absent (`KnxOptions` defaults its dictionaries to empty), and MediatR scans the Application assembly only — so an output is called through the port by the existing handler, never as its own notification handler in Infrastructure.
- The domain raises plain `IDomainEvent`s; the application bridges them onto MediatR. Keep the domain free of MediatR / FluentModbus / Knx.Falcon.
- Options classes (`AlfenModbusOptions`, `KnxOptions`, `MqttOptions`) bind from the config section named after the class (`configuration.GetSection(nameof(...))`); `ChargerPollingOptions` and `ChargerControlOptions` bind from the `AlfenModbusOptions` section in `Program.cs` (they share it: keys `PollInterval` and `MaxCurrent`). `DashboardOptions` binds from its own section in `Program.cs` (the host needs its value pre-build to decide whether to bind Kestrel).
- Most types are `internal`; the test project sees application and infrastructure internals via `InternalsVisibleTo`. There is no mocking library: tests use hand-written fakes (`AlfenHub.Tests/TestData/`).
