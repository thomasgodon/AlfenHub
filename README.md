# AlfenHub
Alfen charger modbus hub

A .NET 10 worker that reads an Alfen EV charger over Modbus TCP and offers its values, and
control of its max charging current, to:

- **Home Assistant over MQTT**, with automatic discovery: one device, ready-made entities
  for every value the charger has (see [Home Assistant over MQTT](#home-assistant-over-mqtt)).
  This is the default output: it is on, and only needs the host of your broker;
- a **KNX** bus, through group addresses you map yourself. Optional, off by default;
- a read-only **web dashboard** on port 8080 (on by default).

The outputs run side by side.

## Architecture

The solution follows a clean DDD / layered structure with a single `Charging` bounded
context and its infrastructure adapters:

| Project | Responsibility |
|---|---|
| `AlfenHub.Domain` | The `Charger` aggregate, `Socket` entity, value objects (`ElectricCurrent`, `Power`, …), domain events and the `IChargerGateway` port. No external dependencies. |
| `AlfenHub.Application` | Use cases & orchestration: the polling loop (`ChargerPollingService`), MediatR commands/notifications, the `IChargerOutput` port (one implementation per output), the `IChargerControlBuffer` and the max-current limit (`IMaxCurrentLimit`). |
| `AlfenHub.Infrastructure` | The adapters: `AlfenModbusGateway` (Modbus TCP), `KnxBuildingBus` (KNX/IP) and the MQTT output (`Mqtt/`), plus register decoding, KNX encoding and the MQTT entity catalogue. |
| `AlfenHub` | Host / composition root: `Worker`, `Program.cs`, `appsettings.json`, the dashboard page. |
| `AlfenHub.Tests` | xUnit tests for the domain, the application and the infrastructure (no broker, bus or charger needed). |

Dependency direction is Domain ← Application ← Infrastructure ← Host. The outputs never
talk to the Modbus side directly: charger state flows out as a MediatR notification that is
handed to every enabled output, and an inbound KNX write or MQTT command flows back as a
`SetSocketMaxCurrentCommand` that the polling loop re-applies to the charger. MQTT never
holds up the polling loop: it only takes the latest snapshot, and a background service does
the network work.

Every readable register in the Alfen Modbus TCP/IP spec (product identification, station
status and the full per-phase socket measurement + status set, for **both sockets**; the
SCN block is excluded) is surfaced on the web dashboard, published over MQTT (every value
is a key in the state JSON and an entity in Home Assistant) and, where a group address is
configured, published to KNX with an appropriate datapoint type. KNX read capabilities are
keyed `Station.{name}` / `Socket{id}.{name}` under `KnxOptions.ReadGroupAddresses` in
`appsettings.json` — an empty address skips that capability. Identity strings (name, serial,
firmware, …) are on the dashboard and on MQTT, not on KNX.

A value the charger reports as "not available" stays unknown everywhere: no KNX telegram,
`null` over MQTT (`unknown` in Home Assistant), "—" on the dashboard. It is never sent as `0`.

## Running in Docker

Images are published to GitHub Container Registry on every GitHub release, for
`linux/amd64` and `linux/arm64` (a Raspberry Pi):

```bash
docker pull ghcr.io/thomasgodon/alfenhub:latest
```

Configuration is supplied at runtime via environment variables (the image ships only
empty-host defaults). Variables map to config keys using .NET's `__` section separator:

| Env var | Description | Example |
|---|---|---|
| `AlfenModbusOptions__Host` | Alfen charger host name or IP | `charger.example.lan` |
| `AlfenModbusOptions__Port` | Modbus TCP port | `502` (default) |
| `AlfenModbusOptions__MaxCurrent` | Upper limit, in A, for the max-current setpoint, on every output. Not set: the station's own maximum current | `16` |
| `MqttOptions__Host` | MQTT broker host name or IP. All the MQTT output needs | `mqtt.example.com` |
| `MqttOptions__Enabled` | Switch for the MQTT output. Set to `false` if you do not use MQTT | `true` (default) |
| `MqttOptions__…` | The other MQTT options: see [Options](#options) | |
| `KnxOptions__Enabled` | Enable the KNX output | `false` (default) |
| `KnxOptions__Host` | KNX/IP gateway host name or IP | `knx.example.lan` |
| `DashboardOptions__Enabled` | Serve the read-only web dashboard | `true` (default) |
| `DashboardOptions__Port` | Dashboard listen port | `8080` (default) |
| `DOTNET_ENVIRONMENT` | Hosting environment | `Production` (default) |

> The dashboard listens on `DashboardOptions__Port` (logged at startup as
> `Dashboard listening on http://*:<port>`). If you change it, update the published `-p`
> mapping (`docker run`) / `ports` (compose) and the `EXPOSE` to match — otherwise the
> container listens on one port while traffic is forwarded to another and the dashboard
> won't be reachable.

```bash
docker run -d --name alfenhub -p 8080:8080 \
  -e AlfenModbusOptions__Host=charger.example.lan \
  -e MqttOptions__Host=mqtt.example.com \
  ghcr.io/thomasgodon/alfenhub:latest
```

> Without `MqttOptions__Host` the hub logs one warning at start-up and runs without MQTT
> (the dashboard shows the output greyed, as *not configured*). Set `MqttOptions__Enabled=false`
> to silence it and to take the output off the dashboard.
>
> For KNX add `-e KnxOptions__Enabled=true -e KnxOptions__Host=knx.example.lan`. The KNX
> group-address mappings come from the baked `appsettings.json`; override individual keys
> with `KnxOptions__...` env vars as needed.

The dashboard shows the hub's own version next to its name, and in its header what the hub is
connected to:

- **Modbus**, the charger: *connected* when the last poll was answered, otherwise greyed, *not
  connected*.
- **One pill per output that is switched on** (KNX, MQTT): *connected*, or greyed with
  *connecting…*, or greyed with *not configured* (MQTT switched on without a broker host). An
  output that is switched off is not shown at all.

The page asks the hub for this every 3 s (`GET /api/status`), apart from the readings, so the
pills stay true while the charger is unreachable; when the hub itself does not answer they
say *unknown*. The answer holds names and yes/no values only, no host name and no credential:

```json
{"source":{"name":"Modbus","connected":true},"outputs":[{"name":"MQTT","configured":true,"connected":true}]}
```

### Health check

The image has a Docker health check, so `docker ps` and tools such as Dockhand or Portainer show the
container as *healthy* or *unhealthy*. Every 30 s it runs the hub's own probe
(`dotnet AlfenHub.dll --healthcheck`), which asks `GET /health` on the dashboard port: 200 `healthy`,
or 503 with the name of the loop that stalled.

- **Healthy** means that the hub answers and that its polling loop moved in the last 2 minutes (or three
  times its normal pause, if that is longer).
- **Something that is offline does not make the hub unhealthy.** The dashboard shows that. It is on
  purpose: a reverse proxy such as Traefik does not route to an unhealthy container, and the
  dashboard would be gone just when you need it.
- With `DashboardOptions__Enabled=false` there is no port to ask, and the check always passes.
- Docker only reports the state; it does not restart an unhealthy container by itself.

### docker compose

A `docker-compose.yml` is provided. Edit the `environment` block (Alfen host, MQTT and KNX
settings, group-address mappings) then:

```bash
docker compose up -d        # pull + run in the background
docker compose logs -f      # follow logs
docker compose down         # stop and remove
```

By default it pulls `ghcr.io/thomasgodon/alfenhub:latest`. To build from source
instead, uncomment the `build` block (and comment out `image`) in the compose file.

## Home Assistant over MQTT

MQTT is the hub's default output: give it the host of your broker (`MqttOptions__Host`) and
Home Assistant finds the charger by itself: one device, "Alfen charger", with an entity for
every value the charger has — power, energy, the charging state, voltages and currents per
phase, and so on — and a number that sets the max charging current. Nothing has to be
configured in Home Assistant beyond its MQTT integration.

**Requirements**

- An MQTT broker (for example Mosquitto) that Home Assistant's MQTT integration is connected to.
- **Home Assistant 2024.11 or newer.** The hub uses device-based discovery (one message for
  the whole device), which older versions do not understand. With an older version, the state
  and command topics below still work with manually configured MQTT entities.

### Options

Section `MqttOptions`; as environment variables `MqttOptions__<Key>`.

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | switch for the whole MQTT output |
| `Host` | none | broker host. Without it the hub logs one warning and runs without MQTT |
| `Port` | `1883`, or `8883` when `UseTls` is on | |
| `Username`, `Password` | none | the password is never logged |
| `UseTls` | `false` | encrypt the connection; the broker's certificate is always checked |
| `CaCertificatePath` | none | a private CA to trust (PEM or DER), for a broker with a self-signed certificate |
| `AllowUntrustedCertificates` | `false` | last resort: encrypts, but no longer proves who the broker is |
| `ClientId` | the topic prefix | must be unique on the broker |
| `TopicPrefix` | `alfenhub` | first part of every topic, and of the device id |
| `DiscoveryEnabled` | `true` | publish Home Assistant discovery |
| `DiscoveryPrefix` | `homeassistant` | Home Assistant's discovery prefix |
| `MinPublishInterval` | `00:00:01` | never publish state more often than this |
| `HeartbeatInterval` | `00:01:00` | publish state at least this often |

And in the `AlfenModbusOptions` section:

| Key | Default | Meaning |
|---|---|---|
| `MaxCurrent` | not set: the station's maximum current | upper limit, in A, for the max-current setpoint, on every output (MQTT and KNX) |

> **A test or development instance needs its own `TopicPrefix` and `ClientId`.** With the
> default prefix on the broker of a running installation it would publish its values into the
> real entities, and two clients with the same id throw each other off the broker.

### Layout A: the broker runs on the same host

No TLS; the password never leaves the machine. The hub uses the host's network, so
`localhost` is the host.

```yaml
services:
  alfenhub:
    image: ghcr.io/thomasgodon/alfenhub:latest
    container_name: alfenhub
    restart: unless-stopped
    network_mode: host                 # the dashboard is on the host's port 8080
    environment:
      AlfenModbusOptions__Host: "charger.example.lan"
      # AlfenModbusOptions__MaxCurrent: "16"   # only to go below the station's own maximum

      MqttOptions__Host: "localhost"
      MqttOptions__Username: "alfenhub"
      MqttOptions__Password: "${ALFENHUB_MQTT_PASSWORD}"   # from an .env file, not from git
```

### Layout B: the broker runs elsewhere

TLS, for example a broker behind a TLS-terminating reverse proxy. The port defaults to 8883.

```yaml
services:
  alfenhub:
    image: ghcr.io/thomasgodon/alfenhub:latest
    container_name: alfenhub
    restart: unless-stopped
    ports:
      - "8080:8080"                    # dashboard
    environment:
      AlfenModbusOptions__Host: "charger.example.lan"

      MqttOptions__Host: "mqtt.example.com"
      MqttOptions__UseTls: "true"
      MqttOptions__Username: "alfenhub"
      MqttOptions__Password: "${ALFENHUB_MQTT_PASSWORD}"

      # Only for a broker whose certificate comes from a private CA:
      # MqttOptions__CaCertificatePath: "/certs/ca.crt"
    # volumes:
    #   - ./certs/ca.crt:/certs/ca.crt:ro
```

A second charger is a second service with its own `AlfenModbusOptions__Host`,
`MqttOptions__TopicPrefix` and `MqttOptions__ClientId`, for example `alfenhub2` for both. It
becomes a second device in Home Assistant.

**Passwords and TLS.** Without TLS, the user name and password cross the network as plain
text: anybody on that network can read them and then send commands to the broker. So the hub
logs one warning at start-up when a password is configured, TLS is off and the broker is not
on the hub's own machine. "Own machine" means `localhost`, a loopback address (`127.x.x.x`,
`::1`) or `host.docker.internal` — nothing else. A broker in the same compose project that is
reached by its service name also stays on the host, but the hub cannot see that, so it logs
the warning once; that one is harmless.

With TLS the broker's certificate is always checked, including its host name: against the
system's certificate store, or against the CA in `CaCertificatePath`.
`AllowUntrustedCertificates` switches the check off (with a warning); the connection is then
still encrypted but could be anybody's.

### Topics

With the default `TopicPrefix` (`alfenhub`) and `DiscoveryPrefix` (`homeassistant`):

| Topic | Payload | QoS, retained |
|---|---|---|
| `alfenhub/status` | `online` / `offline`: the hub itself. `offline` is also the last will | 1, retained |
| `alfenhub/charger/availability` | `online` / `offline`: whether the charger answers. `offline` from start-up until the first reading, and 10 s after the last one | 1, retained |
| `alfenhub/charger/state` | one flat JSON object with every value (below) | 0, retained |
| `alfenhub/charger/set/<key>` | a command (below) | 1, **not** retained |
| `homeassistant/device/alfenhub_charger/config` | Home Assistant discovery | 1, not retained |

The state is published when something changed, at most once per `MinPublishInterval` and at
least once per `HeartbeatInterval`. Values that tick every second by nature (marked "ticks"
in the table below) do not count as a change: they are in every message, but never cause
one, so an idle charger sends one message a minute. Nothing is published to the state topic
while the charger is unreachable; the entities are then `unavailable` in Home Assistant, and
also when the hub stops or loses its connection.

Discovery is sent after the first reading, again a few seconds after Home Assistant starts
(its birth message on `homeassistant/status`), when the charger's device information changes
(a firmware update), and after every reconnect. It is not retained, so an entity you delete
in Home Assistant does not come back by itself until one of those moments.

> **Public interface.** The topics, the JSON keys, the charging state and meter type values
> and the unique ids (`<TopicPrefix>_charger_<key>`) are what automations are built on. Renaming one is a
> breaking change and needs a new major version of the hub; adding a key is not. The hub never
> sets entity ids: Home Assistant derives them from the device and entity names, and you are
> free to rename them.

### The state JSON

Keys are `station_<name>` and `socket1_<name>`. A two-socket station also has every
`socket1_…` key as `socket2_…`, and its entity names get a "Socket 1" / "Socket 2" prefix.
A value the hub does not know is `null`.

"On" = the entity is enabled by default in Home Assistant; the others are offered but
disabled (enable them on the device page). "Diag." = shown under Diagnostic.

**Every value the hub reads from the charger is in this table**: 13 for the station and 58
per socket.

| Key | Entity | Unit, decimals | On | Diag. |
|---|---|---|---|---|
| `socket1_real_power_sum` | Charging power | W, 0 | yes | |
| `socket1_real_energy_delivered_sum` | Energy delivered (total; fits the energy dashboard) | kWh, 3 | yes | |
| `socket1_mode3_state` | Charging state (text, see below) | | yes | |
| `socket1_slave_max_current` | Max current (number; the setpoint the charger holds) | A, 1 | yes | |
| `socket1_actual_applied_max_current` | Applied max current (what the charger really allows) | A, 1 | yes | |
| `socket1_current_sum` | Current sum | A, 1 | yes | |
| `socket1_power_factor_sum` | Power factor | 2 | yes | |
| `socket1_frequency` | Frequency | Hz, 1 | yes | |
| `socket1_apparent_power_sum` | Apparent power | VA, 0 | | |
| `socket1_reactive_power_sum` | Reactive power | var, 0 | | |
| `socket1_real_energy_consumed_sum` | Energy consumed | kWh, 3 | | |
| `socket1_reactive_energy_sum` | Reactive energy | varh, 0 | | |
| `socket1_voltage_l1`, `_l2`, `_l3` | Voltage L1, L2, L3 (phase to neutral) | V, 0 | yes | |
| `socket1_current_l1`, `_l2`, `_l3` | Current L1, L2, L3 | A, 1 | yes | |
| `socket1_real_power_l1`, `_l2`, `_l3` | Power L1, L2, L3 | W, 0 | yes | |
| `socket1_charge_phases` | Charging phases (1 or 3) | | yes | |
| `socket1_voltage_l1_l2`, `_l2_l3`, `_l3_l1` | Voltage L1-L2, L2-L3, L3-L1 (phase to phase) | V, 0 | | |
| `socket1_current_n` | Current N (neutral) | A, 1 | | |
| `socket1_power_factor_l1`, `_l2`, `_l3` | Power factor L1, L2, L3 | 2 | | |
| `socket1_apparent_power_l1`, `_l2`, `_l3` | Apparent power L1, L2, L3 | VA, 0 | | |
| `socket1_reactive_power_l1`, `_l2`, `_l3` | Reactive power L1, L2, L3 | var, 0 | | |
| `socket1_real_energy_delivered_l1`, `_l2`, `_l3` | Energy delivered L1, L2, L3 | kWh, 3 | | |
| `socket1_real_energy_consumed_l1`, `_l2`, `_l3` | Energy consumed L1, L2, L3 | kWh, 3 | | |
| `socket1_apparent_energy_sum`, `_l1`, `_l2`, `_l3` | Apparent energy, and L1, L2, L3 | VAh, 0 | | |
| `socket1_reactive_energy_l1`, `_l2`, `_l3` | Reactive energy L1, L2, L3 | varh, 0 | | |
| `socket1_mode3_state_code` | Charging state code (1 to 9) | | | yes |
| `socket1_meter_state` | Meter state (the charger's bit mask: 1 initialised, 2 updated, 4 warning, 8 error) | | | yes |
| `socket1_meter_type` | Meter type: `rtu`, `tcp_ip`, `udp`, `p1` or `other` | | | yes |
| `socket1_meter_type_code` | Meter type code (0 to 4, in that order) | | | yes |
| `socket1_meter_last_value_age` | Meter value age: how long ago the meter last delivered a value (ticks) | s, 1 | | yes |
| `socket1_operative` | Operative (`true` / `false`) | | yes | yes |
| `socket1_safe_current` | Safe current (what the charger falls back to) | A, 1 | yes | yes |
| `socket1_slave_max_current_valid` | Max current setpoint valid (`true` while its valid time runs) | | yes | yes |
| `socket1_slave_max_current_valid_time` | Max current setpoint valid time: how long the charger still honours the setpoint (ticks). About 60 s while the hub holds a setpoint, `0` when the charger is on its safe current | s, 0 | | yes |
| `socket1_slave_max_current_accounted_for` | Max current setpoint in use (`true` / `false`) | | yes | yes |
| `station_temperature` | Controller temperature | °C, 0 | yes | yes |
| `station_active_max_current` | Station max current | A, 1 | yes | yes |
| `station_ocpp_state` | OCPP state: the charger's own number for its back-office connection, passed on unchanged | | | yes |
| `station_socket_count` | Number of sockets | | | yes |
| `station_modbus_table_version` | Modbus table version | | | yes |
| `station_uptime` | Uptime (ticks) | s, 0 | | yes |
| `station_time` | Station clock: the charger's own time with its UTC offset, for example `2026-06-26T14:30:00+02:00` (ticks) | | | yes |
| `station_time_zone_offset` | Time zone offset from UTC | min, 0 | | yes |
| `station_name`, `station_manufacturer`, `station_firmware_version`, `station_platform_type`, `station_serial_number` | Station name, Manufacturer, Firmware version, Platform type, Serial number (text) | | | yes |

- **"ticks"**: the value changes every second by nature. It is in every state message, but it
  does not cause one (see [Topics](#topics)): in Home Assistant it is as fresh as the last
  real change, and never older than `HeartbeatInterval` (one minute). The moment a setpoint
  expires is never late: `socket1_slave_max_current_valid` changes with it.
- **L2 and L3** are enabled by default on every station, because the hub cannot tell from the
  registers how the station is wired. On a single-phase station they are `unknown` (or 0);
  disable them on the device page.
- **Home Assistant applies "enabled by default" only the first time it sees an entity.** After
  an update of the hub that enables more of them, the entities Home Assistant already knew
  stay as they were: enable those once on the device page.

**Charging state** (`socket1_mode3_state`, and the same as a number in `_code`):

| Value | Code | IEC 61851 | Meaning |
|---|---|---|---|
| `disconnected` | 1 | A | no vehicle connected |
| `connected` | 2 | B1 | vehicle connected; the charger is not offering power yet |
| `waiting_for_vehicle` | 3 | B2 | the charger is ready; the vehicle is not asking for power (full, scheduled, …) |
| `waiting_for_charger` | 4 | C1 | the vehicle asks for power; the charger is not giving it (paused, max current below 6 A, …) |
| `charging` | 5 | C2 | charging |
| `waiting_for_charger_ventilation` | 6 | D1 | as `waiting_for_charger`, for a vehicle that requires ventilation |
| `charging_ventilation` | 7 | D2 | charging, for a vehicle that requires ventilation |
| `error` | 8 | E | error |
| `fault` | 9 | F | the charger is not available |

### Setting the max current

| | |
|---|---|
| Topic | `alfenhub/charger/set/socket1_slave_max_current` (`socket2_…` on a two-socket station) |
| Payload | a decimal number with a point, for example `16` or `16.5` |
| Range | 0 up to and including the limit; in Home Assistant the number has step 0.1 |
| State | `socket1_slave_max_current` in the state JSON: the setpoint read back from the charger |

- **The limit** is `AlfenModbusOptions__MaxCurrent` when it is set; otherwise the station's
  own maximum current, taken from the first reading after start-up and kept until the hub
  restarts. Set the option when the supply is smaller than the station's configuration. The
  same limit applies to a KNX write. If neither gives a usable value, the number is not
  offered, commands are rejected, and the hub logs one warning that names the option.
- **A value below 6 A pauses charging**; `0` is valid.
- **Rejected, with a warning in the log and no change:** a payload that is not a number
  (`abc`, empty, `16,5` with a comma, `NaN`), a value below 0 or above the limit, a
  **retained** message, and any command while the charger is unreachable
  (`alfenhub/charger/availability` is `offline`). A rejected command is not applied later.
- A command published while the hub was down or disconnected is **not** applied afterwards.
- **What the charger really applies** can be lower than the setpoint (load balancing, the
  cable, the vehicle). That is `socket1_actual_applied_max_current`.

**The charger only accepts a setpoint when it is set up for it** (with Alfen's ACE Service
Installer): the *Active Load Balancing* licence; under Load balancing → Active balancing the
data source "Energy Management System" (Modbus TCP/IP) in mode "Socket"; "Allow reading",
"Allow writing maximum currents" and "Enable sockets" switched on; and a safe current
configured. Without those the hub reads nothing, or the number changes nothing at the
charger.

**Two things to know**

- **A restart of the hub keeps the setpoint, as long as it is short.** The hub holds setpoints
  in memory only, but the charger still honours the last one for its validity time (about
  60 s). With its first reading after start-up the hub takes that setpoint over and goes on
  repeating it (one line in the log). When the hub was down for longer, the charger has
  fallen back to its safe current (`socket1_slave_max_current_valid_time` is `0`, and a
  paused vehicle may start charging) and stays there until the next command from KNX or
  MQTT; an automation can send the value again when `alfenhub/status` turns `online`.
- **The hub repeats the last setpoint for as long as it runs**, so the charger does not fall
  back. The other side of that: when Home Assistant or the broker stops while the hub keeps
  running, the last value stays in force.

Two-socket stations are supported (socket 2 gets its own entities and its own number) but
have not been tested on hardware yet.

### Example broker ACL (Mosquitto)

One broker user per hub, allowed only its own topics. Without this, the hub's password could
also send commands to other devices on the broker.

```
user alfenhub
topic readwrite alfenhub/#
topic write homeassistant/device/alfenhub_charger/config
topic read homeassistant/status
```

With another `TopicPrefix` or `DiscoveryPrefix` the three topics change with it.

### Coming from the KNX output

1. Give MQTT its broker (`MqttOptions__Host`; it is on by default). Both outputs run side by side.
2. Home Assistant creates the device. Compare the new entities with the KNX ones.
3. Let only one side send the max current. Both write the same setpoint and the last one wins.
4. Move automations and dashboards to the new entities, then set `KnxOptions__Enabled` to
   `false`.

What differs:

| | KNX output | MQTT output |
|---|---|---|
| Real energy | whole Wh (DPT 13) | kWh, 3 decimals |
| Power, apparent power, reactive power | unrounded float | whole W, VA, var |
| Current, voltage, frequency, power factor, temperature | unrounded float | 1, 0, 1, 2, 0 decimals |
| Charging state | one byte, 1 to 9 | text in `socket1_mode3_state`; the same number in `socket1_mode3_state_code` |
| Unknown value | no telegram; the last value stays | `null` (`unknown`) |
| Charger unreachable, or hub stopped | the last values stay | entities `unavailable`; commands rejected |
| Max current | accepted at any time, up to the limit | also rejected while the charger is unreachable; retained and missed commands are dropped |
| Update rate | every changed value, every poll, one telegram each | one message, at most one per second, at least one per minute |
| Uptime, station clock, meter timestamp, setpoint valid time | sent every second | in every message, but they do not cause one: at least once a minute |
| Meter timestamp | time since the last value | the same, as `socket1_meter_last_value_age` in s |
| Name, manufacturer, firmware, platform type, serial number | not sent | sent, as diagnostic text sensors and as the device information |
| Which values | the ones you give a group address | all of them; 24 enabled by default in Home Assistant |

**Changed for KNX users in the release that added MQTT:** a max-current write above the
limit is no longer applied; an unknown value is no longer sent as `0`; an error in one output
no longer stops the others or the dashboard.

**Changed in the release that made MQTT the default output:** `MqttOptions__Enabled` is `true`
unless you set it. A KNX-only installation without MQTT settings keeps working as before, and
logs one warning at start-up that `MqttOptions__Host` is empty; set `MqttOptions__Enabled` to
`false` to silence it.

## Releasing

`.github/workflows/docker.yml` runs the tests, builds the Docker image for `linux/amd64` and
`linux/arm64` and pushes it to `ghcr.io/thomasgodon/alfenhub`:

| Trigger | Tags | Version the hub reports |
|---|---|---|
| Push to `main` with code changes (source projects, `AlfenHub.sln`, `Directory.Build.props`, `Dockerfile`, `.dockerignore`) | `unstable` | `0.0.0-unstable.g<commit>` |
| Manual run (`workflow_dispatch`) | `unstable` | `0.0.0-unstable.g<commit>` |
| Published GitHub release | release version + `latest` | the release tag (`2.0.0` or `v2.0.0` → `2.0.0`) |

No image is published when a test fails. Changes to tests, docs or CI config alone do not
build an image. To run the bleeding-edge build, pull `ghcr.io/thomasgodon/alfenhub:unstable`.

The version is stamped into the hub at build time (`docker build --build-arg VERSION=…`); it
is shown on the dashboard and reported to Home Assistant as the origin's software version. A
local build reports `0.0.0-dev`.
