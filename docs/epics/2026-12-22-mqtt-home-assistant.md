# Epic: MQTT output with Home Assistant discovery

| | |
|---|---|
| Date | 2026-12-22 |
| Status | proposed |
| Origin | design notes in the author's Home Assistant configuration repository; this document stands on its own |

All paths are relative to the repo root. `path:line` references were read on 2026-12-22
(commit `3a02660`). Anything marked *unverified* was not checked against the code, a charger
or a running system.

Short file names: `Knx*.cs` are in `AlfenHub.Infrastructure/Knx/`; `AlfenModbus*.cs` and
`ModbusRegisterExtensions.cs` in `AlfenHub.Infrastructure/Alfen/`; `Charger.cs`,
`Mode3State.cs` and the value objects in `AlfenHub.Domain/`; the handlers, the control buffer
and `ChargerPollingService.cs` in `AlfenHub.Application/`; `register-table.md`,
`writing-and-control.md` and `configuration.md` in
`thomasgodon/claude-skills: plugins/alfen-modbus/skills/alfen-modbus/references/`.

## 2. Why

AlfenHub has one output today: KNX. That is the wrong transport for somebody who only wants
the charger in a home automation system.

- Every changed value is its own telegram (`KnxBuildingBus.cs:89-103`), up to 63 values per
  second for a single-socket station, on a twisted-pair line that carries a few dozen
  telegrams per second in total.
- The hub holds one tunnel on the KNX/IP interface, and interfaces have only a few.
- Nothing is self-describing. The user maps up to 126 capability keys to group addresses
  (`AlfenHub/appsettings.json:22-146`) and then declares every one again, with its datapoint
  type and unit, on the receiving side.
- A user without KNX cannot use the hub at all.

MQTT with Home Assistant discovery needs a broker address and nothing else: the hub announces
one device with typed entities, and the max current becomes a number entity.

## 3. Outcome and definition of done

- With `MqttOptions__Enabled=true` and a broker host, a fresh installation shows one device
  in Home Assistant, with correct names, units and classes, usable in the energy dashboard
  without any customising.
- The max current of a socket can be set from Home Assistant.
- The hub follows the contract of section 5 in full.
- The hub runs with MQTT and KNX side by side, with only one of them, or with neither, and
  with any output's configuration section absent.
- A broker that is down, slow or unreachable never delays the Modbus poll loop.
- The dashboard shows MQTT enabled and connected.
- The README documents the public interface: topics, JSON keys, options, the command.
- `dotnet build AlfenHub.sln` and `dotnet test AlfenHub.Tests` pass. No test needs a broker.
- A release is published, with its version stamped into the image.

## 4. Scope

In scope:

- The MQTT output, its entities (section 6.1) and the max-current command (section 6.3).
- Several outputs side by side; outputs that cannot stop each other.
- Unknown values as `null` (section 6.6).
- Dashboard status, documentation, version stamping, release.

Out of scope:

- Removing the KNX output. It stays, off by default.
- Setting up a broker. The README gives one example (section 9.3).
- Moving an existing installation's entity ids and history. The hub never sets entity ids.
- 1-phase/3-phase switching (register 1215) and the SCN registers. Both can be added later
  without breaking anything.
- A watchdog for the setpoint (decision 10b).

## 5. Shared MQTT contract

The author's other hubs (DsmrHub, SolaxHub) follow the same contract, so that somebody who
knows one hub knows them all. Keep the copies in step. The example below uses this hub's
names.

### 5.1 Names

| Hub | Default topic prefix `P` | Device `D` | Device id |
|---|---|---|---|
| alfen-hub | `alfenhub` | `charger` | `alfenhub_charger` |

- The device id is `<TopicPrefix>_<D>`. Somebody with two chargers runs two instances with
  two prefixes and gets two devices.
- Device ids and unique ids contain no serial number, so replacing a charger keeps the
  entities. The serial goes into the device information.
- Anything that is not production (a simulator, a development instance) uses its own prefix.
  With the default prefix on a real broker it would write made-up values into real entities.

### 5.2 Options

Section `MqttOptions`, the same in every hub (environment: `MqttOptions__Host` and so on).
In AlfenHub `Enabled` defaults to `true` since section 13; the table shows the contract.

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | switch for the whole MQTT output |
| `Host` | none | broker host, required when enabled; without it the hub logs one error and runs without MQTT |
| `Port` | `1883`, or `8883` when `UseTls` is on | |
| `Username`, `Password` | none | the password is never logged |
| `UseTls` | `false` | encrypt the connection; the broker's certificate is always checked |
| `CaCertificatePath` | none | a private CA to trust, for brokers with a self-signed certificate |
| `AllowUntrustedCertificates` | `false` | last resort: encrypts, but no longer proves who the broker is |
| `ClientId` | the topic prefix | must be unique on the broker; two clients with one id disconnect each other in a loop |
| `TopicPrefix` | see 5.1 | |
| `DiscoveryEnabled` | `true` | publish Home Assistant discovery |
| `DiscoveryPrefix` | `homeassistant` | |
| `MinPublishInterval` | `00:00:01` | never publish state more often than this |
| `HeartbeatInterval` | `00:01:00` | publish state at least this often, also when nothing changed |

### 5.3 Topics

| Topic | Payload | QoS | Retained |
|---|---|---|---|
| `P/status` | `online` / `offline`; `offline` is also the last will | 1 | yes |
| `P/D/availability` | `online` while the source (the charger) delivers data, `offline` when it stops | 1 | yes |
| `P/D/state` | one flat JSON object with every value | 0 | yes |
| `P/D/set/<key>` | a command: a number or an option value | 1 | no |
| `<DiscoveryPrefix>/device/<device id>/config` | discovery | 1 | no |

State JSON:

- keys in `snake_case`;
- numbers as JSON numbers, in the unit the entity declares: W, kWh, V, A, Hz, VA, var, varh,
  °C, %, m³;
- a value the hub does not know is `null`, never `0`;
- an enumeration is published twice: as text in `<name>` (lower-case `snake_case` values)
  and as an integer in `<name>_code`;
- values are rounded to what their unit deserves (whole watts, 3 decimals for kWh), so that
  measurement noise does not make every message different;
- values that change every second by nature (uptime, the device clock, a timestamp) stay out
  of the state JSON. (AlfenHub publishes them as volatile values since section 13.)

Publish policy: publish when the JSON differs from the last one sent, at most once per
`MinPublishInterval`, and at least once per `HeartbeatInterval`. Nothing is published to the
state topic while the source is offline.

`P/D/availability` goes `offline` when the source has delivered nothing for 10 s.

The topics and the JSON keys are a public interface: people build automations and dashboards
on them. They are documented in the README. Renaming a topic, a key, an option value or a
unique id is a breaking change and needs a major version.

### 5.4 Discovery

Home Assistant device-based discovery, one message per device.

When:

- after connecting, once the first reading from the source is in (serial and model are known
  only then);
