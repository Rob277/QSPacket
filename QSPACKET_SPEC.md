# QSPacket — Specification

**Status:** Current. Supersedes `QSPacket_Full_Spec.md`, `QSPacket/QSPACKET_FULL_SPEC.md`
and `QSPacket/FULL_SWAP_SPEC.md`, which describe a .NET 8, from-scratch protocol
stack that is no longer the plan. Those three documents and the prototype they
describe have been removed from the tree and remain in git history.

**Last corrected:** 7 December 2026

---

## 1. What QSPacket is

A cross-platform packet radio node and BBS with a desktop interface, for sysops
who want BPQ-class capability without BPQ's learning curve.

Three things define it:

1. **A desktop application.** Not a daemon with a web panel. The sysop runs it
   on their own machine, configures it through a wizard, and sees live state in
   a real window.
2. **A plain-English assistant.** A small local model translates "show me the
   ports" into node commands. Nothing like this exists in packet radio.
3. **Pure RF by default.** Every path that reaches the internet is off until
   the sysop turns it on, and says so.

Protocol interop is a requirement, not a differentiator. The protocol layer is
already solved (see §4) and QSPacket consumes it rather than reimplementing it.

---

## 2. Corrections to the previous specification

The previous specs contained claims that are now wrong. Recording them here so
they do not mislead later work.

| Previous claim | Reality | Consequence |
|---|---|---|
| ".NET 8" | .NET 8 reached end of support on 10 November 2026. .NET 10 is the current LTS, supported to November 2028. | Target `net10.0`. |
| "Clean-room implementation from public specifications only" | The protocol engine is now consumed as libraries. | Licence changed from MIT to AGPL-3.0-or-later, which those libraries require. |
| "AX.25 v2.2 — Native implementation" | `Packet.Ax25` provides a complete, interop-tested codec and session machine. | Not reimplemented. |
| "IL2P framing — Native" | `M0LTE.Il2p` provides it. | Not reimplemented. |
| "FX.25 FEC wrapper — Native" | **No .NET library provides FX.25.** `M0LTE.Fec` supplies the Reed-Solomon primitives it needs, but the framing is ours to write. | Genuinely new work, not yet started. |
| "KISS driver — Native" | `Packet.Kiss`, `Packet.Kiss.Serial`, `Packet.Kiss.NinoTnc`. | Not reimplemented. |
| "NET/ROM L3/L4 — Native" | `Packet.NetRom`, with BPQ/XRouter quirk profiles. | Not reimplemented. |
| "License: MIT" | AGPL-3.0-or-later. | See §8. |
| "LLM Integration: HTTP/JSON (Ollama/OpenAI compatible)" | Local-first: download a pinned GGUF on request, run it in-process via llama.cpp. Remote endpoints are an explicit opt-in. | See §6. |
| "License-class based HF/VHF/UHF port access" | Correct, and the port's band must be stated explicitly. An unstated band is treated as HF. | See §5. |
| "MainWindow / SetupWizard / SetupMenu as separate windows" | Still the plan. | Unchanged. |
| "PortManager stub, no read loop" | Being replaced with real transports. | See §5. |
| `project_plan.md` describes a Python BPQ emulator | Stale and unrelated. | Deleted. |

---

## 3. Technology

| Layer | Choice | Why |
|---|---|---|
| Language | C# 13 / **.NET 10 (LTS)** | .NET 8 is EOL. The protocol libraries require `net10.0`. |
| UI | Avalonia 12 (MIT) | Cross-platform, mature, targets `net10.0`. |
| MVVM | CommunityToolkit.Mvvm 8.4 | Source-generated properties and commands. |
| Protocol engine | `Packet.*` and `M0LTE.*` packages | Interop-tested; see §4. |
| Config | Custom `qspacket.cfg` reader/writer | BPQ format; lossless round-trip. |
| LLM | llama.cpp via `LLamaSharp` (MIT) | In-process, no server, no network. |
| Local model | Qwen2.5-1.5B-Instruct (Apache 2.0), GGUF quantised | Small enough to ship; sysop-replaceable. |
| Packaging | Self-contained single file per RID | Verified: 71 MB on `win-x64`. |

