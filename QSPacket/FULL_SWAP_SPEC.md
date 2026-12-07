# FULL_SWAP_SPEC.md — Complete Swap Specification for QSPacket

> **Purpose**: Enable another thread/model to perform a *full swap* of the current console/stubbed codebase into a complete, production-ready .NET 8 + Avalonia UI desktop application — without guessing.

---

## 1. Full-Swap Objective & Core Values

### Objective
Replace the current console-loop/stubbed-menu codebase with a **complete, cross-platform .NET 8 + Avalonia 11 desktop GUI application** that implements a full-featured HF/VHF/UHF packet radio node with:
- A modern Avalonia 11 (Fluent theme) desktop UI
- A first-run **Setup Wizard** and a persistent **Setup Menu** (tabbed preferences dialog)
- A plain-English **LLM Command Layer** (`LlmCommandService`) that translates natural language into structured QSPacket actions
- A **Pure RF by default** posture: all IP/internet bridges and external telemetry/reporting disabled unless explicitly enabled
- Honest state & error handling: clean `qspacket.cfg` read/write, parser warnings/unmapped lines recorded and exposed, no fake RF or fake hardware/protocol activity

### Core Values (Non-Negotiable)
| Value | Requirement |
|-------|-------------|
| **Pure RF by Default** | All IP/internet bridges (APRS-IS, Internet Gateway, Winlink RMS, DX Cluster, Node Map, SNMP, AXIP/AXUDP) default to `false`. User must explicitly enable. |
| **Honest State & Errors** | `qspacket.cfg` read/write is atomic and validated. Parser warnings and unmapped directives are recorded and exposed via `WARNINGS`/`UNMAPPED` commands. No silent failures. No fake RF, no fake hardware status, no fake protocol activity. |
| **Cross-Platform Paths & Device Hooks** | File paths use `Path.Combine` / `Environment.GetFolderPath`. Serial/device abstractions (`IKissTnc`) allow Windows (`COMx`) and Linux (`/dev/ttyUSBx`, `/dev/ttyACMx`) without code changes. |
| **Clean Separation** | Core logic (`Config`, `Core`, `Framing`, `Services`, `LlmCommandService`) is pure C# with zero Avalonia dependencies. UI layer (`Views`, `ViewModels`) references core only. |
| **No Stubs in Shipping Code** | Every menu item, button, and command has a real implementation or a clearly marked `NotImplementedException` with a GitHub issue link. No silent no-ops. |

---

## 2. Target Architecture & Component Mapping

### High-Level Layer Diagram

```
┌──────────────────────────────────────────────────────────────────────────────┐
│                              QSPacket Application                             │
├──────────────────────────────────────────────────────────────────────────────┤
│  AVALONIA UI LAYER (Views / ViewModels)                                      │
│  ┌──────────────┐ ┌──────────────────┐ ┌─────────────────┐ ┌─────────────┐  │
│  │ MainWindow   │ │ SetupWizardWindow│ │ SetupMenuWindow │ │ Dialogs     │  │
│  │ MainView     │ │ (6-step wizard)  │ │ (7-tab prefs)   │ │ (Connect,   │  │
│  │ (Console)    │ │                  │ │                 │ │  Confirm)   │  │
│  └──────────────┘ └──────────────────┘ └─────────────────┘ └─────────────┘  │
│           ▲                    ▲                    ▲                   ▲    │
│           │                    │                    │                   │    │
├───────────┼────────────────────┼────────────────────┼───────────────────┼────┤
│  VIEWMODEL LAYER (CommunityToolkit.Mvvm)                                       │
│  ┌──────────────────┐ ┌──────────────────┐ ┌──────────────────┐             │
│  │ MainWindowVM     │ │ SetupWizardVM    │ │ SetupMenuVM      │             │
│  │ (commands,       │ │ (wizard state,   │ │ (tabs, bindings, │             │
│  │  config, runtime)│ │  navigation)     │ │  apply/ok/cancel)│             │
│  └──────────────────┘ └──────────────────┘ └──────────────────┘             │
│           ▲                    ▲                    ▲                      │
├───────────┼────────────────────┼────────────────────┼──────────────────────┤
│  CORE SERVICES LAYER (Pure C#, Zero Avalonia Deps)                            │
│  ┌──────────────────┐ ┌──────────────┐ ┌──────────────┐ ┌──────────────┐   │
│  │ QspacketConfig   │ │ LlmCommand   │ │ PortManager  │ │ AccessControl│   │
│  │ Parser/Serializer│ │ Service      │ │ (KISS TNC)   │ │ Service      │   │
│  └──────────────────┘ └──────────────┘ └──────────────┘ └──────────────┘   │
│  ┌──────────────┐ ┌──────────────┐ ┌──────────────┐ ┌──────────────┐       │
│  │ AccessControl │ │ Ax25Packet   │ │ BbsService   │ │ ChatService  │       │
│  │ Service       │ │ (AX.25)      │ │ (stub)       │ │ (stub)       │       │
│  └──────────────┘ └──────────────┘ └──────────────┘ └──────────────┘       │
│           ▲                    ▲                    ▲                   ▲    │
├───────────┼────────────────────┼────────────────────┼──────────────────────┤
│  DATA MODELS (Plain C# POCOs, Zero Deps)                                       │
│  QspacketConfig, PortConfig, ApplicationConfig, PortConfig, RouteEntry,    │
│  NodeEntry, RoutingTable, PortStatus, LinkStatus, NodeIdentity, etc.       │
└──────────────────────────────────────────────────────────────────────────────┘
```