- again when `<DiscoveryPrefix>/status` says `online` (Home Assistant's birth message), after
  a random delay of 1 to 5 s;
- after every discovery message the hub republishes `P/status`, `P/D/availability` and
  `P/D/state`;
- not retained. Home Assistant's documentation prefers the birth message over retained
  discovery, because retained discovery brings deleted entities back.

What:

```json
{
  "dev": { "ids": ["alfenhub_charger"], "name": "Alfen charger", "mf": "Alfen NV",
           "mdl": "NG910", "sn": "<serial>" },
  "o":   { "name": "AlfenHub", "sw": "2.0.0", "url": "https://github.com/thomasgodon/AlfenHub" },
  "availability": [ { "topic": "alfenhub/status" }, { "topic": "alfenhub/charger/availability" } ],
  "availability_mode": "all",
  "state_topic": "alfenhub/charger/state",
  "cmps": {
    "socket1_real_power_sum": {
      "p": "sensor",
      "unique_id": "alfenhub_charger_socket1_real_power_sum",
      "name": "Charging power",
      "unit_of_measurement": "W",
      "device_class": "power",
      "state_class": "measurement",
      "value_template": "{{ value_json.socket1_real_power_sum }}"
    },
    "socket1_slave_max_current": {
      "p": "number",
      "unique_id": "alfenhub_charger_socket1_slave_max_current",
      "name": "Max current",
      "unit_of_measurement": "A",
      "device_class": "current",
      "min": 0, "max": 32, "step": 0.1,
      "command_topic": "alfenhub/charger/set/socket1_slave_max_current",
      "value_template": "{{ value_json.socket1_slave_max_current }}"
    }
  }
}
```

(`max` is an example; section 6.3 says where it comes from.)

Rules:

- component key = state JSON key = the `<key>` in `set/<key>`;
- `unique_id` = `<device id>_<key>` and never changes;
- the hub does **not** set entity ids. Home Assistant derives them from the device name and
  the entity name, and the user is free to rename them;
- entity names are short, in sentence case, without the device name ("Charging power", not
  "Alfen charging power");
- every entity carries the right `device_class`, `state_class` and unit, so the energy
  dashboard and long-term statistics work without any customising;
- the hub offers every value that means something to a user. The main ones are enabled; the
  rest have `"enabled_by_default": false`; technical ones have
  `"entity_category": "diagnostic"`;
- an enumeration is a `sensor` with `"device_class": "enum"` and its `options`. Its `_code`
  is a diagnostic sensor that is disabled by default;
- a `number` takes its limits from the device's rating or from an option, never from one
  installation; a `select` offers option values that are part of the public interface;
- a `number` or `select` has `command_topic` `P/D/set/<key>` and takes its state from the
  shared state topic, so it is never optimistic. Its state is the setpoint read back from the
  device where the device offers one;
- the README states the minimum Home Assistant version (device-based discovery).

### 5.5 Commands

- The hub connects with a clean session and subscribes to `P/D/set/+` with QoS 1. A command
  sent while the hub was offline is not delivered later.
- A retained message on a command topic is ignored.
- The payload is validated against the range or the option list. An invalid command is
  logged as a warning and changes nothing.
- A command that arrives while the source is offline is rejected and logged, not queued.
- An accepted command is applied, and the result shows up in `P/D/state`.
- Whether a repeated identical command is forwarded is defined per command (section 6.3),
  because for some it is a keep-alive and for others it wears out flash memory.

### 5.6 Behaviour

- MQTT never blocks the source. Connecting and publishing run in a background service; the
  reading loop only hands over the latest snapshot (newest wins, no growing queue).
- Reconnect with back-off from 1 s to 30 s. After a reconnect: status, discovery,
  availability, state.
- Every output is optional and off by default. The hub runs with any output's section absent.
- TLS is off by default, because a stock broker has no certificate. When a password is sent
  over an unencrypted connection to a host that is not the hub's own machine, the hub logs
  one warning at start. The README shows both layouts: broker on the same host (loopback,
  plain) and broker elsewhere (TLS, for example behind a TLS-terminating proxy).
- One failing output never stops another.
- The build stamps the release version into the hub; that is what `o.sw` reports.
- The hub's dashboard shows MQTT enabled and connected.
- Library: MQTTnet 5.

## 6. This hub

With the default prefix the topics are `alfenhub/status`, `alfenhub/charger/availability`,
`alfenhub/charger/state`, `alfenhub/charger/set/socket1_slave_max_current` and
`homeassistant/device/alfenhub_charger/config`.

### 6.1 Entities

Every entity the hub offers. `E` is `Socket.EnergyMeasurements`
(`AlfenHub.Domain/Charging/EnergyMeasurements.cs`), `S` is `Socket.Status`
(`AlfenHub.Domain/Charging/ChargingStatus.cs:10-16`), `C` is the `Charger` (`Charger.cs`).
"Cat." is the entity category; "diag" means `diagnostic`. "On" is enabled by default.

| Key | Platform | Name | Unit | Device class | State class | On | Cat. | Source | Conversion, rounding |
|---|---|---|---|---|---|---|---|---|---|
| `socket1_real_power_sum` | sensor | Charging power | W | power | measurement | yes | | `E.RealPowerSum.Watts` | whole W |
| `socket1_real_energy_delivered_sum` | sensor | Energy delivered | kWh | energy | total_increasing | yes | | `E.RealEnergyDeliveredSum.WattHours` | Wh / 1000, 3 decimals |
| `socket1_mode3_state` | sensor | Charging state | | enum | | yes | | `S.Mode3State` | text, see below |
| `socket1_slave_max_current` | number | Max current | A | current | | yes | | `S.SlaveMaxCurrent.Current.Amperes` (read back, registers 1210-1211) | 1 decimal |
| `socket1_actual_applied_max_current` | sensor | Applied max current | A | current | measurement | yes | | `S.ActualAppliedMaxCurrent.Amperes` | 1 decimal |
| `station_temperature` | sensor | Controller temperature | °C | temperature | measurement | yes | diag | `C.Temperature.Celsius` (the controller board, not ambient, `register-table.md:45`) | whole °C |
| `socket1_current_sum` | sensor | Current sum | A | current | measurement | no | | `E.CurrentSum.Amperes` | 1 decimal |
| `socket1_power_factor_sum` | sensor | Power factor | | power_factor | measurement | no | | `E.PowerFactorSum.Value` | 2 decimals |
| `socket1_frequency` | sensor | Frequency | Hz | frequency | measurement | no | | `E.Frequency.Hertz` | 1 decimal |
| `socket1_apparent_power_sum` | sensor | Apparent power | VA | apparent_power | measurement | no | | `E.ApparentPowerSum.Watts` (the `Power` type holds VA here) | whole VA |
| `socket1_reactive_power_sum` | sensor | Reactive power | var | reactive_power | measurement | no | | `E.ReactivePowerSum.Watts` (holds var) | whole var |
| `socket1_real_energy_consumed_sum` | sensor | Energy consumed | kWh | energy | total_increasing | no | | `E.RealEnergyConsumedSum.WattHours` | Wh / 1000, 3 decimals |
| `socket1_reactive_energy_sum` | sensor | Reactive energy | varh | reactive_energy | total | no | | `E.ReactiveEnergySum.WattHours` (holds varh) | whole varh |
| `socket1_voltage_l1`, `_l2`, `_l3` | sensor | Voltage L1 (L2, L3) | V | voltage | measurement | no | | `E.VoltageL1N.Volts` and so on | whole V |
| `socket1_current_l1`, `_l2`, `_l3` | sensor | Current L1 (L2, L3) | A | current | measurement | no | | `E.CurrentL1.Amperes` and so on | 1 decimal |
| `socket1_real_power_l1`, `_l2`, `_l3` | sensor | Power L1 (L2, L3) | W | power | measurement | no | | `E.RealPowerL1.Watts` and so on | whole W |
| `socket1_charge_phases` | sensor | Charging phases | | | | no | | `S.ChargePhases` (1 or 3, `register-table.md:154`) | none |
| `socket1_mode3_state_code` | sensor | Charging state code | | | | no | diag | `(int)S.Mode3State` | integer 1 to 9 |
| `socket1_meter_state` | sensor | Meter state | | | | no | diag | `E.MeterState` (a bit mask, `register-table.md:130-137`) | none |
| `socket1_operative` | binary_sensor | Operative | | | | no | diag | `S.Availability` is 1 (`register-table.md:147`) | true / false |
| `socket1_safe_current` | sensor | Safe current | A | current | measurement | no | diag | `S.ActiveLoadBalancingSafeCurrent.Amperes` | 1 decimal |
| `socket1_slave_max_current_valid` | binary_sensor | Max current setpoint valid | | | | no | diag | `S.SlaveMaxCurrent.ValidFor` above zero | true / false |
| `socket1_slave_max_current_accounted_for` | binary_sensor | Max current setpoint in use | | | | no | diag | `S.ModbusSlaveReceivedSetPointAccountedFor` is 1 (`register-table.md:153`) | true / false |
| `station_active_max_current` | sensor | Station max current | A | current | measurement | no | diag | `C.StationActiveMaxCurrent.Amperes` | 1 decimal |

Notes:

- **Rounding.** The contract fixes whole watts and 3 decimals for kWh. The other decimals
  above are a proposal: coarse enough that an idle charger produces the same JSON every
  second. Round after converting to `double`, or `16.1f` becomes `16.100000381469727`.
- **Energy consumed.** What "consumed" means next to "delivered" is *unverified*
  (`register-table.md:116-120` only explains "delivered"), and so is that it never decreases.
- **Binary sensors** are `true`, `false` or `null` in the JSON. How the template turns
  `null` into Home Assistant's `unknown` is to be looked up in its MQTT documentation.

**Charging state** (the enumeration rule of 5.3). The charger reports a string, not an
integer (`register-table.md:160-174`), so the code is the hub's own enumeration value
(`Mode3State.cs:8-16`).

| Charger | `socket1_mode3_state_code` | `socket1_mode3_state` | Meaning |
|---|---|---|---|
| `A` | 1 | `disconnected` | no vehicle connected |
| `B1` | 2 | `connected` | vehicle connected, charger not offering power |
| `B2` | 3 | `waiting_for_vehicle` | charger offers power, vehicle not drawing |
| `C1` | 4 | `waiting_for_charger` | vehicle ready, charger not offering power |
| `C2` | 5 | `charging` | charging |
| `D1` | 6 | `waiting_for_charger_ventilation` | as C1, ventilation required |
| `D2` | 7 | `charging_ventilation` | charging, ventilation required |
| `E` | 8 | `error` | error, no power from the charger |
| `F` | 9 | `fault` | charger not available |

The option values are a proposal and become public interface with the first release
(decision 10i). `unavailable` and `unknown` are avoided on purpose: Home Assistant uses those
words itself.

*Superseded by section 13: every value below is offered now.* **Left out of the state JSON** because they change every second (5.3): `C.Uptime`,
`C.StationTime`, `E.MeterLastValueTimestamp`, `S.SlaveMaxCurrent.ValidFor` (offered as the
boolean `socket1_slave_max_current_valid`). They stay on the dashboard.

**Not offered yet:** line-to-line voltages, neutral current, per-phase power factor, apparent
and reactive power, per-phase energies, apparent energy (no device class for VAh, as far as I
know), `OcppState` (the meaning of its values is *unverified*), `MeterType`,
`ModbusTableVersion`. Adding a key later is not a breaking change.

Example state message of a single-socket charger (shortened):

```json
{
  "station_temperature": 31,
  "station_active_max_current": 32.0,
  "socket1_real_power_sum": 7360,
  "socket1_real_energy_delivered_sum": 1234.567,
  "socket1_mode3_state": "charging",
  "socket1_mode3_state_code": 5,
  "socket1_slave_max_current": 16.0,
  "socket1_actual_applied_max_current": 16.0,
  "socket1_voltage_l2": null
}
```

### 6.2 Device information

| Discovery field | Value | Source |
|---|---|---|
| `dev.ids` | `["<TopicPrefix>_charger"]` | options |
| `dev.name` | `Alfen charger` | fixed; the user renames it in Home Assistant |
| `dev.mf` | manufacturer | `Charger.Manufacturer` (`Charger.cs:57`, registers 117-121) |
| `dev.mdl` | platform type | `Charger.PlatformType` (`Charger.cs:60`, registers 140-156) |
| `dev.sn` | serial number | `Charger.SerialNumber` (`Charger.cs:61`, registers 157-167) |
| `dev.sw` | charger firmware | `Charger.FirmwareVersion` (`Charger.cs:59`, registers 123-139) |
| `o.name` | `AlfenHub` | fixed |
| `o.sw` | the hub's version | stamped by the build (decision 10f) |
| `o.url` | `https://github.com/thomasgodon/AlfenHub` | fixed (casing of the repo name *unverified*) |

These strings are read on every poll (`AlfenModbusGateway.cs:197-211`), so they are known
only after the first successful poll. Discovery waits for it. Send discovery again when one
of them changes (a firmware update).

### 6.3 The command

| | |
|---|---|
| Key | `socket1_slave_max_current` |
| Topic | `P/charger/set/socket1_slave_max_current` |
| Platform | `number`, unit A, device class `current` |
| Range | 0 to the limit below, step 0.1 |
| Payload | a decimal number with a point, for example `16` or `16.5` |
| State | the setpoint read back from the charger (registers 1210-1211) |

**State.** The number shows the setpoint the charger holds. What the charger really applies
can be lower and is its own sensor, `socket1_actual_applied_max_current`
(`writing-and-control.md:32`).

**Limit.** `AlfenModbusOptions__MaxCurrent` when it is set; otherwise the station's maximum
current, register 1100-1101 (`Charger.StationActiveMaxCurrent`), taken from the first reading
after start-up and kept until the hub restarts.

Why the station's value by default: it is right out of the box for a 16 A station and for a
32 A station, and the charger's own documentation says a setpoint must not exceed it
(`writing-and-control.md:39`). Why the option exists: a supply that is smaller than the
station's configuration, and the case that register 1100 moves at run time (*unverified*;
the register table calls it "the actual station max current", `register-table.md:44`). If
neither gives a usable value, the number is not announced and the hub logs one warning that
names the option.

