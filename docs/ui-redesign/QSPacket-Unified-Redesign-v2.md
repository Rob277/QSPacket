# QSPacket — Unified UI Redesign Specification (v2)

**Target:** Avalonia desktop application (Windows and Linux)  
**Scope:** Main shell, Dashboard, Console and Network workspaces  
**Working branch:** `ui/visual-appeal` (frozen snapshot: `ui/control-room-redesign` at `13b7841`; do not commit to it)  
**Companion plan (separate project):** `QSPacket-Setup-Modem-Plan-v2.md`  
**Status:** Specification aligned to the code as built. **Phases 0–6 are done.** Phase 7 is pending: the step-by-step script is `docs/ui-redesign/phase7-real-node-script.md`, and the owner runs it on real hardware.

---

## 0. About this document

This document **supersedes** `QSPacket-Unified-Redesign.md` (v1), the Vision, the Addendum and Gemini's plan. Where it differs from them, the code as built and this document win.

### Rules for the agent

- **Verify before building.** Before relying on any class, property or command named here, confirm it exists. If it doesn't, or behaves differently, **stop and report**. Never create a class to match this spec's wording.
- **Existing behaviour wins** over this spec wherever they disagree about what data means.
- **One commit per item**, with the gate (§12) run after each.
- **Report first** where this document says "report first"; do not build until the owner decides.
- **Never** use a tool that rewrites line endings across a file. The repository stores LF for C# and XAML.
- No Setup or modem work on this branch (see the companion plan).

---

## 1. Vision

QSPacket should feel like a calm, purpose-built radio-network control application, not a generic dashboard and not a retro terminal. The redesign changes **presentation and navigation**, not the packet-radio product underneath.

Open on a **Dashboard** that answers:

1. Is my node running and healthy?
2. Are my radio interfaces and services working?
3. Does anything need my attention?

Dedicated workspaces: **Dashboard**, **Console**, **Network**. Everything else stays reachable through the sidebar, menus and Ctrl+K.

> **Principle: reduce simultaneous choices, not capability.**

---

## 2. Goals and non-goals

### Goals

- Immediately understandable first screen for a new sysop.
- Clear hierarchy between health, primary actions and diagnostic detail.
- Full-width Console and Network.
- All experienced-operator workflows and shortcuts preserved.
- Reuse existing data and view models.
- Comfortable at the minimum window and at larger text scales.

### Non-goals

This project must **not** change:

- AX.25, NET/ROM, INP3, BBS, forwarding, RMS, APRS, ARDOP, VARA or modem behaviour.
- Configuration directives, **defaults**, file formats or compatibility rules.
- Radio, PTT, audio, or port/node **start and stop semantics**. In particular, **do not add Node → Start/Stop**. A stop command changes lifecycle and drops sessions; it is written up in `docs/ui-redesign/proposals/node-stop-start.md` for a separate change.
- Existing safety confirmations.
- The Setup window, Setup Wizard and their configuration logic.
- Core note text and severities (`ConfigNotes`).

Do **not** add: a statistics engine, remote management, AI status interpretation, decorative visualisations, or any new settings file, key or format. A runtime old/new UI toggle is out of scope; comparison uses branches.

---

## 3. Visual system

### 3.1 Presets and tokens

Seven presets ship: **Default, Night (red), Shack (high contrast), Paper (light), Midnight, Amber, Phosphor.** Tokens are **keys**, not one palette: every preset defines every token. `ThemePalette.Tokens()` derives all tokens from the nine editable swatches; `AppTheme.Apply` publishes each as `<Name>Brush` and `<Name>Color`.

Values below are the **Default** preset; other presets derive their own.

