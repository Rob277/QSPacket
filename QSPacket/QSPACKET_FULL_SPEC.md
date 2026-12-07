# QSPacket - Complete Project Specification

## Project Overview

**QSPacket** is a cross-platform, FOSS, clean-room packet radio node application written in C#/.NET 8 with Avalonia UI. It implements a complete HF/VHF/UHF packet radio node with a modern GUI, designed to lower the learning curve for new sysops while providing professional-grade features.

**Core Philosophy**: Pure RF baseline (all external/IP bridges disabled by default), clean-room implementation, no patented/proprietary code, lowering the barrier to entry for packet radio operations.

---

## Architecture Overview

`
QSPacket Application
├── Avalonia UI Layer (Views/ViewModels)
│   ├── MainWindow (Command Console + Output)
│   ├── Setup Wizard (First-run + Re-runnable)
│   ├── Setup Menu (Tabbed Preferences Dialog)
│   └── Dialogs (Connect, Confirm, About)
├── Core Services Layer
│   ├── Config System (qspacket.cfg parser/serializer)
│   ├── LLM Command Service (Plain English → Commands)
│   ├── Port Manager (KISS TNC: Serial/TCP/UDP)
│   ├── Access Control Service (License-class based)
│   ├── AX.25 Frame Handling
│   └── Core Routing (NET/ROM structures)
├── Data Models (Config, Core, ViewModels)
`

---

## Technology Stack

| Layer | Technology |
|-------|------------|
| Language | C# 12 / .NET 8 |
| UI Framework | Avalonia 11 (Fluent Theme, Desktop) |
| MVVM | CommunityToolkit.Mvvm 8.2 |
| Config | Custom qspacket.cfg parser/serializer |
| LLM Integration | HTTP/JSON (Ollama/OpenAI compatible) |
| Serial/Network | System.IO.Ports, System.Net.Sockets |
| Deployment | Single-file self-contained .NET 8 (win-x64) |

---

## Complete Feature Matrix

### Implemented and Working

| Feature | Status | Description |
|---------|--------|-------------|
| Config System | Complete | qspacket.cfg parser/serializer with PORT/ENDPORT, APPLICATION, warnings, unmapped tracking |
| GUI (Avalonia) | Complete | Main window, Setup Wizard, Setup Menu (tabbed), MainView console |
| Config Persistence | Complete | qspacket.cfg auto-created, serialized with all settings |
| Pure RF Baseline | Complete | All external bridges disabled by default |
| Console Commands | Working | STATUS, PORTS, APPS, NODES, ROUTES, MHEARD, INFO, WARNINGS, UNMAPPED, HELP, CONNECT, DISCONNECT |
| Setup Wizard | Working | Multi-section wizard (Station, Ports, Bridges, LLM) |
| Setup Menu | Working | Tabbed dialog (Identity, Ports, Apps, Bridges, LLM, Advanced) |
| LLM Command Service | Implemented | Plain English to Command translation (disabled by default) |
| Port Manager | Implemented | KISS TNC Serial/TCP/UDP with parameter initialization |
| Access Control | Implemented | License-class based HF/VHF/UHF port access |
| AX.25 Frame Handling | Implemented | Callsign encoding/decoding, frame structure |
| Pure RF Baseline | Enforced | All external bridges disabled by default |
| Config Serialization | Complete | Full qspacket.cfg round-trip |

### Implemented but Stubbed (Ready for Extension)

| Feature | Status | Notes |
|---------|--------|-------|
| NET/ROM Routing | Stubbed | Structures exist, routing logic not implemented |
| BBS Service | Stubbed | Message store, forwarding (FBB) skeleton |
| Chat Service | Stubbed | Multi-user chat skeleton |
| APRS Service | Stubbed | Digipeater/IGate skeleton (disabled by default) |
| Winlink RMS | Stubbed | Interface only (disabled by default) |
| DX Cluster | Stubbed | Telnet client skeleton (disabled by default) |
| APRS-IS | Stubbed | IGate skeleton (disabled by default) |
| AXIP/AXUDP | Stubbed | Network tunneling skeleton (disabled by default) |
| SNMP | Stubbed | Agent skeleton (disabled by default) |
| Node Maps | Stubbed | M0LTEMapInfo registration (disabled by default) |