The same limit is the number's `max` in discovery and the bound the hub enforces, so the two
cannot disagree.

**Validation.** Parse with the invariant culture. Reject, with a warning and no change:

- anything that is not a number, NaN or infinity;
- a value below 0 or above the limit;
- any command while `P/charger/availability` is `offline`;
- a retained message.

Today there is no upper bound at all: `SetSocketMaxCurrentCommandHandler.cs:26-33` only
ignores negative values, and `ElectricCurrent.cs:10-13` only rejects NaN and infinity. A value
between 0 and 6 A is valid: it pauses charging (`writing-and-control.md:38`).

**How it is applied.** The same path as a KNX write (`KnxBuildingBus.cs:300-305`):

1. Send `SetSocketMaxCurrentCommand(new SocketId(n), new ElectricCurrent(amperes))` through
   MediatR `ISender` (`SetSocketMaxCurrentCommand.cs:10`).
2. The handler stores the value in `IChargerControlBuffer` (latest wins,
   `ChargerControlBuffer.cs:14-15`).
3. The poll loop writes it to registers 1210-1211 on every tick
   (`ChargerPollingService.cs:48-51`, `AlfenModbusGateway.cs:119-128`). That refresh keeps the
   charger from falling back to its safe current.

**Repeats.** A repeated identical command is harmless: it overwrites the buffer with the same
value, and the hub writes to the charger every tick anyway. Forward every command.

**What the user must know** (README): the charger accepts a setpoint only with the Active
Load Balancing licence, EMS mode, "allow writing maximum currents" and a configured safe
current (`configuration.md:7,25,37,43`).

### 6.4 Sockets and phases

**Sockets.** The station reports how many sockets it has (register 1105,
`Charger.TotalSockets`). Discovery announces `socket1_…` always and `socket2_…` only when the
first reading says two sockets. Socket 2 gets the same entities with the same defaults, and
its own number (decision 10k). The read of socket 2 can fail on its own
(`AlfenModbusGateway.cs:61-71`); its keys then stay in the JSON as `null`.