| Token | Default value | Role |
|---|---:|---|
| `AppBackground` | `#14191F` | Canvas (old `SurfaceBrush`) |
| `NavSurface` | `#191F26` | Sidebar, menu, status bar chrome (old `PanelBrush`) |
| `PrimarySurface` | existing card shade | Cards and workspace surfaces (old `CardBrush`) |
| `RaisedSurface` | panel + 8% text | Hover and elevated rows (old `HoverBrush`) |
| `RecessedSurface` | surface toward black | Field and inset fills (old `InsetBrush`) |
| `SelectedSurface` | surface tinted 35% toward accent | Filled selected tab, trace row, active segment (old `SelectedBrush`) |
| `SubtleSeparator` | surface/border mix | Decorative dividers (old `LineBrush`) |
| `CardBorder` | sysop Border | Decorative card and bar edges (old `BorderBrush`); no contrast floor |
| `ControlBorder` | `#707A83` | Edges of anything interactive |
| `MainText` | sysop Text | Primary text (old `TextBrush`) |
| `MutedText` | sysop Muted, raised to 4.5:1 | Secondary text (old `MutedBrush`) |
| `HintText` | muted lifted to 4:1 | Hints (old `GhostBrush`) |
| `AccentTeal` | sysop Accent | Primary button fill (old `AccentBrush`) |
| `OnPrimaryText` | solved for ≥5:1 on accent | Text on accent fills (old `AccentTextBrush`) |
| `Healthy` | sysop Up, raised to 3:1 | Healthy markers (old `UpBrush`); **separate from `AccentTeal`** |
| `WarningAmber` | sysop Warning | Degraded state (old `WarnBrush`) |
| `FaultRed` | sysop Down | Faults (old `DownBrush`) |
| `SelectionIndicator` | seed `#8A98A6`, adjusted | 3 px bar on the selected sidebar row; dimmer than the accent |
| `FocusRing` | seed `#78AEE8`, adjusted | 2 px keyboard focus outline |
| `InfoBlue` | seed `#78AEE8` | Informational state and links |

The old brush keys remain as **aliases** of the tokens, so each colour has one source. Views should migrate to token names gradually; no mass rename is required.

### 3.2 Contrast floors (enforced by tests in every preset)

- `MainText`, `MutedText`: ≥ 4.5:1 on canvas, card and nav.
- `OnPrimaryText` on `AccentTeal`: ≥ 5:1.
- `ControlBorder`: ≥ 3:1 on canvas, card, raised row, and against the field's own recessed fill.
- `FocusRing`: ≥ 3.5:1. `SelectionIndicator`: ≥ 3:1 on `RaisedSurface`, and visibly dimmer than `AccentTeal`.
- `Healthy`: ≥ 3:1 on canvas, card and raised row.
- Every token key resolves in all seven presets, including every key the converters look up.

### 3.3 Colour and shape rules

- Never white text on `AccentTeal`.
- Selected items use a surface plus the `SelectionIndicator` bar, not teal.
- Never colour a whole card by state. Use a small marker, a word and at most a restrained edge.
- **Markers are redundant-coded:** a fault is a **square**; healthy, warning, off and starting are round. Off and **Starting** are neutral hollow rings in the muted shade, never amber. Fault markers are never conveyed by colour alone.
- Failed things use `FaultRed`, never amber. Amber is only for a genuinely degraded state or a qualifier such as safe mode.
- Disabled and unconfigured things look neutral, never failed. A disabled primary button must look disabled.

### 3.4 Fluent variant

`RequestedThemeVariant` follows the preset's page brightness (Paper is light; the other six are dark). Fluent control names (button, field, drop-down, tick, scroll bar, table, colour picker field) are answered from tokens so no control keeps a dark-variant surface on a light page.

### 3.5 Typography, spacing, icons

Reuse existing type styles; no per-view sizes. 12 px is the floor. Monospace only for callsigns, ports, timestamps and frame data. 8-point spacing rhythm; radii about 6–9 px; no heavy shadows. The user text-size setting scales everything. One line-icon family when icons are introduced; icon-only controls need names and tooltips.

---

## 4. Shell

```text
┌──────────────────────────────────────────────────────────────────────────────┐
│ File  Node  Setup  View  Help                             Search  Ctrl+K     │
├────────────────┬─────────────────────────────────────────────────────────────┤
│ ☰ QSPacket     │  PAGE TITLE                         [Primary action]       │
│  Dashboard     │  One-sentence explanation                                  │
│  Console   2   │                                                             │
│  Network       │  Workspace content                                         │
│  TOOLS  ↗      │                                                             │
│  Setup  ↗      │                                                             │
│  About  ↗      │                                                             │
├────────────────┴─────────────────────────────────────────────────────────────┤
│ ● Running   Ports   Sessions   Forwards   summary line         Notices      │
└──────────────────────────────────────────────────────────────────────────────┘
```

Illustrative hierarchy only.

### 4.1 Sidebar