---

### File/Class → Swap Action Mapping

| File / Class | Current State | Swap Action | Target |
|--------------|---------------|-------------|--------|
| **Models/ConfigModels.cs** | ✅ Complete | **KEEP** | Keep as-is; add `INotifyPropertyChanged` to `PortViewModel`/`ApplicationViewModel` if not using `CommunityToolkit.Mvvm` `[ObservableProperty]` |
| **Core/CoreModels.cs** | ✅ Complete | **KEEP** | Keep; add `INotifyPropertyChanged` to runtime-observable types (`PortStatus`, `LinkStatus`, etc.) |
| **Core/NodeRuntime.cs** | ✅ Complete | **KEEP** | Implement `INodeRuntime` fully; wire into `MainWindowViewModel` |
| **Services/QspacketConfigParser.cs** | ✅ Works | **KEEP** | Add `SerializeAsync` / `ParseAsync`; ensure atomic write (temp file + rename) |
| **Services/LlmCommandService.cs** | ✅ Exists | **REFINE** | Add cancellation token, structured logging, response validation, retry policy |
| **Services/PortManager.cs** | Stub (opens port, sends KISS params) | **REPLACE** | Full KISS state machine (param negotiation, frame escape/unescape, async read loop, reconnect) |
| **Services/AccessControlService.cs** | Stub (returns `Unknown`) | **REPLACE** | Add FCC ULS/QRZ lookup (cached), persistent `callsign_cache.json`, band-plan aware port classification |
| **Services/Ax25Packet.cs** | Stub (encode/decode callsign only) | **REPLACE** | Full AX.25 v2.2 encode/decode (HDLC, FCS, bit-stuffing, UI/I/S frames) |
| **Services/Ax25Packet.cs** | Missing | **ADD** | `Framing/Il2pFrame.cs`, `Framing/Fx25Frame.cs` (IL2P/FX.25 support) |
| **Services/BbsService.cs** | Missing | **ADD** | `BbsService.cs` (message store, FBB forwarding, user mgmt) |
| **Services/ChatService.cs** | Missing | **ADD** | `ChatService.cs` (rooms, users, history) |
| **Services/AprsService.cs** | Missing | **ADD** | `AprsService.cs` (digipeater, IGate, APRS-IS client) |
| **Services/WinlinkRmsService.cs** | Missing | **ADD** | `WinlinkRmsService.cs` (RMS connect, message xfer) |
| **Services/DxClusterService.cs** | Missing | **ADD** | `DxClusterService.cs` (telnet client, spot filtering) |
| **Services/SnmpService.cs** | Missing | **ADD** | `SnmpService.cs` (SharpSnmpLib agent) |
| **Services/NodeMapService.cs** | Missing | **ADD** | `NodeMapService.cs` (M0LTEMapInfo registration) |
| **Services/LlmCommandService.cs** | Exists | **REFINE** | Add cancellation, structured logging, retry, response validation, circuit breaker |
| **ViewModels/MainWindowViewModel.cs** | Works | **REFINE** | Wire `LlmCommandService`, `PortManager`, `AccessControlService`, `NodeRuntime`; add async command execution with progress/cancellation |
| **ViewModels/SetupWizardViewModel.cs** | Stub (no persistence) | **REPLACE** | Multi-step wizard with validation, persistence to `qspacket.cfg`, config reload |
| **ViewModels/SetupMenuViewModel.cs** | Stub (no persistence) | **REPLACE** | Full two-way binding, `Apply`/`OK` persistence, config reload, dynamic port/app add/remove |
| **Views/MainView.axaml** | Basic console | **REPLACE** | Rich console (colorized output, command history ↑/↓, auto-complete, timestamp toggle) |
| **Views/MainWindow.axaml** | Basic shell | **REPLACE** | Full layout: toolbar, status bar, dockable panels (Ports, Routes, MHeard, Log) |
| **Views/SetupWizardWindow.axaml** | Single-page scroll | **REPLACE** | Multi-step wizard (Step 1 Identity → Step 2 Ports → Step 3 Bridges → Step 4 LLM → Review → Finish) with validation |
| **Views/SetupMenuWindow.axaml** | 7 tabs, stubbed | **REFINE** | Two-way binding, validation, dirty tracking, Apply/OK/Cancel semantics |
| **App.axaml / App.axaml.cs** | Minimal | **KEEP** | Add global exception handler, theme switching, splash screen |
| **Program.cs** | Standard | **KEEP** | Add CLI args (`--config`, `--headless`, `--migrate-config`) |
| **QSPacket.csproj** | win-x64 only | **REFINE** | Add `linux-x64`, `linux-arm64`, `osx-arm64` RID targets; conditional `System.IO.Ports` |
| **app.manifest** | Basic | **KEEP** | Add `dpiAware`, `highResolutionScrollingAware` |