### Planned (Not Started)

| Feature | Priority | Notes |
|---------|----------|-------|
| NET/ROM Routing Engine | High | Full L3/L4 implementation |
| FBB Forwarding | High | B2 protocol, message store |
| IL2P/FX.25 Support | Medium | Modern framing with FEC |
| ROSE/X.25 Support | Medium | X.121 addressing |
| INP3 over TCP | Medium | BPQ compatible |
| Web Management UI | Medium | REST/WebSocket API |
| Hamlib Rig Control | Medium | Frequency/mode control |
| Frame Fuzzing | Low | AX25Toolkit integration |
| Installer/Packaging | High | WiX/MSI, .deb, Docker |

---

## Configuration System (qspacket.cfg)

### File Format
`ini
; QSPacket configuration
NODECALL=W4RSW-7
NODEALIAS=W4RSW
LOCATOR=FN20
MAPCOMMENT=My QSPacket Node
APRSISGATE=false
INTERNETGATEWAY=false
WINLINKRMS=false
DXCLUSTER=false
NODEMAP=false
SNMP=false
AXIPUDP=false

PORT
PORTNUM=1
ID=VHF Port
TYPE=ASYNC
PROTOCOL=KISS
COMPORT=COM1
BAUDRATE=9600
QUALITY=200
MAXFRAME=4
TXDELAY=500
SLOTTIME=100
PERSIST=64
ENDPORT

APPLICATION 1,W4RSW-1,BBS
`

### Supported Directives

| Directive | Scope | Description |
|-----------|-------|-------------|
| NODECALL | Global | Node callsign-SSID |
| NODEALIAS | Global | Node alias (6 chars max) |
| LOCATOR | Global | Maidenhead grid (e.g., FN20) |
| MAPCOMMENT | Global | Description for node maps |
| APRSISGATE | Global | Enable APRS-IS gate (bool) |
| INTERNETGATEWAY | Global | TCP/IP over AX.25 (bool) |
| WINLINKRMS | Global | Winlink RMS gateway (bool) |
| DXCLUSTER | Global | DX cluster (bool) |
| NODEMAP | Global | Node map registration (bool) |
| SNMP | Global | SNMP agent (bool) |
| AXIPUDP | Global | AXIP/AXUDP tunnels (bool) |
| PORT...ENDPORT | Block | Port configuration block |
| APPLICATION | Global | Application definition |

### Port Parameters
| Parameter | Type | Default | Description |
|-----------|------|---------|-------------|
| PORTNUM | int | Auto | Port number |
| ID | string | "" | Display name |
| TYPE | enum | ASYNC | ASYNC, I2C, INTERNAL, EXTERNAL |
| PROTOCOL | enum | KISS | KISS, NETROM, PACTOR, WINMOR |
| COMPORT | string | "" | Serial port (COM1, /dev/ttyUSB0) |
| BAUDRATE | string | 9600 | Serial baud rate |
| IPADDR | string | "" | TCP/IP address |
| TCPPORT | int | 8100 | KISS TCP port |
| UDPPORT | int | 0 | KISS UDP port |
| QUALITY | int | 0 | Link quality (0-255) |
| MAXFRAME | int | 4 | Max outstanding frames |
| TXDELAY | int | 500 | TX keyup delay (ms) |
| SLOTTIME | int | 100 | CSMA slot time (ms) |
| PERSIST | int | 64 | CSMA persistence (1-255) |
| DRIVER | string | "" | External DLL driver |

---

## GUI Specification

### Main Window Layout

`
QSPacket Node Console                    [Min] [Max] [×]
File  Help
Output Area (Scrollable, Consolas, Dark Theme)
Welcome to QSPacket!
Type a command or use the Setup menu.
> STATUS
Node: W4RSW-7 (W4RSW)
Locator: FN20
Ports: 1
Apps: 1

> PORTS
Port 1: VHF Port (ASYNC/KISS)

[Command Input...............................] [Send]
`

### Menu Structure

`
File          Help
Setup Wizard    About
Setup Menu      
Exit            
`

