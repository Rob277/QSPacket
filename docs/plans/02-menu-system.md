# Plan 2 — Menu system and Setup navigation

**Status:** done — M1 to M6 landed on 10 December 2026. **Owner:** Rob. **Last updated:** 11 December 2026.

## Chunk checklist

Checked against the code and the git log on 11 December 2026.

| Chunk | What | Status | Where it is | Not verified |
|---|---|---|---|---|
| M1 | Keep the menus honest with a test | **done** | `c99375a`; `MenuLayoutTests` holds the letter, Setup path and ellipsis rules; the Node C and File R clashes are fixed | — |
| M2 | Setup's sections as a list, not a tab strip | **done** | `99fc625`; section list beside the content, `ShowSection` drives it, `SetupSearchTests` reads the list | Checked by a rendered capture at 680x520, not by a person at 125% scaling |
| M3a | Name every catalogued control | **done** | `73ff48c`; `Set_<DIRECTIVE>` names, a test fails if one goes missing. Strengthened on 11 December: the test now counts the rows with no control name and allows only the two `action` rows, so a new row cannot pass in silence | — |
| M3b | Reveal a search result | **done** | `73ff48c`; section, Advanced, scroll, focus and a three-second flash | Scroll and focus not testable without a screen; the Advanced rule has a headless test |
| M4a | Prove every setting has a menu path | **done** | `970dc64`; test walks the parser's handler tables, allow-list with a reason per line | — |
| M4b | Modems from a blank configuration, UI only | **done as a table** | `970dc64`; the checklist below is filled in, ownership lines added under each port kind | No row was run on hardware: no TNC, radio audio, VARA modem or `ardopcf` on this machine. Every row is marked **not run** |
| M5 | The command palette covers the same ground as the menus | **done** | `b0d3d53`; every Setup section in the palette, Help starts with "Search commands (Ctrl+K)" | — |
| M6 | Setup workflows that replace data should say so | **done** | `de3de11`; Replace / Add choice, counts in the confirmation, README updated | — |

Two follow-up commits, `87d36bc` and `1a0f59c`, simplified the reveal code and fixed the Ports and Beacons pages drawing over the footer.