---

## 3. Required GUI, Wizard, Menu & LLM Features

### 3.1 Main Desktop Window — `MainWindow` + `MainView`

| Region | Requirement |
|--------|-------------|
| **Title Bar** | `QSPacket Node Console — {NodeCall} ({NodeAlias})` |
| **Toolbar** | Buttons: Connect, Disconnect, Setup Wizard, Setup Menu, Clear Log, Save Log, Toggle Timestamps, Toggle Colors |
| **Status Bar** | Left: Node identity (`{NodeCall} ({NodeAlias}) @ {Locator}`). Center: Port status icons (🟢/🔴 per port). Right: Buffer usage, uptime, TX/RX counters |
| **Central Pane (DockPanel)** | **Left Dock (250px)**: Collapsible tree — Ports ▸ Port 1 (🟢 KISS Serial), Routes ▸ 5 entries, MHeard ▸ 12 entries. **Center**: Rich log console (colorized, timestamps, search, copy, clear, export). **Right Dock (200px)**: Live port stats (TX/RX bytes, frames, quality), MHeard list (double-click → Connect) |
| **Bottom Command Bar** | `> [input box with history ↑/↓, Tab autocomplete] [Send] [LLM 🤖]` — LLM button opens inline plain-English input with preview |
| **Menu Bar** | **File**: New Config, Open Config…, Save Config, Save Config As…, Import BPQ cfg…, Export Config, ──────, Setup Wizard, Setup Menu, ──────, Exit<br>**Ports**: Open All, Close All, Port 1…, Port 2…, ──────, Port Monitor<br>**Tools**: Connect…, Disconnect, Node Browser, Route Manager, MHeard Viewer, ──────, BBS, Chat, APRS Monitor, ──────, LLM Command Assistant…, ──────, Frame Analyzer, Band Plan Calculator<br>**Help**: Documentation, Band Plans, About |
| **Keyboard Shortcuts** | `Ctrl+N` New Config, `Ctrl+O` Open, `Ctrl+S` Save, `Ctrl+Shift+S` Save As, `Ctrl+W` Setup Wizard, `Ctrl+,` Setup Menu, `Ctrl+L` Clear Log, `F1` Help, `Esc` Cancel dialog |

