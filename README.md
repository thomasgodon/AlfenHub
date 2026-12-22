# AlfenHub
Alfen charger modbus hub

A .NET 10 worker that reads an Alfen EV charger over Modbus TCP and offers its values, and
control of its max charging current, to:

- **Home Assistant over MQTT**, with automatic discovery: one device, ready-made entities
  (see [Home Assistant over MQTT](#home-assistant-over-mqtt));
- a **KNX** bus, through group addresses you map yourself;
- a read-only **web dashboard** on port 8080.

Every output is optional and off by default (the dashboard is on). They run side by side.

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
SCN block is excluded) is surfaced on the web dashboard and, where a group address is
configured, published to KNX with an appropriate datapoint type. KNX read capabilities are
keyed `Station.{name}` / `Socket{id}.{name}` under `KnxOptions.ReadGroupAddresses` in
`appsettings.json` — an empty address skips that capability. Identity strings (name, serial,
firmware, …) are shown on the dashboard only.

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
| `KnxOptions__Enabled` | Enable the KNX output | `true` |
| `KnxOptions__Host` | KNX/IP gateway host name or IP | `knx.example.lan` |
| `MqttOptions__Enabled` | Enable the MQTT output | `true` |
| `MqttOptions__Host` | MQTT broker host name or IP | `mqtt.example.com` |
| `MqttOptions__…` | The other MQTT options: see [Options](#options) | |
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
  -e KnxOptions__Enabled=true \
  -e KnxOptions__Host=knx.example.lan \
  ghcr.io/thomasgodon/alfenhub:latest
```

> KNX group-address mappings come from the baked `appsettings.json`; override individual
> keys with `KnxOptions__...` env vars as needed.

The dashboard shows the hub's own version next to its name, and one pill per output:
disabled, connecting or connected. (The pills are refreshed with every reading, so while the
charger is unreachable they keep their last value.)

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

With `MqttOptions__Enabled=true` and a broker, Home Assistant finds the charger by itself:
one device, "Alfen charger", with sensors for power, energy and the charging state, and a
number that sets the max charging current. Nothing has to be configured in Home Assistant
beyond its MQTT integration.

**Requirements**

- An MQTT broker (for example Mosquitto) that Home Assistant's MQTT integration is connected to.
- **Home Assistant 2024.11 or newer.** The hub uses device-based discovery (one message for
  the whole device), which older versions do not understand. With an older version, the state
  and command topics below still work with manually configured MQTT entities.

### Options

Section `MqttOptions`; as environment variables `MqttOptions__<Key>`.

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | switch for the whole MQTT output |
| `Host` | none | broker host, required when enabled |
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

      MqttOptions__Enabled: "true"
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

      MqttOptions__Enabled: "true"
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
least once per `HeartbeatInterval`. Nothing is published to the state topic while the charger
is unreachable; the entities are then `unavailable` in Home Assistant, and also when the hub
stops or loses its connection.

Discovery is sent after the first reading, again a few seconds after Home Assistant starts
(its birth message on `homeassistant/status`), when the charger's device information changes
(a firmware update), and after every reconnect. It is not retained, so an entity you delete
in Home Assistant does not come back by itself until one of those moments.

> **Public interface.** The topics, the JSON keys, the charging state values and the unique
> ids (`<TopicPrefix>_charger_<key>`) are what automations are built on. Renaming one is a
> breaking change and needs a new major version of the hub; adding a key is not. The hub never
> sets entity ids: Home Assistant derives them from the device and entity names, and you are
> free to rename them.

### The state JSON

Keys are `station_<name>` and `socket1_<name>`. A two-socket station also has every
`socket1_…` key as `socket2_…`, and its entity names get a "Socket 1" / "Socket 2" prefix.
A value the hub does not know is `null`.

"On" = the entity is enabled by default in Home Assistant; the others are offered but
disabled (enable them on the device page). "Diag." = shown under Diagnostic.

| Key | Entity | Unit, decimals | On | Diag. |
|---|---|---|---|---|
| `socket1_real_power_sum` | Charging power | W, 0 | yes | |
| `socket1_real_energy_delivered_sum` | Energy delivered (total; fits the energy dashboard) | kWh, 3 | yes | |
| `socket1_mode3_state` | Charging state (text, see below) | | yes | |
| `socket1_slave_max_current` | Max current (number; the setpoint the charger holds) | A, 1 | yes | |
| `socket1_actual_applied_max_current` | Applied max current (what the charger really allows) | A, 1 | yes | |
| `socket1_current_sum` | Current sum | A, 1 | | |
| `socket1_power_factor_sum` | Power factor | 2 | | |
| `socket1_frequency` | Frequency | Hz, 1 | | |
| `socket1_apparent_power_sum` | Apparent power | VA, 0 | | |
| `socket1_reactive_power_sum` | Reactive power | var, 0 | | |
| `socket1_real_energy_consumed_sum` | Energy consumed | kWh, 3 | | |
| `socket1_reactive_energy_sum` | Reactive energy | varh, 0 | | |
| `socket1_voltage_l1`, `_l2`, `_l3` | Voltage L1, L2, L3 (phase to neutral) | V, 0 | | |
| `socket1_current_l1`, `_l2`, `_l3` | Current L1, L2, L3 | A, 1 | | |
| `socket1_real_power_l1`, `_l2`, `_l3` | Power L1, L2, L3 | W, 0 | | |
| `socket1_charge_phases` | Charging phases (1 or 3) | | | |
| `socket1_mode3_state_code` | Charging state code (1 to 9) | | | yes |
| `socket1_meter_state` | Meter state (the charger's bit mask) | | | yes |
| `socket1_operative` | Operative (`true` / `false`) | | | yes |
| `socket1_safe_current` | Safe current (what the charger falls back to) | A, 1 | | yes |
| `socket1_slave_max_current_valid` | Max current setpoint valid (`true` while its valid time runs) | | | yes |
| `socket1_slave_max_current_valid_time` | Max current setpoint valid time: how long the charger still honours the setpoint. Stays at the charger's validity time (about 60 s) while the hub holds a setpoint, `0` when the charger is on its safe current | s, 0 | | yes |
| `socket1_slave_max_current_accounted_for` | Max current setpoint in use (`true` / `false`) | | | yes |
| `station_temperature` | Controller temperature | °C, 0 | yes | yes |
| `station_active_max_current` | Station max current | A, 1 | | yes |

Values that change every second by nature (uptime, the station clock, the meter's timestamp)
are not published; they stay on the dashboard.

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

1. Enable MQTT next to KNX. Both outputs run side by side.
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
| Uptime, station clock, time zone, meter timestamp | sent | not sent |
| Setpoint valid time | sent | sent (`socket1_slave_max_current_valid_time`), and as a boolean |

**Changed for KNX users in the release that added MQTT:** a max-current write above the
limit is no longer applied; an unknown value is no longer sent as `0`; an error in one output
no longer stops the others or the dashboard.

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
