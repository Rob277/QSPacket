# QSPacket: Full Software Features & Roadmap

## Project Overview
QSPacket is a clean-room, FOSS, Linux-native (and cross-platform) packet radio node daemon with a browser-based management UI. It is protocol-compatible with BPQ/LinBPQ, TheNet X, and standard AX.25/NET/ROM networks. The daemon is written in C#/.NET 8 and can run headless on Linux (including Raspberry Pi / ARM SBCs and Docker) and on Windows.

## Core Design Decisions & Testing Strategy
* **Language/Framework:** C# / .NET 8 (self-contained executable + installer with documentation).
* **Primary Framing:** IL2P (with AX.25 v2.2 and FX.25 support for compatibility).
* **Services:** BBS, Chat, APRS, Winlink RMS (interface only), DX cluster (optional).
* **License:** Clean-room; no copying of proprietary code. We implement from public specifications only.
* **Testing Strategy (Staged):**
  1. Unit tests for frame encode/decode (AX.25, IL2P, FX.25, NET/ROM).
  2. Loopback (INTERNAL) port and simulated RF channel tests.
  3. Packet captures and synthetic/mutated frame fuzzing (AX25Toolkit).
  4. Interoperability checks against local LinBPQ and TheNet X nodes where available.

## Canonical Feature List (Deduplicated)

### Core Link Layer & Framing (Native Implementation)
* AX.25 v2.2 link layer (connected + UI frames, 3/7-bit seq, T1/T2/T3 timers) — **Native**
* IL2P framing (Reed-Solomon FEC, scrambling, packet-synchronous, KISS interface) — **Native**
* FX.25 FEC wrapper around AX.25 — **Native**
* KISS driver (serial, TCP, UDP; options: POLLED, CHECKSUM, ACKMODE, SLAVE, etc.) — **Native**
* `bpq32.cfg` importer (PORT/TNCPORT, KEYWORD=VALUE, comments) — **Native (clean-room parser)**
* Loopback (INTERNAL) port for testing — **Native**

### Routing & Node Commands (Native Implementation)
* NET/ROM L3/L4 (network header 15 bytes, transport 5 bytes, sliding window protocol, connect/info opcodes) — **Native**
* Routing tables, node aliases, quality values (0-255), route display — **Native**
* ROSE (X.25-style packet switching over AX.25, X.121 addressing) — **Native**
* INP3 over TCP (no NODES broadcasts on TCP) — **Native**
* TheNet X command compatibility (NODES, ROUTES, INFO, PARMS, idents) — **Native (command set)**
* FlexNet interop (cross-check node docs) — **Native (where documented)**
* Node commands: `C` (Connect), `I` (Info), `N` (Nodes), `R` (Routes), `P` (Ports), `STATS`/`S`/`S P`/`S S` (Stats), `LINKS` (Links), `Mheard`/`MH`/`MHV`/`MHU`/`MHL` (Mheard), `ATTACH`, `UNPROTO`, `LISTEN`, `CQ`, `NRR`, `PARMS`, `SYSOP` via `PASSWORD` — **Native**
* Config-driven commands/flags: `CTEXT`, `FULL_CTEXT`, `HFCTEXT`, `INFO.txt`, `NodeHelp.txt`, `BTEXT`, `BTINTERVAL`, `IDMSG`, `IDINTERVAL`, `BEACON`, `L2Compress`, `L4Compress`, `MAXLINKS`, `MAXNODES`, `MAXROUTES`, `MAXCIRCUITS`, `BUFFERS`, `AGWPORT`, `AGWSESSIONS`, `AGWMASK`, `TNCPORT` emulator, `M0LTEMapInfo`, `NOKEEPALIVES`, `BBSFLAG=NOBBS`, `QUALITY`, `MAXFRAME`, `TXDELAY`, `SLOTTIME`, `PERSIST`, `FULLDUP`, `SOFTDCD`, `TXTAIL`, `POLLDELAY`, `AUTOSAVE`, `SAVEMH`, `ENABLE_LINKED`, `C_IS_CHAT` — **Config/Importer (compatible settings)**

### Node Services & External Interfaces
* BBS (message store, user management, FBB-style forwarding, MBL/RLI, sysop message hold/approval) — **Native (compatible)**
* Chat (multi-user, BPQ/TheNet X compatible) — **Native (compatible)**
* APRS digipeater / APRS-IS interface — **Native (compatible)**
* Winlink RMS gateway (interface only; requires Winlink registration) — **External Interface**
* DX cluster (optional) — **Optional**
* Web management interface — **Native (we build our own)**
* `BPQMail` features (POP3/SMTP/NNTP, content filter, NTS, hold/approval, forwarding, white pages, housekeeping, logs, recycle bin, non-delivery) — **Native (compatible)**
* `RMS` gateway — **External Interface**
* `APRS` digi/IGate — **Native (compatible)**
* `DX cluster` — **Optional**
* `Telnet` server — **Native**
* `TCP/IP over AX.25` (AMPRNet) — **Native**
* `AXIP`/`AXUDP` — **Native**
* `BPQETHER` — **Native (ethernet BPQ)**
* `BPQVKISS` — **Native (virtual KISS)**
* `SCSTracker`/`WinRPR` — **External Interface (Robust Packet; we do not implement proprietary core)**
* `UZ7HO`/`QtSoundModem` — **External Interface (soundcard modem)**
* `VARA`/`ARDOP`/`Winmor`/`FreeDATA`/`FLDIGI`/`HAL`/`KAMP`/`MultiPSK` — **External Interface (non-AX.25 data modes; we support KISS/AGWPE/TCP interfaces, not proprietary cores)**
* `Rig Control` driver — **Native (Hamlib)**
* `SNMP` counters — **Native**
* Node maps (nodemap.g8bpq.net, nodes.ukpacketradio.network) — **Native**
* `M0LTEMapInfo` format — **Native**