### 3.2 Setup Wizard — `SetupWizardWindow` (6 Steps, Modal)

| Step | Title | Fields / Controls | Validation |
|------|-------|-------------------|------------|
| 1 | **Station Identity** | Node Call (regex `^[A-Z0-9]{1,6}-?[0-9]?$`), Alias (1-6 alnum), Locator (4/6 char Maidenhead), Map Comment | Regex + Maidenhead validator |
| 2 | **Ports** | Dynamic list: Add/Remove ports. Per port: ID, Protocol (KISS Serial/TCP/UDP, NET/ROM), COM Port / IP:Port, Baud, TXDelay, SlotTime, Persist, MaxFrame, Quality | PortNum unique, COM port exists (Windows) or `/dev/` exists (Linux) |
| 3 | **Applications** | Dynamic list: App#, Callsign, Alias | App# unique, Callsign valid |
| 4 | **Pure RF / Bridges** | 7 checkboxes (APRS-IS, Internet GW, Winlink RMS, DX Cluster, Node Map, SNMP, AXIP/UDP) — all **unchecked** by default | Tooltip explains each |
| 5 | **LLM Assistant** | Enable checkbox, Endpoint URL, Model, API Key (password box), Test Connection button | URL format, reachable endpoint |
| 6 | **Review & Finish** | Read-only summary of all sections; **Finish** writes `qspacket.cfg` atomically, reloads config, shows success toast | All required fields filled |

**Navigation**: Back/Next enabled per validation; Cancel closes without saving; Finish saves atomically (temp file + rename), triggers config reload in `MainWindowViewModel`, shows toast "Configuration saved".

---

### 3.3 Setup Menu — `SetupMenuWindow` (Tabbed Preferences Dialog, Modeless)

| Tab | Contents | Persistence |
|-----|----------|-------------|
| **Station Identity** | Node Call, Alias, Locator, Map Comment | `Apply`/`OK` writes `qspacket.cfg` |
| **Ports** | `ItemsControl` bound to `ObservableCollection<PortViewModel>`; Add/Remove buttons; per-port: ID, Protocol (KISS Serial/TCP/UDP, NET/ROM), COM Port / IP:Port, Baud, TXDelay, SlotTime, Persist, MaxFrame, Quality | `Apply`/`OK` serializes full config |
| **Applications** | `ItemsControl` bound to `ObservableCollection<ApplicationViewModel>`; Add/Remove; per-app: App#, Callsign, Alias | `Apply`/`OK` |
| **Pure RF / Bridges** | 7 checkboxes (APRS-IS, Internet GW, Winlink RMS, DX Cluster, Node Map, SNMP, AXIP/UDP) — **all OFF by default** | `Apply`/`OK` |
| **LLM Assistant** | Enable toggle, Endpoint, Model, API Key (password), Test Connection | `Apply`/`OK` |
| **Advanced** | Log level, Buffer sizes, Timers (T1/T2/T3), Auto-save interval, Config backup count | `Apply`/`OK` |

**Buttons**: Cancel (discard, close), Apply (save, keep open), OK (save, close). Dirty tracking: `IsDirty` flag, prompt on close if unsaved.

---

### 3.4 Plain-English LLM Command Layer — `LlmCommandService`

#### Interface
```csharp
public sealed class LlmCommandService
{
    public bool Enabled { get; set; } = false;
    public string Endpoint { get; set; } = "http://localhost:11434/v1/chat/completions";
    public string Model { get; set; } = "qwen2-0.5b";
    public string ApiKey { get; set; } = "";
    public bool RequireConfirmation { get; set; } = true;

    public async Task<LlmCommandResult> TranslateAsync(string userInput, CancellationToken ct = default);
}
```