- Header shows **QSPacket** only (no working titles).
- Primary: Dashboard, Console, Network (selected = `SelectedSurface`/raised plus `SelectionIndicator` bar).
- Tools (Mailbox, Forwarding, Statistics, Map, Log), Setup and About open **separate windows**. Each carries `↗` and an accessible name ending "(opens in a window)". **No other entry carries `↗`.** Check each against actual behaviour.
- Re-clicking an entry whose window is open must not create a duplicate and should bring it to the front.
- **Rail mode:** the sidebar collapses to a 56 px rail of letters (D, C, N) with tooltips and accessible names; a `☰` toggle stays in the same place in both shapes. Tools, Setup and About are **not in the rail**; they stay reachable from the Node menu (tools), Setup menu, Help → About and Ctrl+K. Icons for the rail are a Phase 6 decision.
- State persists in the existing `LeftCollapsed` key.

### 4.2 Menus, palette, shortcuts

- Five menus kept: File, Node, Setup, View, Help; all existing commands retained.
- View: **Show/Hide the sidebar** (shows its own next action) and **Console only** (Console workspace plus rail). The old right-panel toggle is removed.
- `LeftWidth`, `RightWidth` and `RightCollapsed` are still read and written back unchanged so `main` loads the same settings file.
- **New shortcuts:** `Ctrl+1/2/3` = Dashboard, Console, Network. Existing shortcuts (Ctrl+K, Ctrl+L, Ctrl+S, Ctrl+Tab, Ctrl+Shift+Tab, Alt+1…9) are unchanged. Digits typed into the command box or any text box must not trigger them.
- Ctrl+K lists every screen, node command and Setup section, and is never the only route to anything.

### 4.3 Status bar

Node state, ports, sessions, forwards, summary line, notices. Identical on every workspace. The node lamp carries the same qualifier as the node card (for example "Safe mode"). Notices currently float as an overlay; moving them into the status bar is Phase 6a (report first).

### 4.4 Window sizing

- Window minimum = design size **1200×780 × text scale** (`MinWindowWidth`/`MinWindowHeight`).
- At or above the minimum, the active workspace is **exactly the window's height** and `RootScroll` must not scroll it.
- Below the floor `RootScroll` may scroll horizontally and vertically as a fallback so a small screen at large text keeps its layout. This is the only permitted horizontal scrolling.
- Below 900 layout units, `ContentMinWidth` (640) lets the Dashboard stack instead of clip. It never lowers the window minimum.

---

## 5. Cross-workspace behaviour

### 5.1 Problem ownership (matches the code)

| Category | Full list lives in | Summarised on |
|---|---|---|
| Port fault | That port's Details (fault chain) | Dashboard Attention |
| Configuration or runtime **warning** | Network → Warnings | Dashboard Attention |
| Runtime **error** / event | Log (activity list) — **not** Network → Warnings | Dashboard Attention, Recent activity |
| Notice | Existing notice system | Status bar Notices |

Do not move runtime errors into the Warnings table. "and N more" links by what is hidden (§6.4).

### 5.2 Updates and announcements