**Goal (the user's words):** make the menu system better, with more function and
more intuitiveness, and let the whole program — modems included — be configured
from the menus without editing a file.

**Already done** (do not redo): the five task menus (File / Node / Setup / View /
Help); Setup section deep links (`OpenSetupSectionCommand` → `"setup:<section>"` →
`SetupMenuWindow.ShowSection`); View entries renamed to plain nouns; most duplicate
menu letters fixed; `STATSRETENTION` and the five NET/ROM tuning values moved into
Setup and into search.

**The last clash, now fixed:** in the Node menu, `_Connect to a station…` and
`Clear _Console` both took **C**. M1 changed Clear to `Clear Conso_le` (L) and added
the test that stops a repeat.

**Where this sits:** an independent track from `PLAN.md`. Chunk 47 there is the
release; this plan does not renumber it, and only M4 changes `README.md`'s claim about
what can be configured in the program.

**Gate:** same as plan 1. A menu chunk that changes a label, a path or a section
name must also update `README.md` in the same chunk.

---

## M1 — Keep the menus honest with a test

**Why first.** The menus were reorganised by hand. Nothing stops the next change
from adding a second "S" or a page with no way in. The Setup search already has this
kind of test (`SetupSearchTests.Every_setup_tab_is_in_the_catalogue`, which reads the
window's own XAML); the menus have none.

**Steps**
0. Fix the known clash first: give `Clear _Console` a different letter (for example
   `Clear Conso_le`, which takes L). Then the test below starts green.
1. Add `MenuLayoutTests` that reads `MainWindow.axaml` and, for each top-level menu,
   collects the `Header` values.
2. Assert: every item's first `_` letter is unique within its menu. Skip items whose
   header is a binding, and assert the count of skipped items so a new binding does
   not slip past silently.
3. Assert: every Setup tab header appears as the `CommandParameter` of at least one
   `OpenSetupSectionCommand` entry. This is the rule "every setting has a menu path",
   made checkable.
4. Assert: no `Header` ends with "…" unless it opens a dialog rather than a window.
   Keep a short allow-list in the test, with a comment saying why each is there.

**Done when:** the test fails if a menu letter is duplicated or a Setup section loses
its menu entry.

**Risk:** the test parses XAML text, like the existing tab test. That is acceptable
here because the window is one file and the parse is shallow. Do not turn it into a
UI automation test.

---

## M2 — Setup's sections as a list, not a tab strip

**Why.** Eight tabs, plus an Advanced toggle that lengthens every one of them. A
vertical list scales, shows all sections at once, and gives the search results
somewhere to land.

**Steps**
1. Replace the `TabControl` in `SetupMenuWindow.axaml` with a two-column grid: a
   `ListBox` of section names on the left, a content host on the right. Keep the
   section names exactly as they are: Station, Start, Ports, Beacons, Network,
   Callsigns, Models, Theme.
2. Keep `ShowSection(string)` (`SetupMenuWindow.axaml.cs`) as the single entry point;
   it now selects a list item instead of a tab. The `"identity" → "Station"` alias
   stays.
3. Update `SetupSearchTests.TabHeaders()` to read the section list instead of
   `<TabItem Header=`. The test's intent does not change.
4. Check the window at its minimum size with Advanced on, and at 125% scaling.

**Done when:** every existing deep link and every search result still lands on the
right section, and the test suite is green with the new helper.

**Do before M3**, because M3 needs stable section containers.

---

## M3 — A search result must open the field, not the page

**The defect.** `SettingHit` carries `(Label, Directive, Tab)`. Selecting a result
selects the tab and clears the search (`SetupMenuWindow.axaml.cs:OnSearchResultSelected`).
If the field is hidden behind Advanced, the result points at nothing on screen.

**Two sessions.** M3a is mechanical and touches about 90 catalogue entries; M3b is the
navigation behaviour. Split them so a failed reveal does not block the naming work.

### M3a — Name every catalogued control

1. Add a control name to every catalogued field: `x:Name="Set_TELNETPORT"` and so on.
   Derive the name from the directive, so the search entry and the control cannot
   drift apart.
2. Give `SettingHit` the control name it needs. A missing control must fail a test,
   not silently do nothing: assert that every catalogue entry finds its named control
   in the XAML.
3. Turn on Advanced from the view model when a result needs it: mark advanced blocks
   with a class or an attached property, and read that from the control's ancestors.
   Do this before scrolling, so the control exists.

**Done when:** every catalogue entry resolves to a control, and the test says so.

### M3b — Reveal it

1. On selection: bring the section forward, scroll the control into view, and focus it.
2. Add a short highlight: a temporary border colour that clears after a few seconds.
   Do not animate the layout.
3. Test the reveal rule in the view model. Scroll and focus cannot be tested without
   a screen; say so in the chunk rather than writing a UI test.

**Done when:** typing `PTT` and picking "PTT method" puts the cursor in the PTT box
with Advanced on, from Basic mode.

---

## M4 — Prove that every setting has a menu path, and that every modem works end to end

**Why.** The requirement is "the entire program configurable from the menu system,
including modems". Two gaps were found by hand (`STATSRETENTION`, NET/ROM tuning) and
fixed. Hand audits miss the third one. Modem coverage has never been audited at all.

**Two sessions.** M4a is the global-settings audit. M4b is the modem and port checklist.

### M4a — A map, then an audit

A property name and a directive name are not the same string: `NetRomObsInit` is
written by `OBSINIT`. Matching them by name would fail for most settings, so build the
map from the parser's own tables rather than guessing.

1. Enumerate the handler tables in `src/QSPacket.Core/Config/` — `StationGlobals()`,
   `LinksGlobals()`, `NetworkGlobals()`, `MailGlobals()`, `ServicesGlobals()` and the
   rest merged into `ConfigParser.GlobalHandlers`, plus `PortHandlers` in
   `ConfigParser.PortCore.cs`. Each table already pairs a directive string with the
   property it sets, which is the map, with no second list to keep in step.
2. Write a test that walks that map and fails for any directive that appears in no
   `SettingHit.Directive`, no application settings page and no window. Keep an
   explicit allow-list for directives that are handled but deliberately hidden, with a
   reason per line.
3. Work through the failures. Each one is either:
   a. a setting with a UI control but no search entry — add the entry; or
   b. a setting with no control — add one, in the section the audit names; or
   c. a directive that is compatibility-only — add it to the allow-list with a reason
      (the reserved `RMSACCESSKEY` is the known example).
4. Do `ForwardPeerConfig` the same way, using the Forwarding window as its menu path.
5. Update `README.md` if any new control changes what a sysop can do.

**Done when:** the test passes with a short, justified allow-list.

### M4b — Modems from a blank configuration, using only the UI

**Why separate.** A setting can be present in the UI and still not add up to a working
port. The modem half of the requirement is a workflow question, not a field count.

1. Write the checklist as a table in this file, one row per port kind: serial KISS,
   TCP KISS, soundcard Dire Wolf, VARA (Mercury / Data2G), AXUDP, internal loopback,
   ARDOP (internal and external).
2. For each row, start from an empty configuration and reach a saved, testable port
   with the UI only. Record every place a file edit was needed, if any.
3. For each modem, write one line saying what QSPacket manages and what the other
   program manages: Dire Wolf is generated by `DireWolfProcess.GenerateConfig()` for a
   subset and keeps the rest as preserved raw lines; VARA and `ardopcf` own their own
   audio, PTT and frequency. Put that line in the UI next to the port type, not only in
   the README.
4. Fix what the checklist finds, smallest first. A missing field is a `PortEditRow`
   property plus a control; a mis-explained ownership boundary is text only.
5. Keep the round-trip rule from plan 1: anything added to the editor must survive a
   save, and a line the editor does not model must be preserved.

**Done when:** each row of the table is reproducible from a blank configuration with
no file edit, and says who owns the radio settings.

**This is the chunk that closes the user's original requirement.** Do it after M2 and
M3, so new controls land in the final layout and are searchable from the start.

#### Checklist

Filled in December 2026. The machine used for this work has no radio, no sound card
input from a radio, no VARA/Mercury/Data2G and no `ardopcf`, so every row that needs a
modem or a radio is marked **not run**. A row marked *ready* has all the fields the
parser needs and needs no file edit; *ready* is not the same as tested on the air.

| Port kind | What the sysop does in the UI | Saved and testable | File edit needed | Who owns the radio settings |
|---|---|---|---|---|
| Serial KISS | Ports → Add → Kind **Serial** → COM port, speed; Type ASYNC | ready; **not run** (no TNC) | none | The TNC: audio, PTT, frequency |
| TCP KISS | Kind **Tcp** → IP address and TCP port of the modem program | ready; **not run** (no modem program) | none | The modem program |
| Soundcard Dire Wolf | Kind **SoundCard** → audio device, modem speed, PTT; QSPacket starts Dire Wolf and writes its configuration | ready; **not run** (no radio audio) | none | Dire Wolf owns audio and PTT; the radio's dial sets the frequency |
| VARA (Mercury / Data2G) | Kind **VARA** → host, control port, data port, call, role; marked HF | ready; **not run** (no modem program) | none | Mercury or Data2G |
| AXUDP | Kind **Axudp** → peer IP and UDP port; both ends must name the other | ready; **not run** (no peer) | none | QSPacket, both ends |
| Internal loopback | Kind **Internal**; no connection fields; Type INTERNAL | ready; **not run** (needs a running node to talk to) | none | QSPacket, no hardware |
| ARDOP internal | Not a Ports kind: Network → Winlink HF → modem **INTERNAL**, capture and playback device, PTT, locator | ready; **not run** (no radio audio) | none | QSPacket's own modem owns audio and PTT |
| ARDOP external | Network → Winlink HF → modem **EXTERNAL**, host, command port, data port, call, locator | ready; **not run** (no `ardopcf`) | none | `ardopcf` owns audio, PTT and frequency |

What the checklist found:

- **NODESINTERVAL had no control.** The parser read it and the node used it, but no
  window offered it. Fixed in M4a: an advanced field on the Network page, in the
  NET/ROM block, searchable as "NODES broadcast interval".
- **Ownership was explained only in prose in a few places.** Fixed in M4b: a line under
  the port kind says what QSPacket does and what the other program does, for all six
  kinds.
- **ARDOP is not a port kind.** It is a Winlink transport on the Network page, and the
  table says so instead of implying a Ports entry exists. No change needed.
- No row needed a hand edit of the configuration file.

---

## M5 — The command palette should cover the same ground as the menus

**Steps**
1. Compare `CommandPalette` entries (`src/QSPacket.Core/Shell/CommandPalette.cs`)
   with the menu entries. Add the Setup sections, using the same
   `"setup:<section>"` route the menu uses.
2. Keep the existing ranking test green: `PaletteItems[0].Title == "PORTS"` when the
   filter narrows to ports. Add Setup entries in a way that does not outrank exact
   title matches.
3. Advertise the palette: add "Search commands (Ctrl+K)" as the first line of the
   Help menu and as the palette's own empty-state text. Do not add a permanent search
   box to the title bar in this chunk.
4. Test: a Setup section is offered by the palette and opens the same window section.

**Done when:** a sysop who never opens a menu can reach every Setup section through
the palette, and can find the palette from the UI.

---

## M6 — Setup workflows that replace data should say so

**Steps**
1. "Starting points" currently replaces the port and application lists after a
   confirmation. Change the choice to explicit: **Replace everything** or **Add to
   what I have**. Keep one confirmation, not two.
2. Doing M6 after plan 1's B6 means import and preset both go through Apply, so
   "Replace" and the undo path are the same for both.
3. Show the result as a preview count: "Adds 2 ports and 1 application."

**Done when:** no action in Setup can replace configured data without the sysop
reading which action it is.

---

## Order

M1 → M2 → M3a → M3b → M4a → M4b → M5 → M6.

M1 is independent and can be done first as a warm-up. M4 is the long one: two
sessions, and the allow-list review is its own commit. M4b is the only chunk that
needs a machine with the modems installed; if that is not available, do the table and
the ownership text, and mark the rows that could not be run.

## Outstanding issues and bugs

1. **No modem row was run on hardware (high for a release claim).** All eight rows in
   the M4b table are *ready* and *not run*: the build machine has no TNC, no radio
   audio, no Mercury or Data2G and no `ardopcf`. Until a test sysop runs one, the claim
   "every modem works end to end" is unproven. This is the first thing to put in front
   of a tester.
2. **The search reveal has no test for scroll and focus (medium).** A change to the
   `SetupMenuWindow` XAML can stop the scroll or the focus while every test stays
   green. The Advanced rule and the control names are tested; the two visual steps are
   not. A headless check cannot see them, so they need a person or a rendered capture
   after any change to that window.
3. **The section list at 125% scaling was not looked at (low).** M2 was checked on a
   rendered capture at 680x520 with Advanced on and off, not on a screen at 125%.
4. **One test failed once and has not failed since (low).**
   `The_preset_mode_buttons_are_one_choice` failed in one full run, then passed in the
   next and in three focused runs on 11 December 2026. It lives in
   `MainWindowSmokeTests` and builds the real main window (`RunUi`), so a full run can
   differ from a focused one. The likely cause of that one failure is a stale build.
   If it fails again in CI, treat it as a real fault and find the shared state.
5. **`MenuLayoutTests` reads XAML text (by design).** A menu built in code, or an item
   inside a data template, is outside the test. Keep new menus in the window file.

## What this plan does not do

- It does not merge Mailbox, Forwarding, Topology and the rest into one window.
  That is a layout question, and it is in plan 3.
- It does not add new settings. It only proves each one is reachable.