### Setup Wizard (6 Sections)
1. Station Identity - Callsign, Alias, Locator
2. Port Configuration - Protocol, COM port, Baud rate
3. Pure RF / Bridges - 7 checkboxes (all OFF by default)
4. LLM Assistant - Enable, Endpoint, Model, API Key
5. Review - Summary of all settings
6. Finish - Save to qspacket.cfg

### Setup Menu (Tabbed Dialog - 7 Tabs)

| Tab | Contents |
|-----|----------|
| Station Identity | Callsign, Alias, Locator, Map Comment |
| Ports | List with add/remove, protocol, COM port, baud, quality |
| Applications | List with add/remove, app number, callsign, alias |
| Pure RF / Bridges | 7 checkboxes (APRS-IS, Internet, Winlink, DX, NodeMap, SNMP, AXIP) |
| LLM Assistant | Enable, Endpoint, Model, API Key, Info text |
| Advanced | Placeholder for future settings |

---

## Console Commands Reference

| Command | Syntax | Description |
|---------|--------|-------------|
| STATUS | STATUS | Show node status (call, alias, locator, counts) |
| PORTS | PORTS | List all configured ports |
| APPS | APPS | List all applications |
| NODES | NODES | Show NODES table |
| ROUTES | ROUTES | Show ROUTES table |
| MHEARD | MHEARD [port] | Show heard stations |
| INFO | INFO | Show node info |
| WARNINGS | WARNINGS | Show config parser warnings |
| UNMAPPED | UNMAPPED | Show unmapped config directives |
| HELP | HELP | Show command list |
| CONNECT | CONNECT <call> [port] | Connect to station |
| DISCONNECT | DISCONNECT | Disconnect current session |
| HELP | HELP | Show help text |

### LLM Plain-English Examples

| User Input | Translated Command |
|------------|-------------------|
| show me the ports | PORTS |
| what's the node status? | STATUS |
| connect to W4RSW-1 on port 2 | CONNECT W4RSW-1 2 |
| list the nodes | NODES |
| what stations have you heard? | MHEARD |

---

## Pure RF Baseline (Security Philosophy)

All external bridges disabled by default. Sysop must explicitly enable each:

| Bridge | Default | Purpose |
|--------|---------|---------|
| APRS-IS Gate | OFF | APRS internet gateway |
| Internet Gateway | OFF | TCP/IP over AX.25 |
| Winlink RMS | OFF | Winlink email gateway |
| DX Cluster | OFF | DX spotting network |
| Node Map | OFF | Public node registration |
| SNMP | OFF | Network monitoring |
| AXIP/AXUDP | OFF | Internet AX.25 tunnels |

Rationale: Pure RF operation by default prevents accidental internet exposure, respects band plans, and complies with license restrictions.

---

## Access Control System (License-Class Based)

### License Classes (US FCC)

| Class | HF Access | VHF/UHF Access |
|-------|-----------|----------------|
| Extra | Full | Full |
| Advanced | Full | Full |
| General | Full | Full |
| Technician | No HF | Full |
| Novice | No HF | Limited |
| Unknown | Prompt | Prompt |

### Port Classification

| Port Type | Classification | Required License |
|-----------|----------------|------------------|
| PACTOR/WINMOR/ARDOP/VARA | HF | General+ |
| KISS (VHF/UHF marked) | VHF/UHF | Technician+ |
| NET/ROM (HF) | HF | General+ |
| NET/ROM (VHF) | VHF/UHF | Technician+ |

---

## LLM Command Assistant

### Architecture

User Input to LLM Command Service to Ollama/OpenAI API to Command Translation to Confirmation Dialog to Execute Command

### Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| Enabled | false | Master toggle |
| Endpoint | http://localhost:11434/v1/chat/completions | Ollama/OpenAI API |
| Model | qwen2-0.5b | Small, fast model |
| API Key | "" | Optional (OpenAI) |
| Require Confirmation | true | Safety gate |

### Supported Commands (LLM Output)

STATUS, PORTS, APPS, NODES, ROUTES, MHEARD, INFO, WARNINGS, UNMAPPED, HELP, CONNECT <call> [port], DISCONNECT

### Safety

- Never executes without explicit confirmation
- Shows translated command before execution
- Logs all LLM interactions
- Disabled by default

---

## Project Structure