**Build:** `build.cmd` (Windows) or `build.sh` (Linux/macOS). Both locate a .NET 10
SDK deliberately, because Windows resolves PATH machine-first and a machine with
an older SDK will otherwise pick the wrong one. `global.json` pins the version.

---

## 4. The protocol engine

Consumed from NuGet, not written here. Every layer below was verified working on
Windows/.NET 10 — see `QSPACKET_SPIKE_FINDINGS.md` for the 69-check spike.

| Capability | Package | Licence |
|---|---|---|
| AX.25 v2.2 codec, session machine, 5 interop profiles | `Packet.Ax25` | AGPL-3.0-or-later |
| AX.25 spec-derived SDL state tables | `Packet.Ax25.Sdl` | BSD-2-Clause |
| Frame transport contract | `Packet.Ax25.Transport.Abstractions` | AGPL-3.0-or-later |
| KISS framing, ACKMODE, multi-drop, TCP | `Packet.Kiss` | AGPL-3.0-or-later |
| Serial KISS | `Packet.Kiss.Serial` | AGPL-3.0-or-later |
| NinoTNC extensions | `Packet.Kiss.NinoTnc` | AGPL-3.0-or-later |
| NET/ROM L3/L4 + INP3 | `Packet.NetRom` | AGPL-3.0-or-later |
| FBB forwarding (B1F/B2F) | `Packet.Fbb` | AGPL-3.0-or-later |
| IL2P v0.6 codec | `M0LTE.Il2p` | GPL-3.0-or-later |
| DSP (FFT, FIR, resampling) | `M0LTE.Dsp` | AGPL-3.0-or-later |
| FEC (Reed-Solomon, CRC) | `M0LTE.Fec` | AGPL-3.0-or-later |
| Rig control (optional) | `M0LTE.Rig`, `.Hamlib`, `.Flrig` | AGPL-3.0-or-later |
| Radio control: RSSI, DCD, PTT | `Packet.Radio` | AGPL-3.0-or-later |

### What this changes about the work

The original roadmap put protocols first. That is now the shortest part. The
order inverts:

1. Config, node state, diagnostics — **done**
2. Port management and transports — **in progress**
3. Callsign/licence database and access policy
4. Avalonia UI: wizard, menus, live tables
5. LLM assistant
6. Built-in modem

### Genuinely still to write

- **FX.25 framing.** No library provides it. `M0LTE.Fec` supplies Reed-Solomon;
  the frame layout, correlation tags and padding are ours. Lower priority than
  IL2P, which is already available and is what current networks use.
  Until that is written, a `TYPE=SOUNDCARD` port can hand FX.25 transmission to
  Dire Wolf with `FX25TX` (0 off, 1 size-based, 16/32/64 parity bytes); Dire Wolf
  decodes FX.25 received without any setting. This is Dire Wolf's implementation,
  not ours, and applies only to soundcard ports.
- **IL2P framing.** Same arrangement: `IL2PTX` on a soundcard port asks Dire Wolf
  to send IL2P (1 = recommended FEC, 2 = the older, weaker one), and reception
  is automatic. IL2P is not compatible with plain AX.25, so both ends of the link
  must use it. QSPacket does not frame IL2P itself, although `M0LTE.Il2p` could:
  a KISS port's layer 2 belongs to the TNC it talks to.
- **Weak-signal modems.** 300 baud HF packet is a per-port modem choice
  (`MODEMSPEED=300`), written as Dire Wolf's `MODEM 300 1600:1800 7@30 /4 D`. For
  an HF link with ARQ, ARDOP is the modem QSPacket runs itself, at 200-2000 Hz.
- **ROSE/X.25.** No library. Rarely deployed; low priority.
- **Internet gateway (TCP/IP over AX.25).** Not implemented, and there is no
  switch for it: `INTERNETGATEWAY` was removed rather than left inert. A
  configuration that still sets it gets a warning at load time, and the line is
  dropped the next time the configuration is written.
- **APRS-IS, node map, SNMP and telnet.** Implemented. APRS is gated on one
  named radio port with loop suppression; the node map uses BPQ's UDP AX.25
  report; SNMP is a read-only v1 agent over MIB-II; the telnet console offers
  the node prompt and leaves privilege to `PASSWORD`.
- **The callsign/licence database.** Not a protocol concern; see §7.
- **The LLM assistant.** See §6.