#### Result
```csharp
public sealed class LlmCommandResult
{
    public bool Success { get; init; }
    public string Command { get; init; } = "";      // e.g. "CONNECT W4RSW-1 2"
    public string RawResponse { get; init; } = "";  // raw LLM output
    public string Error { get; init; } = "";
    public bool RequiresConfirmation { get; init; } = true;
    public bool IsStateChanging { get; init; }      // true for CONNECT, DISCONNECT, etc.
}
```

#### System Prompt (Embedded)
> You are a command translator for a packet radio node. Translate the user's plain English request into **exactly one** of these commands (uppercase, no extra text):
> `STATUS`, `PORTS`, `APPS`, `NODES`, `ROUTES`, `MHEARD`, `INFO`, `WARNINGS`, `UNMAPPED`, `HELP`, `CONNECT <call> [port]`, `DISCONNECT`.
> If the request cannot be mapped, respond `UNKNOWN`.
> Examples: "show me the ports" → `PORTS`; "connect to W4RSW-1 on port 2" → `CONNECT W4RSW-1 2`.

#### Integration in `MainWindowViewModel`
- **LLM Button** (🤖) in command bar opens inline flyout: plain-English input → `TranslateAsync` → shows **preview card** with parsed command, `IsStateChanging` badge, Confirm/Cancel.
- **Confirmation Required**: State-changing commands (`CONNECT`, `DISCONNECT`, any future `SEND`, `FORWARD`) **never** execute without explicit user click on "Confirm".
- **Disabled by Default**: `Enabled=false` until user configures endpoint/model in Setup Menu and toggles Enable.
- **Logging**: Every translation logged (input → raw LLM output → parsed command) to `logs/llm-command.log`.

---

## 4. Current Workspace Audit (Live vs. Stubbed / Broken)

| Area | Status | Details |
|------|--------|---------|
| **Build** | ✅ Passes | `dotnet build -c Release` succeeds (4 warnings: unused fields in parser, access control, port manager) |
| **Publish** | ✅ Works | `dotnet publish -c Release -o ./out` → `QSPacket.exe` (41 MB) + native libs |
| **Run** | ✅ Launches | GUI opens, menus work, console commands work, wizard/menu windows open |
| **Config Parser** | ✅ Works | Parses `PORT`/`ENDPORT`, `APPLICATION`, global keys; records warnings/unmapped |
| **Config Serializer** | ✅ Works | `Serialize()` produces valid `qspacket.cfg` |
| **Main Window** | ✅ Works | Menu bar, command bar, output console, commands execute |
| **Setup Wizard** | ⚠️ **Stub** | Opens, shows fields, but **no validation, no navigation, no persistence** |
| **Setup Menu** | ⚠️ **Stub** | Opens with 7 tabs, but **no persistence, no Apply/OK logic, no config reload** |
| **Console Commands** | ✅ Work | STATUS, PORTS, APPS, NODES, ROUTES, MHEARD, INFO, WARNINGS, UNMAPPED, HELP, CONNECT, DISCONNECT |
| **LLM Command Service** | ✅ Compiles | **Not integrated** into command bar; no confirmation UI; `Enabled=false` by default |
| **Setup Wizard VM** | ❌ **Broken** | `BackCommand`/`NextCommand`/`FinishCommand` are empty `TODO`; `Finish` does not save |
| **Setup Menu VM** | ❌ **Broken** | `Apply`/`Ok`/`AddPort`/`AddApplication` are empty `TODO`; no config save/reload |
| **PortManager** | 🟡 Stub | Opens serial port, sends KISS init bytes; **no read loop, no frame parsing, no reconnect** |
| **AccessControlService** | 🟡 Stub | Returns `Unknown` for all callsigns; no cache persistence, no FCC/QRZ lookup |
| **Ax25Packet** | 🟡 Stub | Only callsign encode/decode; **no frame encode/decode, no FCS, no bit-stuffing** |
| **BbsService / ChatService / AprsService / WinlinkRmsService / DxClusterService** | ❌ Missing | Not implemented |
| **LlmCommandService** | ✅ Compiles | **Not wired** into command bar; no confirmation dialog; `Enabled=false` default |
| **Config Serializer** | ✅ Works | Missing `BAUDRATE` in output; missing `MAPCOMMENT` in some cases |
| **Warnings** | 4 CS0414/CS0169 | Unused fields (`currentSection`, `_cacheFile`, `_parser`, `ex`) |

