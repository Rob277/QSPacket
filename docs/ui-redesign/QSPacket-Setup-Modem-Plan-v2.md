# QSPacket — Guided Setup and Modem Configuration Plan (v2)

**Companion to:** `QSPacket-Unified-Redesign-v2.md`  
**Supersedes:** `QSPacket-Setup-Modem-Plan.md` (v1)  
**Status:** Separate project. **Never implemented on the redesign branch.** Starts from `main` after the redesign merges, on its own branch (`ui/guided-setup`).

---

## 0. What has changed since v1

Verified against the code:

- **Guided-setup work already exists on `main`:** commits N4–N12 and G10 (Paper light theme, wizard Radio page, port timing help, TXDELAY rules). This plan continues that work; it does not restart it. The earlier rule "Setup starts only after the redesign merges" was already overtaken; the rule that remains is **"Setup work never goes on the redesign branch."**
- **Named classes exist:** `NodeBackup`, `PortDiagnostics`, `RmsSelfTest`, `DireWolfLocator`, `SetupWizardViewModel`, `DashboardFeed`, `Dashboard.Faults`, `Dashboard.DownPorts`. Direwolf, VARA, ARDOP and serial KISS exist in `Core/Ports`. Offer only modem types the engine supports.
- **Backup already exists:** `NodeBackup` and timed config copies (ten kept). The task is to **extend** it, not design it.
- **Most test tooling already exists:** Setup has open-port, KISS-without-RF, audio-device and CMSTEST buttons, with PTT behind a confirmation. The task is to **surface existing checks inline**, not rebuild them.
- **ARDOP/HF gateway** is a **service** (`HfGatewayHost`), configured by `ARDOPENABLED`, `ARDOPCALL`, `ARDOPMODEM`, `ARDOPHOST`, two ARDOP ports and audio devices. It has no port number.

### Rules

- Verify before building; if a named class or behaviour differs, stop and report.
- Configuration format, directives, **defaults** and compatibility rules do not change.
- Existing validation decides what is valid; the GUI surfaces it.
- Existing apply/restart semantics and confirmations are preserved.
- No transmission without explicit operator action (§5).
- The visual system, contrast floors, marker rules and accessibility rules of the redesign spec apply (tokens, not literals).
- One commit per item; gate after each (see the redesign spec §12).

---

## 1. Phase 0 — Directive coverage inventory

Create `docs/setup/directive-coverage.md` listing every directive:

| Directive | Section | Editable in GUI today? | Planned location | Essential / Advanced | Status |
|---|---|---|---|---|---|

"No hand-editing of config files" is achieved only when every row is editable in the GUI. This table is the acceptance check. Start from what N4–N12/G10 already cover.

---

## 2. Ports and modems

- **Recipes:** intent-based presets that pre-fill existing settings with **existing defaults**. Include only what the engine supports (e.g. Direwolf soundcard modem, KISS over serial, KISS over TCP, VARA, ARDOP, AXUDP/IP link). The operator reviews every value before saving.
- **Essential vs Advanced:** essential = name, modem type, device, band/frequency label, callsign/SSID, enabled. Advanced = TXDelay, Persistence, SlotTime, MaxFrame, PacLen, PTT and raw modem flags. Advanced values that differ from defaults stay summarised so nothing is hidden silently. Reuse the existing TXDELAY rules and timing help from `main`.
- **Discovery:** serial ports, audio devices and modem executables via `DireWolfLocator` and existing helpers, with manual entry as a fallback. Discovery is read-only and never disturbs a running port.

---

## 3. Callsigns and SSIDs

- Read-only **SSID map** (`-0` to `-15`) derived from the current configuration.
- Flag collisions **only where existing validation treats them as collisions**. Some shared SSIDs are legitimate.
- **Suggest free SSID** fills a proposal in the field; it never saves.

---

## 4. Checks before you save

Surface the **existing** checks inline next to the fields they concern, with plain-English results, a likely cause and a next step (reuse `PortDiagnostics`, the open-port, KISS-without-RF and audio-device checks):

- Modem executable found and runnable.
- Serial port exists and can be opened (only when not in use by a running port).
- TCP host:port reachable.
- Audio device present.

These are receive-only and safe.

---

## 5. Transmitting tests (gated)

Anything that keys the transmitter (test beacons, CMSTEST, RMS self-test, PTT checks):

- Use the existing confirmation, and extend it to state **what will be transmitted, on which port and device, and the identifying callsign**.
- Run only against a **saved and applied** port configuration, never unsaved editor values.
- Follow existing rules for whether a port in use may be tested; if none exist, refuse while the port is running and say why.
- Never run automatically, on save or as part of a wizard step without the confirmation.
- If no existing routine exists for a modem type, do not invent one; omit the button.

---

## 6. Guidance, defaults, safe apply

- **Glossary tooltips** for AX.25, FX.25, IL2P, KISS, TXDelay, Persistence, SlotTime, INP3, B2F, YAPP.
- **Reset to default** uses the **existing** default for that directive. No new "recommended" values.
- **Unsaved-change badge** per Setup section. Before applying, list which ports or services will restart **derived from existing apply logic**; if it cannot say precisely, say "Some ports or services may restart".
- **Backup and restore:** extend `NodeBackup`. Snapshot before each applied change, offer **Restore previous configuration** with a confirmation, show where backups are stored, keep the existing retention (ten). Restore must return the exact previous configuration.

---

## 7. Phases

Run the gate after every phase.

| Phase | Deliverables | Complete when |
|---|---|---|
| 0 | Directive coverage inventory; reconcile with N4–N12/G10 | Inventory complete; mismatches reported |
| 1 | Essential/Advanced port editor; discovery dropdowns | Every port directive editable |
| 2 | Recipes (supported modems only) | A new port of each supported type can be created from a recipe |
| 3 | Inline receive-only checks | Checks run without disturbing running ports |
| 4 | SSID map, collision display, Suggest free SSID | Map matches config; collisions match existing validation |
| 5 | Glossary, Reset to default, unsaved badges, restart preview | Defaults unchanged; restart list matches apply logic |
| 6 | Extend `NodeBackup`: pre-apply snapshot and restore | Restore returns the exact previous configuration |
| 7 | Gated transmitting tests (only where routines exist) | Confirmation always shown; never transmits from unsaved config |
| 8 | Validation on real hardware with a fresh install | A new sysop reaches a running node with no file edits; every coverage row resolved |

---

## 8. Acceptance criteria

- Every directive in the coverage inventory is editable in the GUI.
- Files written by the GUI are format-compatible with hand-written ones and load in the current release.
- No default value changed; no new settings file or key beyond existing config.
- Nothing transmits without an explicit confirmation naming port, device and callsign; no transmit test uses unsaved values.
- Collision and readiness rules match existing validation.
- Build and both test suites pass.