---

## 5. Ports and access policy

### Port types

| Type | Transport | Notes |
|---|---|---|
| `KISS` + `COMPORT` | Serial | `Packet.Kiss.Serial`. Windows `COMx`, Linux `/dev/ttyUSBx`. |
| `KISS` + `TCPPORT` | TCP | `Packet.Kiss`. Dire Wolf, QtSoundModem, NinoTNC over TCP. |
| `AXUDP` + `UDPPORT` + `IPADDR` | UDP | `Packet.Axudp`. RFC 1226 form: bare AX.25 body + FCS over UDP. Interoperates with LinBPQ's BPQAXIP, XRouter, ax25ipd. One peer per port; datagrams from any other sender are rejected. Gated by `AXIPUDP` in Setup. |
| `INTERNAL` | Loopback | For testing with no hardware. Never licence-gated. |

Ports are configured in `PORT`/`ENDPORT` blocks and reported live in the PORTS
table. A port with no hardware behind it reports **inactive with a reason**; it
never reports up speculatively.

### Winlink bearers

Winlink's B2F exchange is transport-neutral (`RmsExchange`), so the same mailbox
and forwarding engine serves both bearers:

- **VHF/UHF** — AX.25 (and FX.25) through a packet port, as above.
- **HF** — ARDOP. The modem owns the ARQ state machine and retransmission;
  QSPacket is its host. `ARDOPMODEM` selects where that modem runs:
  - `EXTERNAL` (default) hosts a separate `ardopcf` over its TCP host interface:
    CR-terminated commands on `ARDOPCMDPORT` (8515) and framed session data on
    `ARDOPDATAPORT` (8516). `ARDOPHOST` names the machine running it.
  - `INTERNAL` runs the managed modem inside QSPacket on this PC's soundcard,
    with `ARDOPCAPTURE` (an index or part of the device name) and
    `ARDOPPLAYBACK` (a device number; 0 is the system default). It keys the
    radio with `ARDOPPTT` = `VOX`, `RTS` or `DTR`; `ARDOPPTTPORT` names the
    serial port for the latter two. `ARDOPGRID` supplies the locator for ID
    frames. Internally it serves the same loopback host interface, so nothing
    above the modem changes. This path needs Windows soundcard access.

  On the data socket each host block is `[2-byte big-endian length][payload]`;
  the modem tags blocks coming back as `ARQ`, `FEC`, `ERR` or `IDF`, and only
  `ARQ` is session data. `ARDOPENABLED`, `ARDOPCALL`, `ARDOPBW` (200/500/1000/2000
  Hz) and `ARDOPBUSYBLOCK` configure the gateway. One ARQ session at a time, as
  HF is half-duplex; a modem-reported `DISCONNECTED` ends the session
  immediately.

  The station also calls out: a sysop's `HFCALL <callsign>` places a B2F call
  over ARDOP and exchanges the mailbox's queued mail, so the same node answers
  inbound Winlink clients and polls another station on HF. Outbound calls use
  `ARQCALL`, and a refused, failed or timed-out call releases the modem rather
  than leaving it busy. An external modem link is supervised: if ardopcf
  restarts, the node reconnects with backoff instead of staying silently off
  air.

### CMS relay

The gateway's own mail can also be exchanged with the Winlink CMS. This is the
only part of the gateway that opens an internet connection, so it is off by
default (`CMSPOLL=0`).

| Directive | Default | Meaning |
|---|---|---|
| `CMSPOLL` | `0` | Minutes between CMS exchanges; `0` leaves the relay off. |
| `CMSPASSWORD` | empty | The gateway account's Winlink password, used by the CMS secure login. This is the account password, not the API access key. |
| `CMSHOST` | `cms.winlink.org` | CMS host. |
| `CMSPORT` | `8772` | CMS TLS port. |

With `WINLINKRMS=1`, a password and a non-zero interval, the relay signs in at
startup and then every interval: TLS, the `;PQ:` salted MD5 challenge/response
(the wl2k-go/paclink-unix exchange), the CMS gateway's `;FW:` forwarder list,
`;PR:` and the `; WL2K DE <call>` handshake, then a normal B2F caller session
for queued mail in both directions. Outbound mail is committed as forwarded to
`WL2K` only after the CMS acknowledges it. A missing password or a rejected
login leaves the relay stopped and the reason in the console; mail stays in the
mailbox. Winlink's authorisation of the callsign as a gateway is outside the
node's control and is reported honestly.