### Build Warnings (Current)
| File | Warning | Fix |
|------|---------|-----|
| `QspacketConfigParser.cs:224` | CS0414 `currentSection` assigned but never used | Remove field or use it |
| `AccessControlService.cs:11` | CS0414 `_cacheFile` assigned but never used | Use for cache persistence or remove |
| `PortManager.cs:41` | CS0168 `ex` declared but never used | Log or remove |
| `MainWindowViewModel.cs:26/30` | CS0169/CS8618 `_parser` never used / non-nullable | Remove or initialize |

---

## 5. Execution Steps & Verification Checklist

### 5.1 Ordered Build / Swap Steps

```bash
# 0. Prerequisites
# - .NET 8 SDK installed
# - Windows 10/11 (win-x64) or Linux (linux-x64/linux-arm64)

# 1. Clean & Restore
cd F:\cherry work directory\QSPacket
dotnet clean
dotnet restore

# 2. Build (Release)
dotnet build -c Release
# → Must succeed with 0 errors, ≤ 4 warnings (see audit table)

# 3. Publish (Single-file, Self-contained)
dotnet publish -c Release -o ./out
# → Produces: QSPacket.exe (~41 MB) + libSkiaSharp.dll + libHarfBuzzSharp.dll + av_libglesv2.dll

# 4. Run GUI
cd out
QSPacket.exe
# → GUI launches, shows MainWindow with menu bar, command bar, output console

# 5. First-Run Config Creation
# App creates qspacket.cfg in working directory if missing (starter config)
```

---

### 5.2 Verification Checklist (Must Pass All)

| # | Check | How to Verify | Pass Criteria |
|---|-------|---------------|---------------|
| **1** | **GUI Launches** | Run `QSPacket.exe` | MainWindow appears with menu bar, command bar, output console; no exceptions |
| **2** | **Menus Work** | Click File → Setup Wizard, File → Setup Menu, Help → About | All menu items open correct windows/dialogs; no no-ops |
| **3** | **Console Commands** | Type `STATUS`, `PORTS`, `APPS`, `NODES`, `ROUTES`, `MHEARD`, `INFO`, `WARNINGS`, `UNMAPPED`, `HELP`, `CONNECT W4RSW-1 1`, `DISCONNECT` | Each produces correct output in console; no exceptions |
| **4** | **Setup Wizard Opens** | File → Setup Wizard | Modal wizard opens with 6 steps; all fields editable |
| **5** | **Wizard Validation** | Enter invalid callsign (e.g., `INVALID!!`), click Next | Validation blocks navigation; error shown |
| **6** | **Wizard Persistence** | Fill all steps validly, click Finish | `qspacket.cfg` created/updated atomically; config reloaded in MainWindow; toast shown |
| **7** | **Config Reload** | After wizard Finish, type `STATUS` | Shows new NodeCall, NodeAlias, Locator, Ports count |
| **8** | **Setup Menu Opens** | File → Setup Menu | Modeless tabbed dialog opens with 7 tabs |
| **9** | **Setup Menu Persistence** | Change NodeCall in Station Identity tab, click Apply | `qspacket.cfg` updated; `STATUS` reflects change without restart |
| **10** | **Setup Menu OK** | Change Locator, click OK | Config saved, dialog closes, config reloaded |
| **11** | **Setup Menu Cancel** | Change NodeAlias, click Cancel | Change discarded; `STATUS` shows old value |
| **11** | **Pure RF Defaults** | Fresh config (delete `qspacket.cfg`, restart) | All 7 bridge flags `false` in `STATUS`/`Setup Menu` |
| **12** | **Bridge Toggle Persistence** | Enable APRS-IS Gate in Setup Menu, Apply, restart | Flag remains `true` in config and UI |
| **13** | **LLM Service Disabled by Default** | Click LLM 🤖 button, type "show ports" | Flyout shows "LLM service is disabled. Configure in Setup Menu." |
| **14** | **LLM Enable & Translate** | Setup Menu → LLM Assistant → Enable + Endpoint + Model, Apply; Main → LLM 🤖 → "show me the ports" | Preview shows `PORTS`; Confirm executes command; output shows port list |
| **14** | **LLM Confirmation Gate** | LLM → "connect to W4RSW-1" | Preview shows `CONNECT W4RSW-1` with ⚠️ State-changing badge; **does not execute** until Confirm clicked |
| **15** | **LLM Cancellation** | LLM → "connect to W4RSW-1", click Cancel | Command not executed; output unchanged |
| **16** | **Config Persistence** | Edit `qspacket.cfg` externally (add `PORTNUM=2`), restart | New port appears in `PORTS` and Setup Menu |
| **17** | **Parser Warnings** | Add invalid line `INVALID=LINE` to config, restart | `WARNINGS` command shows parser warning |
| **18** | **Unmapped Directives** | Add `UNKNOWN_DIRECTIVE=foo` to config, restart | `UNMAPPED` command shows the line |
| **19** | **Atomic Config Write** | Kill app during Save (Task Manager → End Task) | `qspacket.cfg` not corrupted; valid on next start |
| **20** | **Cross-Platform Paths** | Run on Linux (copy `out/` to Linux, `chmod +x QSPacket`, run) | App launches; config path uses `Environment.GetFolderPath`; serial ports use `/dev/ttyUSB*` |

