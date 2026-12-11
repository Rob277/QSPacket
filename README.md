# QSPacket

[![CI](https://github.com/Rob277/QSPacket/actions/workflows/ci.yml/badge.svg)](https://github.com/Rob277/QSPacket/actions/workflows/ci.yml)

A modern, cross-platform packet radio node and BBS with a desktop UI, for sysops who want BPQ-class capability without BPQ's learning curve.

![QSPacket's main window](docs/screenshot.png)

The main window on the `ui/visual-appeal` branch, captured 11 December 2026 at
the 1200x780 design size in the default theme, with two sample ports and no
stations connected. The sidebar chooses the workspace: **Dashboard** shows the
node, its radio interfaces and anything that needs attention, **Console** holds
the command line and the station sessions, and **Network** holds the full-width
tables and the traffic monitor.

## Five minutes to a node that answers

1. **Install.** Windows: run the offline installer from a pre-release. Linux: install the `.deb`, or build with `build.cmd Release` and run `out/<platform>/QSPacket`.
2. **Name the node.** On the first start the Setup Wizard asks for a callsign and an alias. `W1ABC-7` is enough to begin; the alias is six characters or fewer.
3. **Say how the computer reaches the radio.** The wizard's Radio page offers five choices — a soundcard interface, a TNC with a serial cable, a modem program, a Mercury or Data2G modem, or no radio yet — and sets the port for you. Every value stays editable on the Ports page, where a starting point can also make two Dire Wolf ports.
4. **Press Apply.** The wizard shows what it will write. The node then opens the port; a port that cannot open says why in the PORTS card, names the link that failed and says what to check.
5. **Check the node.** **Check this node** in the station card prints one line per fact — callsign, ports, licence database, assistant model, audio device and PTT — then a sentence saying whether the node is ready. It runs nothing and keys nothing, and **Copy report** puts the same lines on the clipboard as one block, ready to paste when you ask for help.
6. **Connect.** From another station, connect to the node's callsign, or type `C <call>` in a session. `I` prints the node's information and `B` enters the BBS.

More detail is under [Quick start](#quick-start) and [Configure a port](#configure-a-port).

**Status:** pre-release — functional but not yet field-tested. Every layer has been tested in isolation. The next step is a live on-air test.

## What it does

### At a glance

- **Node** — AX.25 sessions, NET/ROM routing, and KISS or soundcard ports.
- **NET/ROM connects** — `C <call>` takes the best route and bridges the caller in.
- **INP3 routing** — a measured route beats a guessed one.
- **BBS** — personal mail, bulletins and FBB forwarding.
- **Applications** — the aliases a caller can reach, each with a lamp.
- **Soundcard modem** — Dire Wolf, started and configured for you.
- **Assistant** — optional, local, and off by default.
- **Licence-gated HF** — General class or higher for HF ports.
- **Commands** — `NODES`, `C`, `B`, `FWD`, `BYE`: what a packet operator knows.
- **Map** — the stations this node can place on a grid.
- **Statistics** — one row per day, kept in `stats.json`.
- **Topology** — a read-only view of the routing table.
- **Forwarding queue** — why each peer's mail is or is not moving.
- **Forwarding schedule** — backoff, a retry limit and an hour window.
- **Logs and notices** — save diagnostics, read the log, see a notice.

[The detail](#the-detail) explains each one.

### The detail

- **Node** — AX.25 connected-mode sessions, NET/ROM routing, ports (serial KISS TNC, TCP KISS modems, soundcard via Dire Wolf)
- **NET/ROM connects** — `C <call>` or a destination alias takes the best route, opens an AX.25 link to the next node, opens an L4 circuit over it and bridges the caller into the circuit. A station that arrives over a circuit is handled exactly like one that dialled this node
- **INP3 routing** — `INP3=1` probes neighbours with L3RTT frames, ingests RIF metrics from other nodes and prefers a route with a measured time over one known only by quality. Measured routes are advertised back to neighbours in RIF datagrams, and the Setup Menu has the switch. RIFs go only to neighbours that have shown they speak INP3 (by answering a probe or sending routing information), so a classic NET/ROM node such as TheNET still sees nothing but ordinary NODES broadcasts
- **BBS** — personal mail and bulletins, FBB-style command surface (`L`, `R`, `S`, `K`, `B`), FBB B2F forwarding to other BBSes
- **Applications** — the aliases a caller can reach: BBS, CHAT, RMS, DX and command-only slots, each switched on or off and each with a main-screen indicator lamp. See [Applications](#applications-the-aliases-callers-can-reach)
- **Soundcard modem** — QSPacket launches Dire Wolf as a managed subprocess. Configure the Dire Wolf binary (`DIREWOLFPATH`, with a Browse button, or the copy on PATH), audio device, modem speed (1200/9600 baud), and PTT method (CM108/GPIO/RTS/DTR) from the UI
- **LLM assistant** — optional. No weights are bundled in the default package; the suggested model is Qwen2.5-1.5B-Instruct Q4_K_M (about 1.1 GB, Apache-2.0), which Setup → Models downloads on request and an offline installer can carry in `models/`. The Windows installer carries the smallest, Qwen2.5-0.5B-Instruct (about 469 MB), and offers the other models on a page of its own (see *Windows: an offline install*). It runs locally without network access when enabled. Leave the model override blank in Setup to use the installed model; an explicit path or remote URL overrides it. A GGUF dropped into a `models` folder beside the application is found automatically, as is one beside the configuration file; with no model installed the assistant stays off and the node is unaffected. The assistant is **off by default** and runs locally. As the control operator you are responsible for anything it sends under your call sign. Existing model paths remain unchanged. See `models/MODEL-NOTICE.txt` for provenance and licence. A model chosen to fit the hardware floor will understand less: Setup says what the chosen model handles poorly, and the assistant repeats it once when it starts. Setup → Models lists the suggested models by hardware tier; choosing one downloads it on request, from a URL pinned to a repository commit and checked against a recorded SHA-256, and refuses any entry whose hash is missing. Install stays disabled for a model the pinned inference runtime cannot open, so a pick always ends in something the node can run. The assistant may run read-only commands, and may propose a connect, BBS, chat, `PASSWORD` or `BYE` after a confirmation; it cannot change settings, forwarding peers, ports or services. One request is abandoned after 45 seconds, and a caller gets at most 8 requests a minute.
- **Licence-gated HF access** — General class or higher for HF ports. Per-port overrides for 10 m and allow/deny lists
- **Calling conventions** — commands a packet operator knows: `NODES`, `ROUTES`, `PORTS`, `MHEARD`, `C <call>` to connect, `B` for the BBS, `FWD <call>` to forward mail, `BYE` to leave. The full list is in [docs/commands.md](docs/commands.md), which is generated from the command server and checked by a test so it cannot drift; `HELP` at the node prompt prints the same lines
- **Map** — View → Show the map plots the stations this node can place on a plain Maidenhead grid: the node itself from its locator, and every station whose position it really knows. A point shows its call, its square, the distance from the node and the bearing, and the list beside it is ordered by distance. The grid is labelled with four-character squares, the header names the node's own four-character grid square (the plot is centred on it, not on the longer locator), a scale bar gives the size, and the window says plainly that it is a plot on a grid and that no map imagery is downloaded. When nothing can be placed, the lists say so rather than standing empty. Filters: by kind (neighbours, heard, APRS) and a tick that keeps stations with no locator in the list, where they read `no locator` instead of being drawn at a guess. APRS positions are read from the packets the gateway already gates: only the plain uncompressed position format is understood, and a packet it does not understand is ignored rather than half-read. A position is forgotten after a day, so a station that moved yesterday is not drawn where it was.
- **Statistics** — View → Show the statistics opens the day file: one row per kept day with frames out and in, stations seen, connects accepted and refused, messages, forwards and uptime, a totals line, and a bar for every day with the oldest on the left. The record is a sample of the counters the node already keeps, taken once a second and written at most once a minute to `stats.json` beside the configuration, so a busy port pays nothing for being measured. What is kept is one record per UTC day; `STATSRETENTION=<days>` sets how many days, including today, are kept (default 90, 0 keeps today only, up to 3650). A missing or broken file reads as an empty history rather than stopping the node, and the window names the file and the retention it is honouring. Nothing in the file quotes a message or a line.
- **NET/ROM topology** — View → Show the NET/ROM topology opens a read-only reading of the routing table. The header names the local node (call, alias, locator), the destinations, routes and neighbours, how many routes are in the expiry countdown, and whether INP3 is on. Each route line shows the destination and alias, the next hop, the port, the quality, the hop count when INP3 measured one (`hops not known` otherwise), whether it came from INP3 or a NODES broadcast, the measured time (`not measured` rather than a zero), and how long it has left. Expiry is the route's obsolescence count times the NODES interval (set in Setup → Network), because that count is what the engine acts on: a route at zero says `due to expire now`. Next hops show the port they were heard on and when, or `not in the heard list` when the heard table no longer holds them. Below that is every routing line from the last hour, newest first, capped at 200. Filters: port, a minimum quality (128 or 192) and a search on a call or alias. Nothing here changes a route, sends a broadcast or touches INP3.
- **Forwarding queue** — View → Show the forwarding queue opens one block per configured peer: the messages waiting (number, sender, size, age, priority), the next attempt in words, why the mail is not moving (held, forwarding is off, the peer's own interval has not elapsed, outside its window, a session to that peer is open, backing off after a failure, or out of tries), the attempts and errors the node keeps, sent and received totals, and a transcript of the retained lines that name the peer. The block carries the controls: **Forward now** makes the peer due at the next cycle, **Retry** clears the failures and the hold, **Hold** and **Release** stop and restart its tries, and a schedule row edits the peer's interval, hour window and retry limit and writes them to the config. None of them sends anything by itself. A forward is a two-sided arrangement: the far end must list this node as a forwarding peer as well, because in FBB the side the call arrives at speaks first, and a board that answers as a user board stalls the session. When a forward sends nothing, the log says why — no answer from the peer, how long it waited, and what to check — and the outcome is logged as well as shown, because the console that started it may be closed by then.
- **Forwarding schedule** — A failed try waits 2, 4, 8, 16 and then 32 minutes, never more, so a peer that is off overnight is tried again the next morning rather than next week. After the retry limit (default 5, per peer, 1 to 20) the peer is held with the reason and its mail is kept, not deleted. A success clears the count. The node opens one session per peer at a time. The remembered state lives in `forward-state.json` beside the config, so a restart does not forget a dead peer. A peer's own policy is on its line: `FORWARD=GB7ABC,PERSONAL,2,INTERVAL=20,RETRY=7,WINDOW=22-6`, where `INTERVAL` overrides `FORWARDINTERVAL`, `RETRY` is the try limit and `WINDOW=start-end` allows tries only in those hours (a start above the end wraps past midnight; two equal hours mean any hour).
- **Logs and notices** — File → Save Diagnostics writes the build and machine, the configuration with every secret removed, the last console lines, one line per port (state, why it is down, rates, last TX and RX, last error) and the last 200 frames. View → Show the log reads `qspacket.log` with a severity floor, a category and a text search, and says when only the newest lines are held; the file is shared, never changed. A line the file wrote without a time reads `no time` rather than a row of dashes, and **Open the folder** is offered only when this machine has a file manager to open one with; the path is on screen either way. Small notices appear bottom-right for new mail, an inbound station, a port going down, a forwarding result and an assistant suggestion, each switched in View → Notices, and a notice names the thing rather than repeating a counter. An assistant suggestion comes from a fixed rule over facts the node already has, never from a model and never changing a value: a port down for a minute (naming the reason and the link that failed), a port that went down three times in ten minutes, or a node that has sent no frame for an hour. Each carries one sentence and at most one button — **Show port**, **Show log** or **Propose change** — and the same suggestion stays quiet for an hour. One rule proposes exactly one change: a port with `TXDELAY` 0 gets the usual 300 ms, offered on the confirmation bar as `TXDELAY=300 (port 1, was 0)`. The bar shows the directive and both values, Enter applies it, Escape drops it, and the rule itself never writes. Two more rules use facts the node now keeps: five failed connects in ten minutes says so, with the log one button away, and a lookup made while the licence database had no records explains that no lookup can answer until one is imported. Failed connects are counted once, in the session layer, so the desktop Connect bar, the console's `C` command, an RF caller's `C`, NET/ROM and forwarding all feed the same rule; a call cancelled with `BYE` is not counted. There is no tray icon and no sound: both are platform-specific and the package bundles no audio

## Coming from BPQ

| BPQ directive or habit | Where it is in QSPacket |
|---|---|
| `NODECALL`, `NODEALIAS`, `LOCATOR` | Setup → Station |
| `PORT`, `SPEED`, `KISS`, `IPADDR`, `TCPPORT` | Setup → Ports, one row per port |
| `DIREWOLFPATH` | Setup → Ports, at the top |
| `APPLICATION`, `NODEONLY`, `NOBUTTON` | Applications window (Setup → Applications…) |
| `FORWARD`, `FORWARDINTERVAL` | Applications window, BBS tab |
| `MAILEXPIRY`, `AREAEXPIRY` | Mailbox window → Housekeeping… |
| `INP3`, `OBSINIT`, `NODESINTERVAL` | Setup → Network |
| `TELNETPORT`, `SNMP`, `APRSIS`, `WINLINKRMS` | Setup → Network |
| A whole `bpq32.cfg` | Setup → Start → Import a configuration file… |
| `L`, `R`, `S`, `K`, `B` in the BBS | Unchanged: the mailbox answers the same commands |
| `C <call>`, `NODES`, `ROUTES`, `MHEARD` | Unchanged: the node prompt answers the same commands |
| `FWD`, `FWDADD`, `FWDDROP`, `FWDALL` | Unchanged at the node prompt, and buttons in the Forwarding queue |

A line this program does not model is written back as it stood, so an import and a save leave a real `bpq32.cfg` unchanged.

## What it doesn't do yet

- **Live radio test** — everything works in crossed-pair tests; on-air validation is the next step
- **Weak-signal modems** — a `SOUNDCARD` port offers Dire Wolf's three modems: 1200 AFSK for VHF/UHF, 9600 G3RUH FSK, and 300 baud HF packet with the narrow tones and long bit recovery an HF signal needs. Two forward-error-correction layers improve a poor link: FX.25, which is compatible with plain AX.25, and IL2P, which is stronger but is read only by stations that also use IL2P. Both are sent by Dire Wolf, and both are received automatically. For an HF link with a full ARQ exchange, ARDOP is also built in (see *Winlink HF (ARDOP)*). FT8, WSPR and other beacon-only modes are not included: they carry no link and cannot move mail.
- **HF channels on Mercury and Data2G** — a port of `TYPE=VARA` is one point-to-point HF link carried by a VARA-compatible modem: Mercury or Data2G, each on its own TCP control and data port (8300/8301 and 8310/8311 by default). QSPacket sends AX.25 frames over the modem's ARQ session, so a connect, the BBS and forwarding reach the port directly with no `ATTACH` step; the first frame for a station dials the modem, and an inbound call starts a session on the same port. Both modems can run at once, each listening. `VARAROLE=ACTIVE` marks the one preferred for outbound work. NET/ROM broadcasts and beacons never go on these ports: a session is one station to one station. `VARAROLE=ACTIVE` marks the channel an outbound call or a `FWD` poll prefers: when NET/ROM has no route, the ACTIVE channel is dialled if it is listening, else a listening STANDBY, and the console says which one and why. Each channel shows its state in Setup → Ports and in the health feed: listening, busy with a station, down, or faulted with the reason. To call one station on one port, type `C <port> <callsign>`: that skips NET/ROM and the ACTIVE choice, so a local VHF station can be called while an HF channel is listening. A port that does not exist, or is not running, is refused and the reason is given. The modems own the radio, so their audio, PTT and bandwidth are set in Mercury or Data2G itself.
- **Native FX.25 framing** — QSPacket does not generate FX.25 itself; a `SOUNDCARD` port delegates it to Dire Wolf, which both sends and decodes it
- **ROSE/X.25 routing** — not implemented
- **Internet gateway (TCP/IP over AX.25)** — not implemented, and the old `INTERNETGATEWAY` directive has been removed rather than left inert: a configuration that still sets it is warned about at load time and the line is not written back. The APRS-IS gateway, node map, SNMP agent and telnet console are implemented (see below)
- **Linux/Pi packaging** — `packaging/build-deb.sh` builds a `.deb` for `amd64` and `arm64`, both built end to end on Ubuntu 24.04 (`qspacket_0.1.0-dev_amd64.deb`, 39 MB, 266 files; `qspacket_0.1.0-dev_arm64.deb`, 36 MB, 265 files, `ARM aarch64` executables). The amd64 package installs with `apt` against the Ubuntu 24.04 archive (`Depends` resolve, direwolf 1.7 included), and the installed `/usr/share/qspacket/QSPacket` maps its main window on a virtual X display with nothing on stderr; it has not been exercised on a desktop with real audio devices or a radio attached, and the arm64 package has not been run on ARM hardware. The package now installs `/usr/bin/qspacket`, a one-line launcher that passes its arguments through, so the command every document uses exists after an install; it is added to the package but has not been run since the change. `.github/workflows/package.yml` builds a `.deb` and a Windows zip from a `v*` tag and attaches both to a GitHub pre-release; that workflow has not been run yet. **Windows has an offline installer** (see below) and also a portable zip from each pre-release; **macOS has no bundle and no installer**: a `.app` needs a Mac, a signing identity and a notarisation step, none of which this project has
- **BBS user accounts** — access is callsign-based, as on a traditional packet BBS: anyone who can connect can read any bulletin. A caller may protect their own mailbox with `PW`: the board then asks for that password on entry and closes the mailbox after three wrong answers. Only a slow PBKDF2-SHA256 hash is stored, never the password; it is never echoed or logged, and it is left out of backups. A call sign on AX.25 says which station a link came from, and no more. It is not a secret: anyone who knows a call sign can type it into a telnet console. A password is the only thing that keeps another person out of your mail.
- **Configuration safety** — every save leaves the previous file beside it, named by the time (`qspacket.cfg.bak-YYYYMMDD-HHmmss`), and the ten newest copies are kept. File → Reload Configuration shows what changed in the file before it applies anything, and the reload can be cancelled. Setup → Ports exports one port's saved block to a file and imports it again, so a port that works can be copied to another node; an import keeps a copy of the old file and changes only that port.

## Quick start

### Prerequisites

- .NET 10 SDK (see `global.json` for the exact version)
- For soundcard modem: [Dire Wolf](https://github.com/wb2osz/direwolf) installed as `direwolf` on PATH, or point QSPacket at the binary in Setup → Ports (`DIREWOLFPATH`). The Windows installer carries its own copy in a `direwolf` folder beside the program, and QSPacket finds it with no setting to fill in; a path you set yourself always wins

### Windows: an offline install

`qspacket-<version>-win-x64-setup.exe` from a pre-release installs everything a station needs on a machine with no network:

- the application and the .NET runtime it runs on, so no .NET install is needed
- the Dire Wolf soundcard modem (1.8.1), with its CM108 PTT helper, data files and licence, in `direwolf` beside the program; QSPacket uses it with no setting to fill in
- the smallest assistant model, Qwen2.5 0.5B Instruct Q4_K_M (about 469 MB), checked against the same SHA-256 the app's own downloader uses, so the download a sysop makes stays small

One page of the installer asks what to do about the assistant model, and the first answer costs nothing at install time:

- **keep the included model** (the default): the node and the assistant work with no network
- **fetch another recommended model**: the page lists Qwen2.5 1.5B Instruct, Qwen3 1.7B and Gemma 3 1B. The installer writes the choice to `%APPDATA%\QSPacket\model-to-install.txt` and fetches nothing itself; on the first start the program downloads that model with the downloader it already has, which checks the pinned SHA-256, and then names the file in `LLMMODEL`. This answer needs an internet connection; an offline machine must not pick it
- **use a model file on this computer**: the page takes the path of a `.gguf` file, copies it into `models` beside the program, and names it in `LLMMODEL` on the first start, so it is the model used even when the folder holds more

After that, models are chosen inside the app in Setup → Models; nothing else is fetched to start the node. The installer asks whether to make a desktop shortcut and whether to start QSPacket when the computer starts, and installs per user by default, so it needs no administrator rights. Settings, mail and licences go to `%APPDATA%\QSPacket` and are left alone by an uninstall.

Dire Wolf is GPL-2.0 and is bundled unmodified, with its licence and a note naming its source beside the program. The installer is built by `packaging/windows/build-installer.ps1` from a `v*` tag, the same way the `.deb` is; the portable zip is the same program without the model or the modem.

### Build

```
build.cmd Release        # Windows
./build.sh Release       # Linux / macOS
```

This restores, builds, runs all tests, and publishes self-contained binaries to `out/` for `win-x64`, `linux-x64`, and `linux-arm64`.

### Run

```
out/win-x64/QSPacket.exe
```

On first run the node detects no configuration and offers the Setup Wizard. Configure at least a node callsign and one port.

`QSPacket.exe --config <path>` runs this copy against another configuration. Everything the node writes — the log, the mail store, the settings, the statistics — sits in that file's folder, so a second node can run on the same computer without touching the first one's files. Two nodes on one computer that link to each other over AXUDP need different UDP ports: write the peer's port into `IPADDR`, as in `IPADDR=127.0.0.1:10094` with `UDPPORT=10093`.

### Configure a port

The Setup Wizard (Setup → Setup Wizard) or Setup Menu (Setup → All settings) walks through. The wizard names its steps in words along the top: Station, Radio, Ports, Network, Callsigns, Assistant, Review. The Radio page asks one question, **How is the radio connected?**, with five answers — a soundcard interface, a TNC with a serial cable, a modem program, a Mercury or Data2G modem, or no radio yet. The answer makes the port and sets its kind, speed and band; a second answer changes the same port, and a port you made by hand is never replaced. It sets no callsign, locator or internet switch. The wizard keeps description, idle timeout and connect text under **More settings (optional)**, and a callsign or alias that blocks Next says why under its own field:

The wizard's Ports page sets the PTT method and the PTT serial port for a soundcard port, and a **Key PTT 1 s** button proves the line before anything is saved. It asks before it keys, because that puts a carrier on the air. After the key it asks whether the radio's TX light came on: Yes confirms the line, and No lists the usual causes in order — the serial port, the line, the radio's mode, the cable. Setup → Ports has the same button and the same question.

The other half is **Listen 10 s** on the same page: it reads the running node's counters for that port for ten seconds and answers in one sentence — heard frames, heard frames that did not decode, or silence with the antenna, the squelch and the audio level to check. It transmits nothing, and says so when the node is not running or the port is down. Setup → Ports names the Dire Wolf the node will run and **Open folder** shows whether that program is there.

Setup has a search box at the top. Type a label, a directive name (`TELNETPORT`) or a tab name and choose the hit to open the tab it lives on. Every tab has at least one entry, the Start tab too, so the search is a way to reach the whole window. Advanced settings — tunnel links, routing timers, the HF modem, SNMP and the telnet console — stay hidden until **Show advanced settings** is ticked. The Network tab names the effective values, so a blank address or port never leaves the sysop guessing what the node will use.

Setup checks the settings while they are typed and lists what is wrong at the top of the window: a call sign or locator that will not work, two listeners on one TCP or UDP port, a soundcard port whose Dire Wolf binary is not there, a telnet console with no port, SNMP with no community. The call sign and locator problems also appear under their fields. An error stops the save; a warning is shown and does not. Pressing Apply or OK then shows a summary first: the changed lines as the file names them (`NODECALL=W1XYZ-7`), and the services that restart. Cancel there leaves the running node alone. The window edits a copy of the configuration, not the running one, so Cancel also discards everything typed, and a save that cannot be written leaves both the running node and the file as they were. The PTT test asks before it keys the transmitter, because it puts a carrier on the air.

The Start tab offers starting points for a node that answers at once: one VHF port with a BBS, the same with chat, a packet Winlink RMS with the local telnet port for Pat and Winlink Express, or a telnet console with no radio. A starting point sets the ports and the applications, named after your own call (the BBS is your call with -1). It never sets a callsign, a locator or a password, and it turns on no internet bridge except the one it names. Choose **Replace everything** or **Add to what I have** before you use one: replace puts the starting point's ports and applications in place of the ones on screen, and add keeps them and gives the new ones the next free numbers. The confirmation says which it is and the count, such as "Adds 2 ports and 1 application", and nothing is written until you press Apply.

The same tab imports an existing node. A `bpq32.cfg` from another BPQ node is read with the parser this program uses at load, and you see what would change, plus any line the parser could not use, before you accept it. The import is written as soon as you confirm the preview, so it does not wait for Apply, and the confirm text says so; this keeps every line of the other file, including lines the editor does not show. The old file is kept as a backup. A line the imported file already holds is written back as it stood, tabs and trailing note included, so an import and a save leave a real `bpq32.cfg` unchanged: ports, routes, `APPLICATION` lines and the settings this program does not model all survive. Three real BPQ files (a working node and the two BPQ32 examples) come back byte for byte.

The **Dashboard** bar at the bottom of the right column answers "is the node all right?" in one place. It shows ports up out of total, stations connected, nodes and routes known, mail held and waiting, the frame rate over the last minute in and out, the Winlink and HF gateway states, and the count of faults. Under it are the faults themselves - an error note from the banner, or an error the config carried - and the recent activity list, newest first, taken from what the node did since it started. The list holds 200 rows and can show all of them, only warnings and worse, or errors only. It refreshes once a second; a silent port reads "idle" rather than a lifetime total.

The **Sessions** strip above the tables names each connected station: call, application, port, and how long it has been on. When the licence cache already holds the call, its class follows the call in brackets, as in `W1ABC (General)`; a call with no record gets no word, never "Unknown". The class comes from the cache only, so the once-a-second refresh never starts a lookup, and the console's connected line shows the same word. The strip reads "No stations connected." rather than showing an empty box, and the duration ticks once a second.

Each port in the PORTS card shows the last minute of traffic as a line under its name: 60 one-second readings, drawn as 30 marks of two seconds, with the height scaled to the busiest mark. A flat line means no traffic, and a port that stops fades to a flat line as its old frames age out; the counters and the TX/RX lamps stay beside it. It is a shape, not a number, and it reads without colour. Under it, an open port says how long since its last frame in either direction — "last frame 3 min ago" or "no frame yet" — because a flat line cannot tell a quiet port from a dead one. A soundcard port also shows the audio level Dire Wolf last reported, marked as relative and not a signal report. A port that is down names the link that failed, in one line: `Node up · Port vhf down · Serial link not checked · COM3 failed`, with the failed link's reason under it and, under that, what to check in the sysop's words: the cable and the TNC, starting Dire Wolf, the modem program's port number, the peer address, or stop and start the port. Only a link the open attempt actually tried can say "failed"; the rest say "not checked", so a switched-off link or a stopped node never looks like a broken cable. Under the advice, **Try again** reopens the port at once, with no second question, because a port that is down has no station to drop. Each port also has three small actions. **Details** opens a panel with the state, the reason it is down, when it last sent and received, its rate over the last minute, the link it uses (KISS TCP or serial, AXUDP, Dire Wolf on a soundcard), the audio device, the PTT method, bad frames, and the last error that named the port. A value the node does not know reads as "not known" or "never"; it is never guessed. **Traffic** opens the traffic monitor narrowed to that port. **Restart** closes and reopens the port after a confirmation that says a station on it will be dropped for a moment; a port that is already down restarts without the question, since nothing is using it. It is disabled, with the reason on hover, when the node is not running.

The **mailbox window** has one search box above the list and a choice of what it looks at: any field, a call sign (sender, recipient or copy), the subject, or the text inside the message. A count line says how many are hidden ("showing 12 of 340"), an empty result says whether the mailbox is empty or the search found nothing, and the reader says to choose a message until one is chosen. **Housekeeping…** shows how long mail is kept: expiry is **off** until you set a number of days, the window first states exactly what would go and what is kept, and nothing is deleted until you agree to the number in the question. Unread personal mail, mail forwarding has not finished with, and mail belonging to a held peer are never removed. Each bulletin area may carry its own number of days, which overrides the node-wide one, and an area with mail in it cannot be removed: kill the bulletins or rename the area instead. A rename moves the area name on its bulletins and keeps their numbers, dates and read marks. The numbers are stored as `MAILEXPIRY=<days>` (0 is off) and `AREAEXPIRY=GENERAL,30|LOCAL,90` in the configuration; a pipe separates the parts because a semicolon starts a comment in that file.

The **user directory** (View > Show the user directory…) lists everyone the mailbox knows, searchable by call sign or by the note you wrote about them, with the first and last time they were seen, their visits, and the two limits you can set: messages per day (0 is no limit) and messages held here (0 is no limit). A **note** of up to 200 ASCII characters is yours alone. **Block** asks first, because a block refuses that call sign at the mailbox door until you lift it; **Lift block** does that in one click. A sysop is never blocked out of the board, and a lifted block lets the station in on the next login. The password hash is never read or written by this window, so editing a profile cannot change a caller's password. A record written before dates were kept reads "not known" rather than showing a date it does not have.

The **White Pages** are the part of that directory a caller can read on air. A station types `WP` for the first page, `WP 2` for the next, or `WP M0ABC` for one call sign. An entry shows only the call sign, the name if one is set, the home BBS if one is set, and the month and year the station was last seen: the note, the limits, the block and the first visit never appear. **Listing is off by default** and is turned on one user at a time with the "List in the White Pages" tick, because a directory that fills itself would publish people who never asked. A blocked station is never listed, and a lookup for a call that is hidden answers "Not listed." in the same words as an unknown one, so the command cannot be used to find out who exists.

The **tables** share one toolbar above the grid. A search box narrows the rows to a call sign, alias or port, a count line says how many are hidden, and a column heading clicked once sorts by that column and twice reverses it; the chosen order survives a refresh, because the node updates the rows every few seconds and a grid's own sort would be lost each time. The Heard table sorts by recency, frames or signal, with an unmeasured station at the bottom. A table with no rows says why in a sentence instead of showing an empty grid. The toolbar acts on the selected row: **Station** opens a panel with that call sign's licence, heard history, routes and its mail, **Connect** fills the connect bar with the call and waits for you to press Connect, **Send mail** opens the mailbox on a message to that call without sending it, **Copy row** puts the row on the clipboard as tab-separated text and **Export rows** saves every visible row as a CSV file. A station row also carries a licence hint on hover: the name and class when the local database or cache already holds the call, and "Not looked up" when it does not. Hovering never starts a lookup, and the station panel's mail comes from the mailbox store read-only, so opening the panel marks nothing read.

The **Traffic** monitor is a trace of every frame on every port, both ways. The filters combine: port (number or part of a name), direction (both, TX, RX), a call that matches the source, the destination or any digipeater in the path, one frame type, a PID (`0xF0`, `F0` or `240`), and a text search over the line. The count beside them says how many of the held frames are showing, and **All** clears every filter at once. Selecting a frame opens a sheet with its addresses and path (a digipeater that repeated it is marked with an asterisk), the frame type with its control byte and PID, the sequence numbers, and the information field; **Hex** switches that field to bytes with offsets, which is the only view where a control character is visible. **Save trace...** writes the rows on screen as text, and **Save pcap...** writes them as a pcap file with link type 236 (AX.25 over KISS): the first byte of each record is the KISS port, then the frame without its FCS, which is what Wireshark expects. A frame that does not parse keeps its bytes and says so instead of guessing.

The status bar carries three chips: the port state ("12 ports up" or "2 of 12 down", with a warning dot), the session count, and mail waiting to be forwarded. A silent node reads as words rather than zeros.

The main window shows a note for a condition that stays true and needs a decision: the last run did not stop cleanly, the node has no callsign, there are no ports, a listener answers on an address other than loopback, or the assistant's model file is missing. Errors come first. **Show warnings** opens the Warnings table and **Dismiss** hides that note, on this run and the next; a new condition still shows itself.

The console says where typing goes: "Typing to the local console" or "Typing to <call> (<application>) on port <n>" above the command line. **Ctrl+F** finds text in the console and counts the matches it holds, so "3 of 12" is honest; Enter goes forward, Shift+Enter back, Escape closes. **Ctrl+R**, or the **History** button beside Find, opens the search for a command you typed before by any part of it, keeping plain Up and Down as they were. **Pause** stops the console following the newest line while you read, the bar counts the lines that arrive, and **Jump to newest** returns to the bottom with nothing lost. A right-click on a line offers the station it names (opens the station panel) and a port it names (opens that port's details); neither starts a connection. The menu covers the whole line, not the word under the pointer, and its first entry says so.

Each session tab shows its own state: an underline in the state colour and the state in the tab's name and tooltip, so colour is not the only clue (connecting, connected, ended, failed). The `x` on a station tab closes it; a live session asks first, because the other station sees the link drop. A session tab also carries one line above its output naming the remote call, the application that answered, the port and the state.

The menus have one rule, so they do not drift: **File** holds everything that reads, writes or replaces a file — Save Configuration (Ctrl+S), Reload Configuration, Save Diagnostics, Save Console Log, Back Up Node Data, Restore Node Data — and Exit. **Node** holds what a sysop does with the node while it runs — Connect, Disconnect, a file transfer, Clear Console (Ctrl+L) — and none of it writes a settings file. **Setup** holds every setting, and each entry opens Setup on the section it names: Station and identity, Starting points, Ports and modems, Beacons, Network and services, Callsigns and access, Assistant model, Theme. Applications has its own window, reached from the same menu. **View** holds the windows you look at (mailbox, log, forwarding queue, topology, map, statistics, user directory) and the arrangement of this window (panels, focus, palette, text size, notices). Nothing in View writes a file. A section is never reachable only by opening Setup and hunting for its tab: if it has a setting, the Setup menu names it.

The View menu can hide the left or the right panel, or both at once with **Focus the console**, and the console takes the room that is freed. Drag a splitter to a width you like and it is remembered on the next start, in the `shell` section of `qspacket.settings.json` beside the configuration; a remembered width is kept inside sensible limits, so an edited or half-written file cannot make the window unusable. The palette from the Theme tab and the notes you dismiss are in the same file: one `theme` section and one `notes` section, so one file beside the configuration holds every setting that describes the screen. A copy of an older version moves its `shell.json`, `theme.json` and `qspacket.notes.json` in on the first start, and deletes each old file only after the new one is written. **Ctrl+K** opens the palette, and **Help → Search commands (Ctrl+K)** says so: every screen (the tables, the dashboard and the traffic monitor; the Setup wizard, Setup and each of its sections, Applications, Mailbox, Log, Forwarding queue, NET/ROM topology, Map, Statistics, user directory and status page windows) every node command the node itself lists in `HELP`, with a sentence on each, and every Setup field — type a label or a directive such as `PTTMETHOD` and the entry opens Setup on that tab with the cursor in the field. An empty box lists the screens and commands only, so the settings cannot bury them. The user directory is listed as **White pages**, so a sysop who knows the BBS command `WP` finds it. A window entry runs the same command as its menu item. Type to narrow it, Up and Down to move, Enter to run, Escape to close. A command that needs an argument, such as `C <call>`, only puts its prefix in the command box: running half a command would ask the node a question nobody meant. **Text size** in the same menu steps between 80 and 160 percent and is remembered; it scales the whole window, so the tables, the tiles and the labels all grow together.

1. **Station** — callsign, alias, locator
2. **Ports** — the **Start with** box offers whole port sets, or start from scratch: **VHF set** (ports 1-2: 1200 baud AX/FX.25 and IL2P, +1700 Hz), **HF set** (ports 3-6: 300 baud AX/FX.25 at +1000, 300 baud IL2P at +2000, Mercury at +1500, Data2G at +1500) and **Both sets** (all six). The figures are audio-centre offsets for 14.1023 MHz USB and are shown in the port names; choose a set and it replaces the list. Then use the starting point beside **Add port** for each extra port. **Standard** makes a VHF/UHF port; **HF packet** makes a soundcard port with the 300 baud modem, IL2P on the recommended FEC and the band set to HF, three settings that must agree. Then choose the connection type:
   - **Serial** — KISS TNC on a serial port
   - **TCP** — a modem on the network (Dire Wolf, QtSoundModem, NinoTNC)
   - **SoundCard** — QSPacket launches Dire Wolf automatically. Set audio device, modem (1200, 9600 or 300 baud HF), PTT method, FX.25 and IL2P. QSPacket rewrites only its own marked block in the generated `direwolf-<n>.conf`; your other Dire Wolf lines and comments are left alone
   - **AXUDP** — an AX.25-over-UDP link to another node (LinBPQ, XRouter, ax25ipd). Set the peer address and the UDP port both ends use (10093 by convention)
   - **Internal** — loopback for testing

   The four timing fields explain themselves on hover: **TX delay** is how long the radio takes to switch from listening to talking (usually 300 ms), **TX tail** how long it stays keyed after the last frame (10 ms), **Slot time** the step it waits before trying a busy channel again (100 ms), and **Persistence** how willing it is to transmit when the channel looks free (63). A port that sets any of them gets one info note in the banner with the same words. There is no fix-it button: you change the value yourself.
3. **Network** — all bridges off by default. The CMS password has a **Test login** button, and a soundcard port can key its PTT line for one second, so a setting is proved where it is typed. **APRS-IS** gates APRS traffic between one named radio port and the APRS-IS feed (callsign passcode, optional server filter); only frames addressed to APRS destinations are carried, and a packet is never gated straight back the way it came. **Node map** reports this node to the BPQ map as an AX.25 frame over UDP, the format LinBPQ uses. **SNMP** serves a read-only v1 agent with the MIB-II system and interface groups from live counters. **Telnet console** puts the node prompt on TCP; callers log in with a callsign and sysop commands still need PASSWORD. A console has no AX.25 port to check a licence against, so binding it beyond loopback is not licence-checked and the node says so at startup. Every listener that is open beyond loopback - the console, the SNMP agent and the Winlink telnet P2P port - is named in the console and in the runtime health feed when it opens. One address may open at most 10 console connections a minute; a further attempt is refused until the minute turns. Five wrong sysop passwords in ten minutes lock `PASSWORD` for that callsign for fifteen minutes. **DX cluster** spots can be read and posted (`DX POST <khz> <call> <comment>`). There is no internet gateway: that switch was removed rather than left inert. AXUDP links are added as ports in step 2, and the AXIP/AXUDP switch here is their master control. **Winlink HF (ARDOP)** is here too: give it the gateway callsign and choose the modem. `EXTERNAL` hosts a running `ardopcf` over TCP; `INTERNAL` runs the modem inside QSPacket on this PC's 12 kHz soundcard, keying the radio by VOX or a serial RTS/DTR line. Packet (with FX.25) stays the VHF/UHF Winlink bearer; ARDOP carries it on HF. Once it is running, a sysop can place an HF call with `HFCALL <callsign>` from the node console, and the node reconnects by itself if the modem is restarted. Reconnects are bounded at ten attempts with a growing wait; the node counts restarts, names the reason when it gives up, and the HF box then reads `Offline: ...` while the rest of the node carries on. If the last run did not stop cleanly, the next start is in safe mode: the telnet console, SNMP agent, APRS-IS gateway, node map, CMS relay and Winlink telnet port stay off until the configuration is reloaded, and the console says so once. The Winlink telnet peer-to-peer port (`RMSTELNETPORT`) lets a real Pat or Winlink Express client exchange mail over B2F; it is tested against Pat 1.1.0. To exchange the gateway's own mail with the Winlink CMS, set the account's Winlink password (`CMSPASSWORD`), host/port and a poll interval in minutes (`CMSPOLL`); `0` keeps the relay off. Once a credential is entered, the sysop command `CMSTEST` proves the CMS login (TLS, challenge response, forwarder list) without offering or changing any mail
**Web status page** — read-only, and off until a port is set in Setup > Network, where the three boxes are: `WEBPORT` opens it, `WEBBIND` chooses the address (loopback by default) and `WEBTOKEN` is the token a caller sends in the `X-Web-Token` header or as `?t=` in the address. The window shows the address and opens it in the browser with one button, and the Command palette has a Status page entry for the same thing. A bind outside loopback is refused at startup unless a token is set, and the console, the health feed and the banner say the page is reachable. It shows the node's call, its ports and state, the stations heard lately, mail held and waiting, and today's counts; never a password, a note, a message or a sysop flag. `/status.json` returns the same numbers. There is no page to edit anything: `GET` and `HEAD` only.

4. **Beacons** — the beacon text and interval per port
5. **Callsigns** — choose database mode and optionally import the FCC database. The download is about 193 MB and only happens when you press the button; the node never fetches it on its own. If you set `CALLSIGNDBREFRESH` to a number of days, the main window raises a note when the imported database is older than that, naming its age, so a stale database is a reminder rather than a surprise
6. **Models** — optional LLM model
7. **Theme** — Default, Midnight, Amber, Phosphor, Night (red on black), Shack (high contrast) and Paper (dark ink on warm white, the light theme), each checked for contrast

The **Start** tab offers a starting point for a new node (one VHF port and a BBS, the same with chat, a packet Winlink RMS, or the telnet console alone), or an import of an existing `bpq32.cfg` with the changed lines and the lines the parser could not use shown before anything is applied. A starting point can replace the ports and applications on screen or add to them, and its confirmation names the count before anything changes. It never writes a call sign, a locator or a password; those stay yours.

There is no separate Review tab: Apply and OK show the changed lines and what will restart before anything is written, and an error found by the checks stops the save.

### BBS commands (inside the BBS, type `B` at the node prompt)

| Command | What it does |
|---|---|
| `L` | List messages |
| `R <n>` | Read message n |
| `S <call>` | Send a personal message |
| `SB <area>` | Send a bulletin to an area (GENERAL, SYSOP, RADIO, TECH, DX, WANTED, SALE, HUMOUR) |
| `K <n>` | Kill a message you sent |
| `KH <n>` | (sysop) Kill any message |
| `KL` | (sysop) List killed messages |
| `LL` | (sysop) List all messages |
| `PW` | Set or clear the password for your own mailbox profile |
| `B` | Leave the BBS |

### Forwarding commands (at the node prompt, sysop only)

| Command | What it does |
|---|---|
| `FWD <call>` | Forward pending mail to a peer BBS |
| `FWDADD <call> [yes/no]` | Add a forwarding peer (yes = forward personal mail too) |
| `FWDDROP <call>` | Remove a forwarding peer |
| `FWDLIST` | List configured forwarding peers |
| `FWDALL` | Forward to all configured peers |

### Applications (the aliases callers can reach)

Every application is one `APPLICATION` line, and Setup → Applications… edits all of them in one window, so none of this needs a text editor.

- **In the Applications window** one tab per application, each with the same lamp beside its alias, so what is on is read without opening a tab. A switched-off tab dims its panel rather than hiding it. **Reached on** says how a station reaches it, for example "Stations connect to W4RSW-1 or type BBS."
- **On the main screen** each application that has a button is one card. Its lamp is the same green/red indicator the port rows use: green while the application is running, red when it is not. The sentence behind the lamp (waiting to start, running, answers `W4RSW-1`) is the tooltip.
- **Add application…** creates a slot and **Remove** takes one away. An application with no settings page of its own still gets the reach and alias controls.
- **Reached on** chooses how a caller gets there. With a suffix the node answers on that SSID, for example `W4RSW-1` for the BBS. **Command only** keeps the application off the air: a station types its alias at the node prompt. A command-only slot has no callsign at all, and both the config line and the main screen leave the address blank rather than inventing an SSID, so a caller sees `*** BBS ***` and no address.
- **Show a button on the main screen** cleared (written as `NOBUTTON`) leaves an application configured and reachable without adding a card.
- **Base call** — applications answer on the node's own base callsign. On load, an application carrying a different base (a stale call from an earlier configuration, for example) is moved onto the current base with its SSID kept, and the file is saved, so the screen and the air agree. A deliberately different call, such as a club call for a weather service, is not preserved.
- **Warnings** — a command-only slot with no callsign is normal and is not reported. An application that answers on an SSID with no callsign can never be dialled, so the config panel warns about that line.

What the window writes, in the order the tokens appear:

```
APPLICATION <n>,<callsign>,<alias>[,<quality>][,NODEONLY][,NOBUTTON]
```

`NODEONLY` and `NOBUTTON` are QSPacket extensions. A plain `APPLICATION n,call,alias` line, as BPQ writes it, loads and round-trips unchanged.

## Architecture

```
src/QSPacket.Core/         No Avalonia dependency — can be hosted by Kestrel later
  Config/                  qspacket.cfg models, parser, lossless round-trip
  Node/                    runtime, routing tables, link/user state
  Ports/                   KISS serial/TCP, loopback, Dire Wolf subprocess
  Bbs/                     BBS store, BBS service, FBB forwarding
  Sessions/                AX.25 session manager, access gating
  Services/                NET/ROM, LLM, node command server
  Licensing/               FCC database, access policy
tests/QSPacket.Core.Tests/  1502 tests
tests/QSPacket.App.Tests/   556 tests
docs/commands.md           command reference, generated from the command server
src/QSPacket.App/          Avalonia UI
```

The core is decoupled from the UI. A Kestrel web host can be added later without changing a line of core code.

## Looking for test sysops

This is pre-release software. A report from a real station is worth more than any test.

Please send:

- the build, which **File → Save Diagnostics** writes, and your Windows or Linux version
- what you connected with: radio, TNC or soundcard, modem program, and the port settings
- what you expected, what happened, and the exact console or log lines
- for a fault, the frame trace if the traffic monitor was open; **Save pcap…** keeps the bytes
- for a display problem, the window, the text size and the screen scaling

Send it as an issue at <https://github.com/Rob277/QSPacket/issues>, with the diagnostics file if it is small enough.

## Licence

**AGPL-3.0-or-later.** See [LICENSE](LICENSE).

## Technology stack

| Layer | Choice | Licence |
|---|---|---|
| Language | C# 13 / .NET 10 (LTS) | MIT |
| UI | Avalonia 12.2.1 | MIT |
| Protocol engine | Packet.* / M0LTE.* | AGPL/GPL/BSD |
| LLM | LLamaSharp (in-process GGUF) | MIT |
| Soundcard modem | Dire Wolf (launched as subprocess) | GPL-2.0+ |