### Client interoperability and remaining verification

A real Pat 1.1.0 client has exchanged mail both ways with the telnet P2P
listener. Two wire details matter for Winlink clients: the SID must advertise
`B2` (QSPacket's own FBB style emits `B12`, rewritten centrally to `B2FHM$` for
Winlink sessions), and the SOH header offset is sent as bare digits rather than
FBB's space-padded field, which Pat rejects as unparseable.

Winlink Express uses the same B2F link through its **Telnet P2P** session:
add a station with the QSPacket host (`127.0.0.1` when it runs on the same PC)
and `RMSTELNETPORT`, compose the message as **Peer-to-Peer**, open the session
and start it. Winlink Express has not been run against this node here because
it is an interactive Windows application that needs a Winlink account; the
procedure is recorded so the test is repeatable, not claimed as passed.

ARDOP client interoperability needs two endpoints sharing an audio path: Pat or
Winlink Express with their own ARDOP modem, and QSPacket's `INTERNAL` or
`EXTERNAL` modem. Without a radio or a loopback sound device that path cannot
be exercised, so ARDOP remains verified only off-air (host protocol, framing,
session exchange).

### Testing a CMS credential

`CMSTEST` is a sysop node command. It connects to `CMSHOST:CMSPORT` over TLS,
performs the secure-login exchange, reports the forwarder list, and disconnects
without offering, storing or marking any message. A wrong password is reported
with the CMS's own refusal. It is the intended first step after entering
`CMSPASSWORD`, before enabling `CMSPOLL`.

### Band classification and HF gating

Each port states its band explicitly:

- `BAND=Hf` — 160 m through 10 m.
- `BAND=VhfUhf` — 6 m and up.
- `BAND=NonRadio` — INTERNAL, TELNET. Never gated.

**An unstated band is treated as HF**, which is the restrictive default, and the
parser warns because that silently limits who can connect. (The config currently
in this workspace has a VHF port with no `BAND` set — exactly this case.)

HF ports require **General class or higher**. VHF/UHF requires Technician or
above. Two per-port overrides exist:

- `ALLOWRESTRICTEDCLASSES=1` — exempts the port. Intended for **10 m**, where a
  Technician may operate FM above 28.5 MHz and CW/data in the 28.0–28.5 MHz
  segment. Only the sysop knows the actual frequency and mode, so the decision
  is theirs. 10 m remains classified as HF by default.
- `ALLOWCALLS=` / `DENYCALLS=` — explicit per-port lists. Deny wins.

### NET/ROM on HF

Off by default (`NETROMONHF=0`). NODES broadcasts are frequent and unsuited to
HF. The sysop may enable it, and is warned when they do.

### NET/ROM routing (implemented)

Level-3 routing runs in `NetRomService`, which hosts the `Packet.NetRom`
engine rather than reimplementing it. The engine owns route quality,
obsolescence, the route cap and the NODES wire codec; the service connects it
to the node.

- **Ingest.** Every frame the port layer delivers is inspected, because a NODES
  broadcast is addressed to the literal callsign `NODES` and is meant to be
  read by any node that hears it. A frame qualifies only when it is a UI frame,
  carries PID `0xCF`, and is addressed to `NODES`.
- **Quality.** The advertised quality is degraded by the path quality to the
  advertising neighbour, per the canonical multiplicative formula. A two-hop
  route therefore never looks as good as a direct one.
- **Self-guard.** A route to ourselves is never learned, whether advertised as
  an entry or arriving as the broadcast's originator. The second case matters
  because the engine learns the originator as a direct neighbour, so hearing
  our own transmission back — through a repeater, a loopback, or a spoofed
  callsign — would otherwise create a route to ourselves through ourselves.
- **Broadcast.** Our own node is always advertised; without it no other node
  learns we exist and the node could reach out but never be reached. Learned
  destinations are re-advertised onward, except any route that forwards through
  us, which would be a loop.
- **Expiry.** The table is swept once per broadcast interval. `OBSINIT` is how
  many intervals a route survives without being re-heard.