---

### 5.3 Post-Swap Definition of Done

The swap is **complete** when **all 20 verification checks pass** on Windows (win-x64) and **checks 1–19 pass on Linux (linux-x64)**.

---

## Appendix: Minimal Diff Checklist for the Swap

| File | Action |
|------|--------|
| `Models/ConfigModels.cs` | Add `BaudRate` to `Serialize()`; make `PortViewModel`/`ApplicationViewModel` `[ObservableProperty]` |
| `Services/QspacketConfigParser.cs` | Remove unused `currentSection`; add `SerializeAsync`/`ParseAsync` with atomic write |
| `Services/PortManager.cs` | **Replace** with full KISS async state machine (read loop, frame buffer, escape/unescape, reconnect) |
| `Services/AccessControlService.cs` | Implement FCC ULS/QRZ lookup (cached), `callsign_cache.json` persistence, band-plan port classification |
| `Services/Ax25Packet.cs` | Full AX.25 v2.2 encode/decode (HDLC, FCS-CCITT, bit-stuffing, UI/I/S frames) |
| `Services/BbsService.cs` | **Add** (message store, FBB forwarding, user mgmt) |
| `Services/ChatService.cs` | **Add** (rooms, users, history) |
| `Services/AprsService.cs` | **Add** (digipeater, IGate, APRS-IS client) |
| `Services/LlmCommandService.cs` | Add `CancellationToken`, retry policy, response validation, circuit breaker |
| `ViewModels/MainWindowViewModel.cs` | Wire `LlmCommandService`, `PortManager`, `AccessControlService`, `NodeRuntime`; async commands with progress |
| `ViewModels/SetupWizardViewModel.cs` | **Replace**: multi-step validation, `Finish` → `Serialize()` + atomic write + config reload |
| `ViewModels/SetupMenuViewModel.cs` | **Replace**: two-way binding, dirty tracking, `Apply`/`Ok` → `Serialize()` + atomic write + config reload |
| `Views/MainView.axaml` | Rich console (color, history, autocomplete, timestamp toggle) |
| `Views/MainWindow.axaml` | Toolbar, status bar, dockable panels (Ports, Routes, MHeard, Log) |
| `Views/SetupWizardWindow.axaml` | Multi-step wizard with validation per step |
| `Views/SetupMenuWindow.axaml` | Two-way binding, dirty tracking, Apply/OK/Cancel semantics |
| `QSPacket.csproj` | Add `linux-x64`, `linux-arm64`, `osx-arm64` RIDs; conditional `System.IO.Ports` |

---

**End of FULL_SWAP_SPEC.md** — This document contains every decision, mapping, and verification step needed to execute the full swap without further clarification.