`
QSPacket/
QSPacket.csproj
Program.cs
App.axaml / App.axaml.cs
app.manifest
Models/
ConfigModels.cs
Core/
CoreModels.cs
NodeRuntime.cs
Services/
QspacketConfigParser.cs
LlmCommandService.cs
PortManager.cs
AccessControlService.cs
Ax25Packet.cs
ViewModels/
MainWindowViewModel.cs
SetupWizardViewModel.cs
SetupMenuViewModel.cs
Views/
MainView.axaml / .cs
MainWindow.axaml / .cs
SetupWizardWindow.axaml / .cs
SetupMenuWindow.axaml / .cs
App.axaml / .cs
Program.cs
out/
QSPacket.exe (41 MB single-file)
`

---

## Build and Deployment

### Prerequisites

- .NET 8 SDK
- Windows 10/11 (win-x64 target)

### Build Commands

`ash
dotnet restore
dotnet build -c Release
dotnet publish -c Release -o ./out
cd out
QSPacket.exe
`

### Output

`
out/
QSPacket.exe          (41 MB, single-file)
libSkiaSharp.dll
libHarfBuzzSharp.dll
av_libglesv2.dll
`

### Target Platforms

| Platform | Status | Notes |
|----------|--------|-------|
| Windows 10/11 (x64) | Primary | win-x64 RID |
| Linux (x64) | Ready | Change RID to linux-x64 |
| macOS (ARM64) | Ready | Change RID to osx-arm64 |
| Raspberry Pi (ARM64) | Ready | linux-arm64 RID |

---

## Deployment Files

### qspacket.cfg (Auto-generated on first run)

`ini
; QSPacket configuration
NODECALL=W4RSW-7
NODEALIAS=W4RSW
LOCATOR=FN20
MAPCOMMENT=My QSPacket Node
APRSISGATE=false
INTERNETGATEWAY=false
WINLINKRMS=false
DXCLUSTER=false
NODEMAP=false
SNMP=false
AXIPUDP=false

PORT
PORTNUM=1
ID=VHF Port
TYPE=ASYNC
PROTOCOL=KISS
COMPORT=COM1
BAUDRATE=9600
QUALITY=200
MAXFRAME=4
TXDELAY=500
SLOTTIME=100
PERSIST=64
ENDPORT

APPLICATION 1,W4RSW-1,BBS
`

---

## Development Guidelines

### Code Standards

- Clean Architecture: Core logic separated from UI
- Nullable Reference Types: Enabled project-wide
- Async/Await: All I/O operations async
- Error Handling: Never swallow exceptions; log warnings
- Pure RF Defaults: All external features OFF by default

### Adding Features

1. Models to Core/Models or Models/ConfigModels.cs
2. Services to Services/ (clean, testable classes)
3. ViewModels to ViewModels/ (CommunityToolkit.Mvvm)
4. Views to Views/ (Avalonia XAML + code-behind)
5. Commands to MainWindowViewModel.SendCommand()

---

## Roadmap Summary

### Phase 1: Foundation COMPLETE

Project structure, Avalonia UI, config system
Config parser/serializer with warnings
Main window with console
Setup Wizard + Setup Menu
Pure RF baseline enforcement

### Phase 2: Core Node Functions IN PROGRESS

NET/ROM Routing Engine (L3/L4)
KISS Port Manager (full implementation)
AX.25 Frame Encode/Decode
NET/ROM Node/Route Tables

### Phase 3: Services Layer

BBS (FBB Forwarding, Message Store)
Chat Service
APRS Digipeater/IGate
Winlink RMS Interface
DX Cluster Client

### Phase 4: Advanced Protocols

IL2P/FX.25 Framing
ROSE/X.25 Support
INP3 over TCP
FlexNet Interop

### Phase 5: Management and Deployment

Web Management UI (REST/WebSocket)
Hamlib Rig Control
Installer (WiX, .deb, Docker)
Frame Fuzzing (AX25Toolkit)
Documentation

---

## License and Legal

- License: MIT (FOSS)
- Clean Room: No BPQ/LinBPQ code copied
- Patents: No patented algorithms used
- Compliance: FCC Part 97 aware (station ID, encryption guard)
- Attribution: CommunityToolkit.Mvvm, Avalonia, .NET