- Relative times: under 60 s `N s ago` (≤ 1 Hz); under 60 min `N min ago` (each minute); otherwise a timestamp.
- Counters, rates and tab counts refresh at most once per second; no animated number changes.
- Activity rows sort on the underlying `DateTime`, never the displayed `HH:mm:ss` text (tested across midnight).
- Timestamps follow the existing convention; add no setting.
- State announcements use **one** always-present status-bar text element (`LiveAnnouncement`), `LiveSetting="Polite"`. It is never collapsed and only its automation Name changes; nothing else in the window sets a live setting. No Assertive.
- Events: node start; port up/down; new incoming session; a new notice, once, as it enters the list. A notice dropped by the four-item limit does not announce. Ticking counters and the node summary never write the element.
- Events that arrive within about 1 s are said as one message; an identical message repeated within a few seconds is dropped. Nothing announces until the first state refresh after launch has settled: ports already up at launch are the baseline, not news.
- **Known limits:** identical consecutive messages may not re-announce. Windows only, and only after a screen reader has visited the window (Avalonia #22908: elements added later are not announced). Linux announces nothing: the FreeDesktop backend has no live-region support, so the Notices item's accessible name and the list are the fallback. No workaround and no new dependency.

### 5.3 Sessions and focus

- **Incoming connections never steal focus and never switch workspace** (tested with focus in the Network search box).
- New output or an incoming session increments the **Console unread count** on the sidebar item and the rail; unread session tabs show a dot; viewing a tab clears its own mark. Accessible names carry the count.
- Operator-initiated connects switch to Console as before.

### 5.4 Persisted state

Dashboard is always the landing page. Within a session: Network tab, sort and column widths, Console scroll and tab, port expansion, sidebar state. Across restarts only what the existing mechanism already saves (`LeftCollapsed` etc.). No new settings key or file.

---

## 6. Dashboard

### 6.1 States (all neutral except real faults)

| State | Condition (existing checks only) | Display |
|---|---|---|
| **Not configured** | No call sign (hard gate in `StartAsync`; `ConfigNotes` id `no-callsign`) | Neutral title, readiness checklist (`NodeReadiness`, built from the `no-callsign` and `no-ports` notes by id), **Run Setup Wizard** + **Open Setup**; **Connect to station disabled** with a reason |
| **Running, no ports** | Call sign set, no ports (`no-ports` warning) | Running card; Attention warning "No ports are configured…" with **Set up a port** → Setup → Ports |
| **Running, safe mode** | `SafeModeMarker` | Node badge and status bar read **"Running · Safe mode"** with an amber marker and the word; Attention row **"Safe mode is on"** (matched by note id `safe-mode`) with **Show warnings**; dismissing the banner hides the banner only |
| **Running** | Normal | Full Dashboard |

A Stopped state does not exist (no stop action; `IsRunning` is false only for milliseconds at launch).

### 6.2 Node overview

Callsign (monospace), alias and locator, status marker plus word, uptime. Three **fixed** metrics: **Ports up**, **Sessions**, **Mail**. They intentionally repeat the status bar from the same source. **Check this node** and **Copy report** remain. One header action: **Connect to station**. **No quick-actions row.**

### 6.3 Radio interfaces and Services

- Ports in **configuration order**, never reordered by status.
- Up to 6 ports: responsive card grid. More than 6: compact single-line rows (same data and actions, see §6.5).
- Card: name, kind, marker plus word (Online, Down, Starting, Disabled, or another truthful existing state), RX/TX, last-frame age, **Details**, **Traffic**, and **Try again only when the port failed**. **Restart** and the sparkline live in **Details**; the restart confirmation is unchanged.
- Action buttons size to their labels (`MinWidth`, auto-sized column); data columns give way first. Labels are the same verbs on cards and rows.
- **Services line** directly under Radio interfaces: lists only gateway services present in configuration — Winlink RMS (RMS alias exists or `WINLINKRMS` on) and Winlink HF/ARDOP (`ARDOPCALL` set or `ARDOPENABLED` on). Neither → no card. States come from what the host already publishes (no new polling): Running = On (filled round); Off/stopped/not running = neutral hollow ring; Starting = neutral; `Failed:`/`Offline:` = square fault marker in `FaultRed`. **Manage** → Setup → Network. A failed service also appears in Attention (one row, sentence shown once, action **Open Setup** → `setup:Network`). Updates ≤ 1 Hz. Do not report "Off (safe mode)" for radio-side services.

### 6.4 Attention

- One combined list: down ports (a matching fault note wins, no duplicates), faults, warnings, failed services, the safe-mode row.
- Order: faults first, then warnings, then feed order/recency. **Cap 3**, then "and N more".
- "and N more" links **by what is hidden**: Warnings if all hidden items are warnings; otherwise the Log.
- One action per item. Text wraps; never trimmed.
- The empty sentence ("No outstanding faults.") is drawn from the same list and appears only when it is empty. Only claim "operational" if the data proves it.

### 6.5 Recent activity

Real events from the existing feed, newest first, bounded, with severity shape plus colour, concise label and detail, and **Open log →**. A quiet empty state; never fabricate events.

### 6.6 Narrow and scaled layouts

Below 900 layout units the node card spans the row and Attention stacks under it. Priority: node overview → Attention → Radio interfaces → Services → Recent activity. No clipped text at 150% scaling.

---

## 7. Console workspace

- Output **scrolls inside its own pane**; session tabs and command entry are **anchored at the bottom** of the workspace (this restores the old `main` behaviour where the page never scrolled).
- All existing capabilities preserved: output, selection and copy, command entry, session tabs, Connect/Disconnect, YAPP send/receive/cancel/progress, pause/resume, Find, history search, assistant bar, session details, shortcuts.
- Scroll pinning: at the bottom, stay pinned; scrolled up, keep position and show **"N new lines ↓"** in the output pane (bottom-right, just above the tabs). Holds across tab switches and returning from other workspaces.
- Navigating away never disposes the console or ends sessions.

---

## 8. Network workspace

- Tabs: **Nodes, Routes, Links, Heard, Users, Warnings, Traffic**, with counts in the labels for Nodes, Routes, Links, Heard, Users and Warnings (zero omitted, refreshed ≤ 1 Hz).
- **Links = stations connected now. Users = callers using the node.** Do not relabel; do not confuse with the User Directory window.
- Reuse existing table view models; consistent toolbar (Find, Sort, Descending, Clear); context actions (Station, Connect, Send mail, Copy row, Export rows) enabled only when valid.
- **Traffic:** every filter, pause, clear, text and pcap export retained. Selected-frame detail sits **beside** the table (340 column) from 1100 layout units and **below** it on narrower windows.

---

## 9. Specialist windows and Setup

Unchanged. Mailbox, Forwarding, Statistics, Map, Log, User Directory, Topology, Applications, About, Setup and the Setup Wizard keep their behaviour. In scope here are only links into them and the `setup:<Section>` deep links.

---

## 10. Interaction rules

1. One primary action per screen.
2. Summary first; detail behind a deliberate action.
3. No hover-only functionality; everything reachable by keyboard with a visible `FocusRing`.
4. Honest statuses: Not configured, Starting, Off, Unknown, Down and Online are distinct; absence of data is neither failure nor success.
5. No fabricated data or activity.
6. Preserve every existing confirmation.
7. Navigation never restarts or recreates the node runtime.
8. Each displayed fact has one authoritative source.
9. Accessible as built: real buttons, names on icon-only controls, contrast per §3.2.

---

## 11. Phase status and remaining work

| Phase | Status | Notes |
|---|---|---|
| 0 — Baseline | **Done** | Captures; `docs/ui-redesign/control-inventory.md` is the single inventory (all rows have a status) |
| 1 — Foundation and shell | **Built** | Tokens in all presets, Fluent variant, sidebar and rail, Ctrl+1/2/3 |
| 2 — Dashboard | **Built** | States, Attention cap, Services line, port cards/rows, narrow reflow |
| 3 — Console | **Built** | Own-pane scroll, unread badges, focus rules, pinning |
| 4 — Network | **Built** | Tabs with counts, full width, traffic detail placement |
| 5 — Navigation completion | **Built** | ↗ marks done. Ctrl+1/2/3 and menu/palette reachability have headless tests (`122c351`); About joined the palette in that commit |
| 6 — Refinement | **Done** | 6a–6f built, 6g keeps the letters, 6h skipped |
| 7 — Validation | **Pending the script** | `phase7-real-node-script.md`, run by the owner on real hardware |

### Phase 6 — done (one commit per item; gate after each)

- **a. Notices:** report how they work now; propose status-bar placement and the banner/Attention duplication (`docs/ui-redesign/phase6-notes.md`) before building.
- **b. Announcements:** report what Avalonia 12.2.1 offers; build only if supported.
- **c. Relative times:** confirm the §5.2 rules and formatter tests at 59 s, 60 s, 59 min, 60 min.
- **d. Long-text pass:** long callsigns, aliases, port names and failure sentences at 150% in Attention, cards, rows and the Services line.
- **e. Move PanelBrush card uses to `PrimarySurface`** (list from the F1b audit).
- **f. Keyboard-only pass** through all three workspaces and every Dashboard dialog; report anything unreachable or without a visible focus ring.
- **g. Rail icons:** decided 12 December 2026 — **keep the letters** (D, C, N), with their tooltips and accessible names. No icon set is added.
- **h. Migrate view brush names to tokens** gradually (optional).

### Phase 7 — validation checklist

**Automated (already or to be added):** build; Core and App suites run **one after the other**; `Category!=Captures`; workspace-routing, unread-count, relative-time, Attention cap/order/overflow, contrast and token tests.

**Manual (real desktops; headless tests cannot prove these):**

> The full step-by-step script, with a Pass/Fail column, is `docs/ui-redesign/phase7-real-node-script.md`.

- Window **brings to front** when its sidebar entry is re-clicked (open it, switch away, click again) — Windows and Linux. Exact steps: `docs/ui-redesign/phase7-list.md`.
- **Mailbox duplicate click** (needs a running BBS). Exact steps: `docs/ui-redesign/phase7-list.md`.
- Real DPI scaling at 125% and 150%; native menus and popup placement.
- **Screen reader on Windows:** NVDA and Narrator. Do the state events speak (node start, a port up/down, an incoming session, a new notice)? Do the ticking counters stay silent? The first reading is silent by design: read the window once, then let a port change. If a reader stays silent, first try a larger element, or opacity 1 with text in the background colour: a 1x1, 0.01-opacity element may be skipped as off-screen by UIA.
- **Notices list by hand, Windows and Linux:** Escape closes it and returns focus to the Notices item; Tab walks the entries; a click outside closes it.
- Keyboard-only pass in all seven presets, especially Paper.
- **Real keyboard on Windows and Linux:** Tab order in the three workspaces, every window and every dialog; a focus ring on every control (buttons, text boxes, drop-downs, tick boxes and radio buttons); the table shows the ring when it holds the keyboard, and the arrow keys move the selected row. Headless checks cover reachability and the ring, not the real desktop.
- Used against a **real running node**, side by side with the current release UI on `main`.
- A settings file saved by this branch loads on `main`, and vice versa.

---

## 12. Build gate, branches and known issues

### 12.1 Gate (every item)

Use SDK 10.0.404 from `global.json` (it lives in `~/.dotnet`):

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet build QSPacket.sln -c Release --nologo
dotnet test tests/QSPacket.Core.Tests/QSPacket.Core.Tests.csproj -c Release --no-build --results-directory TestResults --logger "trx;LogFileName=core.trx"
dotnet test tests/QSPacket.App.Tests/QSPacket.App.Tests.csproj -c Release --no-build --filter "Category!=Captures" --results-directory TestResults --logger "trx;LogFileName=app.trx"
```

A red run is read from its `.trx` before anything else. `TestResults/` is
git-ignored, so the file never enters a commit. A named failure goes into
`known-flakes.md` with its count; a third unnamed Core failure stops the gate
and runs Core ten times with `--blame`.

Run Core and App sequentially, never in parallel. Captures run on demand:

```bash
dotnet test tests/QSPacket.App.Tests -c Release --no-build --filter "Category=Captures"
```

`Shot()` fails on a blank frame (fewer than 24 colours). Every new headless Avalonia test joins `AvaloniaUiCollection` (the exclusive collection). Captures are written to `docs/ui-redesign/captures/`.

### 12.2 Branches

- Work on `ui/visual-appeal`. Do not commit to `ui/control-room-redesign` (frozen at `13b7841`).
- Guided-setup commits (N4–N12, G10) are already on `main`. Setup work never goes on this branch. **Rebase onto `main` before merging.**
- **Do not merge** until the Phase 7 checklist is complete, including use against a real running node.
- `.gitattributes` stays unchanged here (`* -text`). The proposed LF rules (`docs/ui-redesign/gitattributes-proposal.md`) go to `main` as their own change, with the owner's OK.

### 12.3 Known issues (do not fix on this branch unless stated)

- `docs/ui-redesign/known-flakes.md`: `NetRomInp3ExchangeTests.TwoNodes_MeasureEachOtherAndExchangeRifMetrics` (also fails on `main`); `VaraLinkTests` as one flaky class (`AFaultyLengthIsReportedRatherThanDelivered` and `AnInboundSessionRaisesTheFramesItCarries`; 0 failures in 20 isolated runs) and `PortRestartTests.AManualRestartDuringAPendingFaultRestartOpensThePortOnce` (reported, not confirmed); `MainWindowSmokeTests.The_preset_mode_buttons_are_one_choice` (fails only on this branch, once in a few runs; looks like binding timing); a Trace monitor null; a blank-capture frame under load.
- The top notice banner repeats Attention rows (pre-existing notice system; Phase 6a).
- In Night, the healthy dot and a warning dot are both amber-family (palette property); fault vs healthy is still distinct by shape and word.
- No clock abstraction reaches the tab-label publish, so its test starts one hour ahead of now.

---

## 13. Acceptance criteria

- Dashboard opens by default, in the §6 reading order; node state, port state and problems are clear in seconds.
- Every row in `docs/ui-redesign/control-inventory.md` has a status other than pending; manual-check rows are done in Phase 7.
- Navigation never recreates the runtime, closes sessions or clears output.
- Incoming sessions never change focus or workspace.
- Console output scrolls in its own pane; the command box does not move as output arrives.
- No state conveyed by colour alone; faults are square; Starting is neutral.
- No white text on teal; every preset passes the §3.2 contrast tests; Paper is usable (Fluent variant follows brightness).
- No hover-only actions; visible focus ring on every focusable control.
- No fabricated status or activity; Attention never contradicts itself.
- No clipped meaning-carrying text at supported sizes and scales.
- No changed defaults, directives or file formats; no new settings key.
- Build, Core and App suites pass (known flakes documented).

---

## 14. Open decisions for the owner

1. Node Start/Stop: separate change on `main` using the written proposal?
2. `.gitattributes` LF rules: apply on `main`?

Decided already: the rail keeps the letters D, C and N (6g); Notices live in the status bar (6a).