**Entity names.** On a single-socket station the names are as in the table ("Charging
power"). On a two-socket station every socket entity gets the prefix "Socket 1" or "Socket 2".
Unique ids and keys always carry the socket number, so they do not depend on this
(decision 10j).

**Phases.** The meter registers exist for L1, L2 and L3 on every station, and the hub cannot
tell from them how the station is wired. So the per-phase entities are always announced,
disabled by default, and a phase the meter does not report is `null`. The sums (power,
current, energy) are right for single-phase and three-phase stations alike, which is why the
enabled entities are all sums.

### 6.5 Source availability

`P/charger/availability` is `online` while polls succeed and `offline` after 10 s without a
successful poll, and from start-up until the first one.

Today nothing signals a failed poll: the loop logs the exception and carries on
(`ChargerPollingService.cs:61-64`). No new event is needed. The MQTT side remembers when the
last snapshot was handed over and goes `offline` when that is more than 10 s ago.

While `offline`: no state is published, and commands are rejected.

### 6.6 Unknown values

The contract says `null`, never `0`. The hub does not meet that today:

- a register the charger reports as unavailable (NaN, 0xFFFF) is decoded to `0`
  (`ModbusRegisterExtensions.cs:35` for floats, `:47` for doubles);
- an unknown Mode 3 string becomes `F` (`ModbusRegisterExtensions.cs:149`);
- the value objects cannot carry "unknown": they reject non-finite numbers (`Power.cs:10-13`,
  `Energy.cs:10-13`, `ElectricCurrent.cs:10-13`).

This matters for a public MQTT interface. A wrong `0` in `socket1_real_energy_delivered_sum`
looks like a meter reset to Home Assistant's statistics. A single-phase station would show
0 V on L2 and L3 instead of "unknown". And `0` to `null` after the first release changes what
people built on. Story 3 fixes it; decision 10d is whether it must be in the first release.

## 7. Current state and what must change

| Today | Evidence | What must change |
|---|---|---|
| No MQTT code and no MQTT package | no match for `mqtt` in the repo; `AlfenHub.Infrastructure.csproj:9-19` | add MQTTnet 5 and the MQTT output |
| One output port, registered once | `IBuildingBus.cs:10-17`; `AlfenHub.Infrastructure/Extensions/ServiceCollectionExtensions.cs:21-22` | several outputs side by side |
| The port's doc comment says "(KNX)" and describes a building bus | `IBuildingBus.cs:5-9` | a neutral name and wording |
| The dashboard pill is bound to that one port and shows only the config flag | `ChargerStateRefreshedDashboardHandler.cs:22,40`; `DashboardSnapshot.cs:38-39,44,60`; `AlfenHub/wwwroot/index.html:187,382-386` | status per output, with "connected" |
| MediatR scans the Application assembly only | `AlfenHub.Application/Extensions/ServiceCollectionExtensions.cs:18-19` | no notification handler in Infrastructure; the MQTT output implements the port and is called by the existing handler |
| Handlers run inside the poll loop | `ChargerPollingService.cs:53-55`; `MediatRDomainEventDispatcher.cs:33`. The KNX send waits up to 100 ms per value (`KnxBuildingBus.cs:138-140`) | the MQTT output returns at once; a background service does the network work |
| An exception in the output handler ends that cycle's dispatch | `ChargerStateRefreshedNotificationHandler.cs:21-29` has no catch; the loop logs it at `ChargerPollingService.cs:61-64`. MediatR's default publisher awaits handlers one after another (*unverified* for 14.3.0), so the dashboard handler can be skipped too | catch per output |
| `KnxBuildingBus` is constructed even when KNX is disabled | singleton, injected into both handlers | acceptable once the constructor is safe |
| A missing `KnxOptions` section throws | `KnxOptions.cs:16-17` (`default!`), dereferenced in the constructor at `KnxBuildingBus.cs:54-59` through `KnxOptionsExtensions.cs:5-9`. Read from the code, not run. The baked `appsettings.json` always has the section (`:17-147`), so it bites only when the section is removed from that file | empty dictionaries as defaults |
| Failed polls are only logged | `ChargerPollingService.cs:61-64` | the MQTT side times the snapshots itself (6.5) |
| Unknown values become `0` | section 6.6 | story 3 |
| No upper bound on the max current | `SetSocketMaxCurrentCommandHandler.cs:26-33` | the limit of section 6.3, for KNX too |
| The command path takes any socket | `SetSocketMaxCurrentCommand.cs:10`; `AlfenModbusGateway.cs:124` uses the socket id as the unit address | nothing; only KNX is limited to socket 1 (`KnxCapabilities.cs:15`) |
| The hub's version is not stamped | no version in any project file; `Dockerfile:17` publishes without one | story 8 |
| No test reaches Application internals | `AlfenHub.Application.csproj` has no `InternalsVisibleTo`; `AlfenHub.Tests.csproj:17-20` references Domain and Infrastructure | add `InternalsVisibleTo` |
| No mocking library | `AlfenHub.Tests.csproj:11-15` | hand-written fakes behind small interfaces |

## 8. Stories

In build order. Each one can be merged on its own; `MqttOptions.Enabled` defaults to `false`,
so nothing changes for a running installation until it is switched on. Stories 1 and 3 change
existing behaviour; section 11 lists what.

Recommendation for all of them: put the MQTT code in a new folder
`AlfenHub.Infrastructure/Mqtt/`, not in a new project. Then the project list in
`Dockerfile:9-12` and the `paths` list in `.github/workflows/docker.yml:11-18` need no change.

### Story 1: more than one output

**Goal.** The hub can feed several outputs, one failing output never stops another, and the
hub starts without a `KnxOptions` section.

**What changes.**

- `AlfenHub.Application/Abstractions/IBuildingBus.cs`: make the port neutral. Suggested:
  rename to `IChargerOutput`, with `string Name`, `bool IsEnabled`, `bool IsConnected` and
  `PublishAsync`.
- `AlfenHub.Application/Charging/Notifications/ChargerStateRefreshedNotificationHandler.cs`:
  take `IEnumerable<IChargerOutput>`, publish to every enabled output, catch and log per
  output.
- `AlfenHub.Application/Dashboard/Notifications/ChargerStateRefreshedDashboardHandler.cs:22,40`:
  take the list and derive `KnxEnabled` from the KNX output, so the page does not change yet.
- `KnxBuildingBus.cs`: implement the new members (`Name` = `KNX`, `IsConnected` from
  `_bus?.ConnectionState`).
- `KnxOptions.cs:16-17`: default both dictionaries to empty.
- `AlfenHub.Application/AlfenHub.Application.csproj`: `InternalsVisibleTo` for
  `AlfenHub.Tests`.
- `CLAUDE.md`: the port's new name and the "several outputs" rule.

**Acceptance.**

- With an unchanged configuration the KNX behaviour is unchanged.
- With the `KnxOptions` section removed from `appsettings.json` the hub starts, polls and
  serves the dashboard, with no exception in the log.
- An output that throws does not stop the other outputs or the dashboard.

**Tests.** Handler tests with two fake outputs: both called; a disabled one is skipped; one
throwing does not stop the other. A test that builds `KnxBuildingBus` from an empty
`KnxOptions` without an exception (the constructor only parses group addresses,
`KnxBuildingBus.cs:48-60`; the Falcon bus is created on connect, `:163`).

### Story 2: MQTT client as a background service

**Goal.** A connection to the broker that looks after itself and never touches the poll loop.

**What changes** (new, in `AlfenHub.Infrastructure/Mqtt/`):

- `MqttOptions.cs`: the table in section 5.2. `ClientId` defaults to `TopicPrefix`; `Port`
  defaults to 1883, or 8883 when `UseTls` is on and no port is given.
- `IMqttConnection.cs`: a small interface (connect with a last will, publish, subscribe, a
  message-received callback that carries topic, payload and the retained flag,
  `IsConnected`). `MqttNetConnection.cs` is the only class that touches MQTTnet: clean
  session; with `UseTls` the broker certificate is always checked, against the system's
  trust store or against the CA in `CaCertificatePath`; the check is skipped only with
  `AllowUntrustedCertificates`, and that logs a warning.
- `MqttSecurityCheck.cs`: pure. Options in, an optional warning out: a password, no TLS, and
  a host that is not the hub's own machine. "Own machine" needs a definition (decision 10m).
- `MqttOutput.cs`: implements the output port. `PublishAsync` only stores the snapshot and
  the time it arrived, then returns. One slot, newest wins. The dashboard broadcaster uses a
  drop-oldest channel of size 1 for the same purpose (`ChargerSnapshotBroadcaster.cs:26-31`).
- `MqttPublisherService.cs`: a `BackgroundService`. Does nothing when disabled. Enabled
  without `Host`: one error in the log, then nothing. Otherwise: connect with the last will
  `P/status` = `offline` (retained, QoS 1), publish `online`, wait for snapshots. On a lost
  connection: retry after 1, 2, 4 … 30 s. On shutdown: publish `offline`, disconnect, bounded
  by a timeout like the KNX close (`KnxBuildingBus.cs:31`).
- `AlfenHub.Infrastructure/Extensions/ServiceCollectionExtensions.cs`: bind `MqttOptions`,
  register the output and the hosted service.
- `AlfenHub.Infrastructure/AlfenHub.Infrastructure.csproj`: MQTTnet 5, and
  `Microsoft.Extensions.Hosting.Abstractions` for `BackgroundService` and
  `AddHostedService`.
- `AlfenHub/appsettings.json`: an `MqttOptions` section with the defaults.

**Acceptance.**

- Disabled: no connection attempt, no log noise.
- Enabled without a host: exactly one error line; polling, KNX and the dashboard run.
- A wrong or unreachable host: the poll cadence is unaffected; the log shows retries with
  growing delays, up to 30 s.
- After the broker returns: the hub reconnects and `P/status` is `online` (retained).
- Killing the hub makes the broker publish `offline`.
- With `UseTls` and no port, the hub connects to 8883; without `UseTls`, to 1883; a given
  port always wins.
- A broker with a self-signed certificate is refused by default, accepted with its CA in
  `CaCertificatePath`, and accepted with `AllowUntrustedCertificates` (with a warning). A
  certificate for another host name is refused in the first two cases.
- A `CaCertificatePath` that does not exist or cannot be read: one clear error, no MQTT, the
  rest of the hub runs.
- A password without TLS to another machine: exactly one warning at start, and the hub
  connects. To `localhost` or with TLS: no warning.
- The password appears in no log line.

**Tests.** Back-off sequence (pure function). Port default: 1883, 8883 with TLS, an explicit
port kept. `MqttSecurityCheck`: warning for password + plain + remote host; none for
`localhost`, `127.0.0.1`, `::1`, for TLS, or without a password. The service against a fake
`IMqttConnection`: last will set, clean session requested, the TLS settings passed on
(check on, CA path, check off only with the last-resort option), `online` published after
connect, reconnect after a simulated drop, nothing sent when disabled or without a host.
`MqttOutput.PublishAsync` completes synchronously and keeps only the newest snapshot. Use
`TimeProvider` so no test sleeps. The certificate cases themselves need a real TLS broker;
check them by hand once, they are not unit tests.

Note: MQTTnet 5 has no managed client that reconnects by itself, as far as I know
(*unverified*); the loop above is the hub's own code either way.

### Story 3: unknown values stay unknown

**Goal.** A value the charger does not report is unknown everywhere in the hub, never `0`.

**What changes.**

- `ModbusRegisterExtensions.cs:29-48`: the float and double decoders return "no value" for
  NaN instead of `0`; `ToMode3State` (`:123-150`) returns "no value" for a string it does not
  know, instead of `F`.
- `AlfenHub.Domain/Charging/EnergyMeasurements.cs`, `ChargingStatus.cs`, and the two station
  values on `Charger.cs`: the fields that can be unknown become nullable.
- `KnxReadingEncoder.cs`: no telegram for an unknown value. The buffer keeps the last known
  value, so a `GroupValueRead` still gets that one.
- `AlfenHub.Application/Dashboard/DashboardSnapshot.cs` and `AlfenHub/wwwroot/index.html`:
  an unknown value is shown as "—" (`CLAUDE.md:68` asks for the dashboard in the same
  change).
- Tests and `AlfenHub.Tests/TestData/ChargerFactory.cs` follow.

**Acceptance.** A block of NaN registers gives unknown values in the domain, "—" on the
dashboard and no KNX telegram. Known values behave as before.

**Tests.** Extend `AlfenHub.Tests/Infrastructure/ModbusRegisterExtensionsTests.cs` (NaN float,
NaN double, unknown Mode 3 string), the KNX encoder tests (an unknown value is skipped) and
the dashboard snapshot tests.

This is the largest change outside the MQTT code. If it has to wait, see decision 10d.

### Story 4: state topic and source availability

**Goal.** `P/charger/state` and `P/charger/availability` behave as the contract says.

**What changes** (in `AlfenHub.Infrastructure/Mqtt/`):

- `MqttEntityCatalog.cs`: one table in code with every entity of section 6.1: key, platform,
  name, unit, classes, enabled by default, category, and how to read and round the value. The
  state JSON and the discovery payload (story 5) are both built from it, so they cannot drift
  apart.
- `ChargerStateJson.cs`: pure function from `Charger` to the JSON. Fixed key order, `null`
  written out, the conversions and rounding of section 6.1, text and code for the charging
  state, socket 2 keys when the station has two sockets.
- `StatePublishPolicy.cs`: pure. Publish when the JSON differs and `MinPublishInterval` has
  passed, or when `HeartbeatInterval` has passed; never while the source is offline.
- `SourceAvailability.cs`: pure. `online` on a snapshot, `offline` 10 s after the last one,
  `offline` at start.
- `MqttPublisherService.cs`: publish state (retained, QoS 0) and availability (retained,
  QoS 1). After a connect and before the first successful poll, availability is `offline`, so
  a stale retained `online` from the previous run does not stand.

**Acceptance.**

- The JSON holds every catalogue key, in the units and decimals of section 6.1, and none of
  the ticking values.
- An idle charger produces one state message per minute; a charging one at most one per
  second.
- Unplugging the charger's network makes availability `offline` within about 10 s; no state
  is published until the first good poll, then `online` and a state message.
- `socket2_` keys are present only for a two-socket station.

**Tests.** In the style of `AlfenHub.Tests/Infrastructure/KnxReadingEncoderTests.cs`, with
`ChargerFactory`:

- `realEnergyDelivered: 1234d` gives `"socket1_real_energy_delivered_sum":1.234`;
- `Mode3State.C2` gives `"socket1_mode3_state":"charging"` and
  `"socket1_mode3_state_code":5`; an unknown state gives `null` for both;
- power is a whole number; a current such as `16.1f` is written as `16.1`;
- an unknown value is written as `null`;
- every key of section 6.1 is present, and no key for uptime, clock or timestamps;
- a two-socket charger adds the `socket2_` keys;
- policy and availability with a fake clock, including "nothing while offline".

### Story 5: Home Assistant discovery

**Goal.** Home Assistant creates the device and its entities by itself.

**What changes.**

- `DiscoveryPayloadBuilder.cs`: pure function from the catalogue, the options, the charger's
  identity, the max-current limit and the hub version to the payload of section 5.4. Device
  id `<TopicPrefix>_charger`; `unique_id` = `<device id>_<key>`; no entity ids; names,
  classes, `enabled_by_default` and `entity_category` from the catalogue; the charging state
  as an enum sensor with its nine options; the number with `min` 0, `max` the limit,
  `step` 0.1.
- `MqttPublisherService.cs`: send discovery (QoS 1, not retained) after connecting once the
  first reading is in; subscribe to `<DiscoveryPrefix>/status` and send it again 1 to 5 s
  (random) after `online`; send it again when the device information changes; after every
  discovery message republish status, availability and state. Nothing is sent when
  `DiscoveryEnabled` is `false`.

**Acceptance.**

- A fresh Home Assistant shows the device "Alfen charger" with manufacturer, model, serial
  and firmware; six enabled entities and the rest disabled; diagnostic entities under
  "Diagnostic".
- "Energy delivered" can be picked in the energy dashboard without any customising.
- A second instance with another `TopicPrefix` and `ClientId` gives a second device.
- A single-socket station has no `socket2_` entity.
- Restarting Home Assistant brings the entities back without restarting the hub.
- Stopping the hub makes all entities `unavailable`.

**Tests.** Golden tests on the builder: device id and unique ids follow the prefix; no
`default_entity_id` or `object_id` anywhere; the two availability topics with
`availability_mode: all`; for every catalogue row the unit, classes, enabled flag and
category; the enum options; the number's `command_topic`, `min`, `max`, `step` and its
`value_template` on its own key; socket 2 only for a two-socket charger, with the name
prefix. Service tests with the fake connection: discovery only after the first snapshot;
again after the birth message; the three republished topics follow it.

### Story 6: the command

**Goal.** Home Assistant sets the max current over MQTT, inside the limit.

**What changes.**

- The limit of section 6.3: an option `MaxCurrent` in the `AlfenModbusOptions` section, and a
  small application service that resolves the limit from it or from the first reading.
- `MaxCurrentCommandParser.cs`: pure. Payload and limit to a result: the amperes, or the
  reason for rejection.
- `MqttPublisherService.cs` (or a small `MqttCommandHandler.cs`): subscribe to
  `P/charger/set/+` with QoS 1 after every connect. Ignore retained messages. Warn on an
  unknown key. Reject while the source is offline. On a valid payload send
  `SetSocketMaxCurrentCommand`. The callback must not let an exception escape;
  `KnxBuildingBus.cs:228-247` shows the pattern.
- `SetSocketMaxCurrentCommandHandler.cs:26-33`: enforce the limit here too, so KNX gets it.
  Before the first reading the limit may be unknown; a KNX write is then accepted as today.

**Acceptance.**

- Setting the number changes registers 1210-1211 on the next tick, and the number shows the
  value read back.
- The number's `max` in Home Assistant equals the station's maximum, or the option.
- `abc`, `-1`, a value above the limit, `NaN`, an empty payload: a warning, no change.
- A command while the charger is unreachable: a warning, no change, nothing applied later.
- A retained message on the command topic is ignored. A command published while the hub was
  down is not applied after it starts.
- A KNX write and an MQTT command both work when both outputs are enabled; the last one
  wins.

**Tests.** Parser with limit 16: `16`, `16.0`, `0`, `6.5` accepted; `16.1`, `-0.1`, `abc`,
empty, `NaN`, `Infinity`, `16,5` rejected. Limit resolution: the option wins; otherwise the
station's value from the first reading; neither gives "no command". Service with the fake
connection and a fake `ISender`: a valid message sends one command for the right socket; a
retained one, an unknown key, or one while offline sends none. Handler: above the limit
nothing is stored.

### Story 7: dashboard

**Goal.** The dashboard shows MQTT enabled and connected.

**What changes.**

- `AlfenHub.Application/Dashboard/DashboardSnapshot.cs:38-39,44,60`: a status per output
  (name, enabled, connected) in place of the single flag.
- `ChargerStateRefreshedDashboardHandler.cs:40`: fill it from the outputs.
- `AlfenHub/wwwroot/index.html:187,382-386`: a pill per output with three states: disabled,
  enabled but not connected, connected.
- `AlfenHub.Tests/Dashboard/ChargerDashboardSnapshotTests.cs`: follow the new signature of
  `FromCharger` (`:22`).

**Acceptance.** The MQTT pill shows disabled, connecting or connected. The KNX pill gains the
same three states.

Known limit: a snapshot is pushed only after a successful poll, so while the charger is
unreachable the pills keep their last value.

**Tests.** `FromCharger` maps the output statuses.

### Story 8: documentation, version, release

**Goal.** Somebody who has never seen the hub can run it with MQTT, and the release reports
its own version.

**What changes.**

- `README.md`, a new section "Home Assistant over MQTT":
  - the options (section 9.1) and both layouts with a compose example each (9.2): broker on
    the same host without TLS, broker elsewhere with TLS; why a password should not cross
    the network unencrypted, and what the start-up warning means;
  - the topics (5.3) and every JSON key with its unit (6.1), marked as the public interface;
  - the charging state values and their meaning;
  - the command: topic, payload, range, where the limit comes from, what is rejected, and
    what must be enabled on the charger;
  - the minimum Home Assistant version for device-based discovery (*to be looked up*);
  - an example broker ACL (9.3);
  - a note "Coming from the KNX output" (section 11);
  - that a test or development instance needs its own `TopicPrefix` and `ClientId`.
- `README.md` intro (`:4`), architecture paragraph (`:19-30`) and environment table
  (`:43-51`): MQTT next to KNX.
- `docker-compose.yml`: the MQTT block of section 9.2. Replace the LAN addresses in the
  examples with neutral ones (`docker-compose.yml:24,30`, `README.md:45,48,61-63`,
  `CLAUDE.md:32`).
- `CLAUDE.md`: "What this is" (`:7`), the architecture and data-flow sections, the entity
  catalogue next to the capability strings, the conventions (`:97-100`), that epics live in
  `docs/epics/`, that keys and topics are a public interface.
- Version stamping (decision 10f): the workflow passes the release tag as a build argument,
  `Dockerfile:17` publishes with `-p:Version=…`, and discovery reads the assembly's
  informational version.
- Tests in CI (decision 10e) and the image platforms (decision 10g), if decided.
- Publish a GitHub release. That tags `:<version>` and `:latest`
  (`.github/workflows/docker.yml:59-60`). A push to `main` gives `:unstable` for trying it
  first.

**Acceptance.** With only the README, a new user gets the device into Home Assistant. `o.sw`
in the discovery message equals the release tag.

## 9. Configuration

### 9.1 Options

Section `MqttOptions`; environment variables use `__`, for example `MqttOptions__Host`.

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `false` | switch for the whole MQTT output |
| `Host` | none | broker host, required when enabled |
| `Port` | `1883`, or `8883` when `UseTls` is on | |
| `Username`, `Password` | none | the password is never logged |
| `UseTls` | `false` | encrypt the connection; the broker's certificate is always checked |
| `CaCertificatePath` | none | a private CA to trust, for brokers with a self-signed certificate |
| `AllowUntrustedCertificates` | `false` | last resort: encrypts, but no longer proves who the broker is |
| `ClientId` | the topic prefix | must be unique on the broker |
| `TopicPrefix` | `alfenhub` | also the first part of the device id |
| `DiscoveryEnabled` | `true` | publish Home Assistant discovery |
| `DiscoveryPrefix` | `homeassistant` | |
| `MinPublishInterval` | `00:00:01` | never publish state more often than this |
| `HeartbeatInterval` | `00:01:00` | publish state at least this often |

New in the `AlfenModbusOptions` section:

| Key | Default | Meaning |
|---|---|---|
| `MaxCurrent` | not set: the station's maximum current | upper limit, in A, for the max-current setpoint, on every output |

### 9.2 docker-compose examples

**Layout A: the broker runs on the same host.** No TLS; the password never leaves the
machine. The hub uses the host's network, so `localhost` is the host.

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

A broker in the same compose project, reached by its service name, also stays on the host.
The hub cannot see that and logs the warning once (decision 10m).

**Layout B: the broker runs elsewhere.** TLS, for example a broker behind a TLS-terminating
reverse proxy. The port defaults to 8883.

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
`MqttOptions__TopicPrefix` and `MqttOptions__ClientId`, for example `alfenhub2` for both.

### 9.3 Example broker ACL (Mosquitto)

One broker user per hub, allowed only its own topics. Without this, the hub's password could
send commands to other devices on the broker.

```
user alfenhub
topic readwrite alfenhub/#
topic write homeassistant/device/alfenhub_charger/config
topic read homeassistant/status
```

With another `TopicPrefix` or `DiscoveryPrefix` the three topics change with it.

## 10. Decisions

### 10a. Upper bound for the max current

Today any value from 0 up is accepted (`SetSocketMaxCurrentCommandHandler.cs:26-33`,
`ElectricCurrent.cs:10-13`). The charger limits what it applies itself
(`writing-and-control.md:32`), so the bound is a sanity check and the range of the number
entity, not the safety net.

**Recommendation:** the limit of section 6.3: the option when set, otherwise the station's
maximum current from the first reading. Reject above it, do not clamp (contract 5.5). Enforce
it in the command handler, so KNX gets it too. Open point: whether register 1100 moves at run
time is *unverified*; if it does, fixing the limit at the first reading is still safe, and
the option is the way out.

### 10b. Known gap: the setpoint is refreshed forever

`ChargerControlBuffer.cs:12-18` keeps the last setpoint with no expiry, and
`ChargerPollingService.cs:48-51` writes it every tick. The charger's validity time exists so
that a dead energy manager cannot leave a socket at a high limit
(`writing-and-control.md:31`). The hub defeats that: when Home Assistant or the broker dies
while the hub lives, the last value stays in force for ever. The same is true over KNX
(`IChargerControlBuffer.cs:9-12` describes the retention as intended).

Options:

1. Leave as is, and say so in the README.
2. An optional time-to-live for the setpoint, off by default: with no command for that long,
   the buffer drops the value, the hub stops writing, and the charger falls back to its safe
   current when its validity time runs out (60 s by default, `configuration.md:35`).

**Recommendation:** option 1 in this epic, option 2 as a follow-up. It only works when the
controller repeats the command, and a Home Assistant number sends only when its value
changes, so the README would have to describe a keep-alive automation with it. It belongs in
`ChargerControlBuffer`, so it covers every output.

### 10c. After a hub restart no setpoint is written until the next command

The buffer is in memory (`ChargerControlBuffer.cs:12`). After a restart the hub writes
nothing, and the charger falls back to its safe current once the validity time has run out.
The clean session and the ignored retained messages (contract 5.5) mean MQTT does not bring
the value back.

Options: leave as is; persist the last setpoint; seed the buffer from the setpoint the
charger still holds while its valid time is above zero.

**Recommendation:** leave as is. It fails to the safe side and it is visible:
`socket1_actual_applied_max_current` drops to the safe current. Document it, with the hint
that an automation can send the value again when `P/status` turns `online`. Persisting or
seeding would make 10b worse.

### 10d. NaN registers are decoded as 0

Evidence and consequences in section 6.6.

Options: story 3 before the first release with MQTT; or release first, document the
deviation, and do story 3 later.

**Recommendation:** before the first release. The state JSON is a public interface from that
release on, a wrong `0` in an energy total corrupts statistics, and the per-phase entities of
a single-phase station depend on it. Whether a real charger ever sends NaN for the enabled
values is *unverified*; that is an argument for the cheap safety, not against it.

### 10e. CI runs no tests

The workflow builds and pushes the image (`.github/workflows/docker.yml:39-72`) and the
Dockerfile does not run tests (`Dockerfile:17`).

**Recommendation:** add a `dotnet test AlfenHub.Tests` step before the image build. A public
project with a control path should not release untested code by accident.

### 10f. Version stamping

No project file sets a version and `Dockerfile:17` publishes without one, so every build
reports `1.0.0`. The contract wants the release version in `o.sw`.

**Recommendation:** pass the release tag from the workflow as a build argument into
`dotnet publish -p:Version=…`; unstable builds get a pre-release version with the commit
hash. Show the version on the dashboard too.

### 10g. Image platforms

The workflow builds `linux/amd64` only (`.github/workflows/docker.yml:67`, `README.md:67`),
while `CLAUDE.md:7` and `:21` describe the hub as meant for `linux-arm64` (a Raspberry Pi).

**Recommendation:** build both `linux/amd64` and `linux/arm64`. A Raspberry Pi is a likely
host for other users, and it is what the project's own description promises. The cost is a
slower emulated build (*unverified* how much). Otherwise, correct `CLAUDE.md`.

### 10h. Start-up without the KNX section

The contract wants the hub to run with any output's section absent; today a missing
`KnxOptions` section throws (section 7).

**Recommendation:** the fix in story 1, and keep the `KnxOptions` block in the baked
`appsettings.json` as it is. Its empty keys are the only list of KNX capability names a user
has.

### 10i. Charging state values

The nine option values of section 6.1 are a proposal. After the first release, renaming one
is a breaking change.

**Recommendation:** accept them or change them now. The pair `waiting_for_vehicle` /
`waiting_for_charger` is the part to look at: it says who is holding things up, which is what
a user wants to know when the car does not charge.

### 10j. Entity names on a two-socket station

**Recommendation:** no prefix on a single-socket station ("Charging power"), "Socket 1" and
"Socket 2" prefixes on a two-socket station. Names are not part of the unique ids. The
alternative, always "Socket 1 …", is uniform but clumsy for the common case.

### 10k. A command for socket 2

KNX can only set socket 1 (`KnxCapabilities.cs:15`), but the command path takes any socket
(`SetSocketMaxCurrentCommand.cs:10`, `AlfenModbusGateway.cs:124`).

**Recommendation:** announce `socket2_slave_max_current` on a two-socket station. A two-socket
station without control of its second socket is half a product. Say in the README that
two-socket stations are untested on hardware, until somebody confirms.

### 10l. Step of the number

The register table gives the setpoint in A as a FLOAT32 (`register-table.md:151`) and
`writing-and-control.md:37` speaks of a 1 A step. Whether the charger honours fractions is
*unverified*.

**Recommendation:** step 0.1. The hub forwards the float unchanged, as it does today, and a
load-balancing automation gains from the finer step if the charger takes it.

### 10m. What counts as "the hub's own machine"

The contract wants one warning when a password goes unencrypted to another machine. From
inside a container the hub cannot tell that a compose service name or the Docker bridge
address is the same host.

**Settled in the shared contract (the same in every hub):** `localhost`, loopback addresses
(`127.0.0.0/8`, `::1`) and `host.docker.internal` are the own machine. Nothing else counts. It
is simple and testable, and the cost is one harmless warning line for a broker reached by a
compose service name. The README says so next to layout A.

## 11. Release and upgrade notes

**Version.** The first release with MQTT makes the topics, the JSON keys, the charging state
values and the unique ids a public interface. From then on, renaming one needs a major
version; adding a key does not.

**Changes for existing (KNX) users**, to list in the release notes:

- A max-current write above the station's maximum (or `AlfenModbusOptions__MaxCurrent`) is
  now rejected (story 6).
- An unknown value is no longer sent as `0`; no telegram is sent for it (story 3).
- An error in one output no longer stops the dashboard (story 1).
- Nothing else changes, and MQTT is off by default.

**Coming from the KNX output** (README note):

1. Enable MQTT next to KNX. Both outputs run side by side.
2. Home Assistant creates the device. Compare the new entities with the KNX ones.
3. Let only one side send the max current. Both write into the same buffer and the last one
   wins (`ChargerControlBuffer.cs:14-15`).
4. Move automations and dashboards to the new entities, then set `KnxOptions__Enabled` to
   `false`.

**What differs from the KNX output:**

| | KNX output | MQTT output |
|---|---|---|
| Real energy | whole Wh, 32-bit integer (`KnxReadingEncoder.cs:53`) | kWh, 3 decimals |
| Reactive energy | whole varh, truncated | whole varh, rounded |
| Power, apparent power, reactive power | unrounded float; the unit is whatever the receiver declares | whole W, VA, var |
| Current, voltage, frequency, power factor, temperature | unrounded float | 1, 0, 1, 2, 0 decimals |
| Charging state | one byte, 1 to 9 (`KnxReadingEncoder.cs:115`) | text in `socket1_mode3_state`; the same integer in `socket1_mode3_state_code` |
| Unknown value | `0` today | `null` |
| Charger unreachable | the last values stay | entities `unavailable`, no state published, commands rejected |
| Hub stopped | the last values stay | entities `unavailable` (last will) |
| Max current | accepted at any time; no upper bound today | rejected while the charger is unreachable; retained and missed commands are dropped |
| Update rate | every changed value, every poll, one telegram each | one message, at most one per second, at least one per minute |
| Uptime, station clock, time zone, meter timestamp, setpoint valid time | sent | not sent; the valid time as a boolean |

**Behaviour to document:**

- After a hub restart no setpoint is written until the next command (decision 10c).
- The hub refreshes the last setpoint for as long as it runs (decision 10b).

## 12. Risks

| Risk | Answer |
|---|---|
| The broker is slow or down and the poll loop stalls, so the setpoint refresh stops and the charger falls back to its safe current | the output only stores the snapshot (story 2); the acceptance test with an unreachable broker |
| A wrong `0` in an energy total looks like a meter reset in Home Assistant | story 3 before the first release (10d) |
| A key, an option value or a name turns out wrong after the release | decide 10i and 10j before it; adding is free, renaming needs a major version |
| The station's maximum current is not what the number's limit should be | the option (6.3); the README explains it |
| Home Assistant or the broker dies and the last max current stays in force | known gap (10b), documented |
| Two outputs both send the max current | the README note in section 11 |
| A two-socket or single-phase station behaves differently from the one tested | per-phase values are `null` when unknown; socket 2 is announced only when reported; the README says what is untested |
| A user's Home Assistant is too old for device-based discovery | the README states the minimum version |
| Stories 1, 3 and 7 change the KNX path and the dashboard of running installations | tests per story; unchanged KNX behaviour is an acceptance criterion; the changes are listed in section 11 |
| The broker password crosses the network unencrypted | TLS options, the start-up warning, and both layouts in the README (story 2, story 8) |
| A test instance writes into real entities | its own `TopicPrefix` and `ClientId` (5.1), said in the README |
| The MQTTnet 5 API differs from what is assumed here | only `MqttNetConnection` touches it; everything else is tested against `IMqttConnection` |

## 13. Changes after the first release

Decided by the author after v2.3.0. Where this section and an earlier one disagree, this one
is what the code does; the README has the full key table.

### 13a. A restart keeps the setpoint

Replaces 10c. With its first reading after start-up the hub takes over a setpoint the charger
still holds (valid time above zero, within 0 to the limit) and goes on repeating it
(`ISetpointTakeover`). Nothing is stored on disk: a hub that was down for longer than the
charger's validity time finds nothing to take over.

### 13b. MQTT is the default output

`MqttOptions.Enabled` defaults to `true` in AlfenHub (5.2 says `false`); KNX stays off until
it is switched on. Without a `Host` the hub logs one warning - not an error - that names
`MqttOptions__Host` and `MqttOptions__Enabled=false`, runs without MQTT, and does not show the
output on the dashboard (see 13f). (Since 13g the dashboard shows it, greyed, as "not
configured".)

### 13c. Every value the hub reads is offered

The lists "Left out of the state JSON" and "Not offered yet" in 6.1 are gone: the catalogue
has a row for every property of the domain model (13 station keys, 58 per socket), and a test
fails when one is missing. Added: line-to-line voltages, neutral current, per-phase power
factor, apparent and reactive power, per-phase energies, apparent energy (VAh, no device
class), meter type (text and `_code`), the age of the meter's last value, OCPP state (the
charger's number, unchanged), number of sockets, Modbus table version, uptime, the station
clock (ISO 8601 with its UTC offset), the time-zone offset, the identity texts, and the
setpoint's valid time. Still out: the SCN block (registers 1400-1431) and a command for the
charging phases (register 1215).

### 13d. Values that tick every second are volatile, not left out

Replaces the last rule of 5.3 for this hub. Uptime, the station clock, the age of the meter's
last value and the setpoint's valid time are in the state JSON, but the publish policy
compares the state without them. They go out with the next real change and with every
heartbeat, and never cause a message by themselves, so an idle charger still sends one
message per `HeartbeatInterval`. The moment a setpoint expires is published at once, because
`socket1_slave_max_current_valid` changes with it.

### 13e. More entities are enabled by default

24 instead of 6: also the current sum, voltage, current and power per phase, frequency, power
factor, charging phases, operative, safe current, setpoint valid, setpoint in use and the
station max current. Home Assistant applies this only when it first sees an entity; on an
existing installation the entities it already knows stay as they were. L2 and L3 are enabled
on every station, because the registers do not tell how the station is wired.

### 13f. The dashboard shows only the enabled outputs

Replaces the three-state pill of story 7. An output that is not enabled (KNX switched off, MQTT
switched off or without a `Host`) is left out of the dashboard snapshot and gets no pill. An
enabled output has two states: connecting or connected. The snapshot's `outputs` entries are
`name` and `connected`; `enabled` is gone.

(Replaced by 13g.)

### 13g. The dashboard shows what the hub is connected to (2026-12-23)

Replaces 13f, the last clause of 13b and the "known limit" of story 7.

- **Switched on is what puts an output on the dashboard.** An output that is switched off (KNX
  by default, MQTT with `Enabled=false`) gets no pill. An output that is switched on gets one,
  also when it cannot run: MQTT without a `Host` is shown as "not configured", where 13f left
  it out. `IChargerOutput.IsSwitchedOn` is the configuration switch; `IsEnabled` still means
  "runs" and still decides which outputs get readings.
- **Grey means not connected.** Connected: a normal pill with a green dot. Anything else: the
  whole pill greyed with a grey dot and a word: "connecting…", "not configured". No amber and
  no red on a pill.
- **The charger has a pill too:** "Modbus", first in the row, "connected" when the most recent
  poll was answered with a reading and greyed "not connected" when it was not (and from
  start-up until the first reading). It is the polling loop's own result
  (`IChargerConnectionStatus`), not the Modbus library's connected flag.
- **The status no longer travels with the readings.** `outputs` is gone from the dashboard
  snapshot. The page asks `GET /api/status` at load and every 3 s:
  `{"source":{"name":"Modbus","connected":true},"outputs":[{"name":"MQTT","configured":true,"connected":true}]}`
  (switched-on outputs only, in registration order; names and yes/no values, no host, no
  credential). So the pills stay true while the charger is unreachable, which a status inside
  the reading could not do. When the hub itself does not answer, the pills say "unknown".

Unchanged: KNX connects when it has a value to send, so a switched-on KNX output says
"connecting…" until the first reading; KNX has no "not configured" state (a KNX output without
a `Host` is "connecting…").