- **Display.** The runtime's routing table is a mirror of the engine's snapshot,
  published through `NodeRuntime.PublishRoutes` so the Nodes and Routes displays
  refresh. The engine is the only writer; the mirror is replaced wholesale, so a
  route the engine has purged cannot linger in the UI.

Tuning directives, all with the canonical NET/ROM defaults: `NODESINTERVAL`,
`OBSINIT` (6), `OBSMIN` (4), `MINQUAL` (0), `MAXNODES` (1024), `NODESPACLEN`
(unset, meaning the canonical 11 entries per frame). `OBSMIN` above `OBSINIT`
would mean no route is ever advertised, so the parser corrects it and warns.

The `NETROM` console command reports routing state and the tuning in force;
`NODESTEST` injects a synthetic broadcast through the real ingest path, so a
sysop can prove routing works without waiting for a neighbour. It transmits
nothing, and says so.

**Connects across the network are built.** `C <call>` or a destination alias
resolves the best route, opens an AX.25 link to the neighbour that carries it,
opens an L4 circuit over that link, and bridges the caller into the circuit:
typed text leaves as circuit data, and every circuit packet goes out through
the interlink. A station that arrives on a circuit is handled exactly like one
that dialled this node, so it can type `BBS` or `CHAT` and be answered.
Interlinks are kept per (port, neighbour) and reused, and are dropped when the
neighbour stops answering INP3 probes. Circuits are covered by
`NetRomRoutedConnectTests` and `NetRomCircuitTests`.

### Access control placement

Licence checks live in the **core**, not the LLM. The assistant translates
English into validated actions; it cannot grant privilege, bypass a port policy,
or reach around the access layer. Sysop privilege is granted only through an
explicit core call after a password check.

An AX.25 callsign is an **asserted** identity, not an authenticated one. A
licence lookup means "this callsign matches a licence record", never "this
person is that licensee".

---

## 6. The LLM assistant

### Behaviour

- **Immediate, no confirmation:** questions, troubleshooting, read-only queries
  (`STATUS`, `PORTS`, `APPS`, `NODES`, `ROUTES`, `WARNINGS`, `UNMAPPED`, config
  inspection), and drafting text responses for a node application.
- **Confirmation required:** anything that transmits over RF or changes config,
  port or bridge state. Confirmation is a compact inline preview bar
  (`Enter` to confirm, `Esc` to cancel), not a modal.
- **Never:** grants sysop privilege; transmits unsolicited; follows up on its own.

### Runtime

Local-first. The suggested model is Qwen2.5-1.5B-Instruct (Apache 2.0) as a
quantised GGUF, run in-process via `LLamaSharp`. The default package carries no
weights: the sysop downloads one from Setup → Models on request, or an offline
installer ships a GGUF in `models/`. No server, no network, no API key. The sysop
may substitute any GGUF model, and may point at a remote OpenAI-compatible
endpoint as an **explicit opt-in** — off by default, like every other network
path.

Fetching weights is the assistant's only network path of its own: Setup → Models offers the catalogue by hardware tier, a download starts only from that button, and the file is renamed into place only after its SHA-256 matches the pinned value. Install is disabled for an entry whose architecture needs a newer inference runtime than the build pins, so the tab cannot offer a download the node has no way to load. Nothing is fetched at startup or on a timer.

Disabled by default (`LLMENABLED=0`). Enabling without a model path warns.

---

## 7. Callsign and licence data

Three modes, chosen at setup and changeable later:

| Mode | Behaviour | Network access |
|---|---|---|
| `FullLocalDatabase` | Ship the FCC amateur database locally. | None after install. |
| `CacheWithLookup` | Small cache; unknown callsigns looked up on demand. | Only if `CALLSIGNDBLOOKUP=1`. |
| `CacheOnly` | Unknown stays unknown. **Default.** | None. |

Refresh (`CALLSIGNDBREFRESH`) and on-demand lookup (`CALLSIGNDBLOOKUP`) are
separate opt-ins, both off by default.

Source: FCC ULS amateur data (`a_amat.zip`, ~337 MB compressed) built into a
local index. Callook.info as an optional lookup fallback. Store only what is
needed — callsign, licence class, status, optional greeting name — never
addresses. Record the source and freshness of every record.