### Management GUI & Config/Importer (Native)
* C#/.NET 8 daemon with REST/WebSocket API — **Native**
* Browser-based management UI — **Native**
* Setup wizard, port presets for TNC/modem setups — **Native**
* Config linter/validator — **Native**
* Backup and rollback — **Native**
* Hot config reload (without restart) — **Native**
* Live NODES/ROUTES topology view, link-quality stats — **Native**
* Live packet monitor — **Native**
* Node map registration (LOCATOR, MAPCOMMENT, EnableM0LTEMap, M0LTEMapInfo) — **Native**
* SNMP octet counters per port — **Native**
* CLI/console access — **Native**

### Operations, Telemetry & Compliance (Native)
* Hamlib rig control — **Native**
* SD-card-friendly throttled logging — **Native**
* RPi image / Docker support — **Native**
* TX watchdog / key-up limiter, RX audio silence detection — **Native**
* Amateur radio compliance (station ID timers, beacon limits, no encryption on RF) — **Native**
* Simulated RF channel, config/route dry-run simulation — **Native**
* Frame fuzzing (AX25Toolkit, synthetic/mutated frames, loopback) — **Native**

## Phased Roadmap with Exit Criteria

### Phase 1: Core Daemon, Link Layer & Config Importer
* **Goal:** C#/.NET 8 daemon skeleton, REST/WebSocket API, AX.25 v2.2, IL2P, FX.25, KISS driver, `bpq32.cfg` importer, loopback port, CLI/console.
* **Exit Criteria:** Config importer parses sample `bpq32.cfg`; AX.25/IL2P frame encode/decode unit tests pass; loopback works; daemon starts headless.

### Phase 2: NET/ROM Routing & TheNet X Compatibility
* **Goal:** NET/ROM L3/L4, routing, ROSE, INP3, TheNet X commands, browser UI scaffolding.
* **Exit Criteria:** Inter-node frames route correctly (loopback/simulated); command responses match verified behavior; basic UI can view NODES/ROUTES.

### Phase 3: Services (BBS, Chat, APRS, RMS, Winlink)
* **Goal:** BBS (FBB forwarding), chat, APRS, RMS (interface), DX cluster, full UI.
* **Exit Criteria:** BBS/chat works with simulated peers; RMS flow documented; UI can configure ports and view telemetry.

### Phase 4: GUI/UX & Installer
* **Goal:** Full browser UI, installer with docs, hot reload, backup/rollback.
* **Exit Criteria:** Installer produces working node; UI configures ports and views telemetry; hot reload works.

### Phase 5: Operations & Advanced
* **Goal:** Dire Wolf/UZ7HO/VARA (interface), node maps, SNMP, logging, fuzzing, compliance.
* **Exit Criteria:** Node runs on RPi/Docker; frame fuzzing passes; compliance checks pass.

## Verified Sources
* [BPQ32 Documentation](https://www.cantab.net/users/john.wiseman/Documents/BPQ32.html)
* [BPQCFGFile](https://www.cantab.net/users/john.wiseman/Documents/BPQCFGFile.html)
* [NodeCommands](https://www.cantab.net/users/john.wiseman/Documents/NodeCommands.html)
* [KISS](https://www.cantab.net/users/john.wiseman/Documents/KISS.html)
* [AX.25 v2.2 PDF](https://www.ax25.net/AX25.2.2-Jul%2098-2.pdf)
* [Linux ax25(4)](https://manpages.debian.org/testing/ax25-tools/ax25.4.en.html)
* [IL2P Spec](https://packet-radio.net/wp-content/uploads/2020/10/il2p-specification0-4.pdf)
* [FX.25 Wikipedia](https://en.wikipedia.org/wiki/FX.25_Forward_Error_Correction)
* [NET/ROM Protocol PDF](https://ham.packet-radio.net/packet/NetRom/NetRomProtocol.pdf)
* [TheNet X User Doc](http://www.db0eam.de/doku/tn.pdf)
* [AX25 HOWTO](https://www.tldp.org/HOWTO/AX25-HOWTO/x61.html)
* [NetromTCP](https://www.cantab.net/users/john.wiseman/Documents/NetromTCP.html)
* [AX25Toolkit](https://github.com/solariun/AX25Toolkit)
* [OARC wiki packet:bpq](https://wiki.oarc.uk/packet:bpq)
* [OARC wiki packet:xrouter:about-xrouter](https://wiki.oarc.uk/packet:xrouter:about-xrouter)
* [Winlink RMS Setup PDF](https://winlink.org/sites/default/files/RMSE_FORMS/rms_packet_dual_mode_single_radio_setup_0.pdf)
* [Dire Wolf Doc](https://github.com/wb2osz/direwolf-doc)