---

## 8. Licence

**AGPL-3.0-or-later.**

The original choice was GPL-2.0-or-later, specifically to permit Dire Wolf
integration. That reasoning is now inverted: GPLv3 §13 and AGPLv3 §13 each
permit combining a GPLv3 work with an AGPLv3 work, so an AGPL QSPacket still
integrates Dire Wolf — *and* can use the `Packet.*` libraries, every one of
which is AGPL-3.0-or-later. GPL-2.0-or-later would have blocked all of them.

Full dependency audit in `QSPACKET_SPIKE_FINDINGS.md`. Every dependency is
AGPL-3.0, GPL-3.0, BSD or MIT. Nothing incompatible.

The AGPL's network clause means a modified QSPacket offered as a network service
must offer its source to users. That is the intent: a node's operator shares
their improvements with the network.

---

## 9. Repository layout

```
QSPacket.sln
build.cmd, build.sh          build scripts that pin the SDK
global.json                  SDK version pin
src/QSPacket.Core/           protocol-independent core (no UI dependency)
  Config/                    qspacket.cfg models, parser, layout
  Node/                      node state, routing, tables
  Ports/                     transports and port manager
tests/QSPacket.Core.Tests/   xUnit
packaging/                   Debian .deb build for linux-x64 and linux-arm64
models/                      downloaded weights, plus MODEL-NOTICE.txt
_spike/                      throwaway feasibility spike
```

The core has **no Avalonia dependency**. A Kestrel web host can serve the same
state later without either layer knowing about the other.

---

## 10. Non-negotiable rules

Each is enforced by a test.

1. **Pure RF by default.** All eight network bridges off; unrecognised values
   fail *closed*.
2. **Lossless config.** Load and save without changes reproduces the file byte
   for byte. Verified against the real config in this workspace by SHA-256.
3. **Honest state.** No fake traffic, links or hardware. Inactive ports carry a
   reason. Unmeasured signal is null, not zero. Config problems surface with
   line numbers.
4. **Access control in the core.** Never in the LLM, never bypassable by it.
5. **No stubs in shipping paths.** A menu item either works or is absent.

---

## 11. Roadmap (superseded by README.md)

| Phase | Contents | State |
|---|---|---|
| 1 | Config system, node state, diagnostics | **Done** — 557 tests |
| 2 | Ports: KISS serial/TCP, loopback, Dire Wolf soundcard, port manager | **Done** |
| 3 | Callsign/licence database, access policy | **Done** |
| 4 | Avalonia UI: wizard, menus, live tables, BBS | **Done** |
| 5 | LLM assistant | **Done** |
| 6 | Built-in modem (Dire Wolf, PTT config, UI) | **Done** |
| 7 | BBS forwarding (FBB B2F), idle timeout, sysop commands | **Done** |
| 8 | FX.25, ROSE, packaging, installers | Not started |
| 9 | Linux/Pi packaging, .deb | **Built and installed for amd64, built for arm64** — both built on Ubuntu 24.04 (265-266 files, no bundled weights, `ldd` clean on amd64); the amd64 package installs via `apt` with `Depends` resolved and its installed binary maps the main window under Xvfb. Not run with real audio/radio hardware, and arm64 not run on ARM hardware. No `/usr/bin` entry |
| 10 | Live radio test | Not started |

### Interop targets

BPQ/LinBPQ and TheNet-X for NET/ROM; LinBPQ mail for FBB forwarding. Publish
only tested compatibility claims.

---

## 12. Open questions (see README.md for current status)

Most have been resolved since this spec was written. Consult README.md for the current state.

- **Model distribution.** Bundling a quantised Qwen adds ~1.1 GB to the
  installer. Download on first run keeps the installer small but adds a network
  dependency at setup, which sits awkwardly with "pure RF by default". Leaning
  toward bundling as an optional component.
- **Dire Wolf integration.** Bundling raises GPL obligations and a versioning
  burden. Leaning toward documented KISS interop — the sysop runs Dire Wolf,
  QSPacket connects over TCP — with bundling as a later convenience.
- **10 m policy.** Currently a per-port `ALLOWRESTRICTEDCLASSES` flag. A
  frequency-aware band plan would be better but needs real band-plan data.
