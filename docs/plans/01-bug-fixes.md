# Plan 1 — Bug fixes

**Status:** done — B1 to B7 closed on 10 December 2026 (B4 measured as not a defect). **Owner:** Rob. **Last updated:** 11 December 2026.

## Chunk checklist

Checked against the code and the git log on 11 December 2026.

| Chunk | What | Status | Where it is | Not verified |
|---|---|---|---|---|
| B1 | A lamp must not say "fault" when the answer is "off" | **done** | `89cc7a8`; `StateBrushConverter` in `Converters.cs`, `LampState` on port, session, application and HF rows; one test per state | No colour-blind check on a screen |
| B2 | The Warnings tile is orange while it reads 0 | **done** | `89cc7a8`; `NodeStateViewModel.WarningCountBrush`, bound in `MainWindow.axaml:1033` | — |
| B3 | Counts and empty text shown for applications that are off | **done** | `89cc7a8`; `NodeIdleText` in `NodeStateViewModel`, users line hidden when off | — |
| B4 | The main window table header runs past the panel | **closed, not a defect** | `89cc7a8`; measured at the minimum window width with the Heard table open, no overflow | Not reproduced, so nothing was changed |
| B5 | Removing an application has no confirmation | **done** | `89cc7a8`; `ApplicationsViewModel.ConfirmAsync`, wired in `ApplicationsWindow.axaml.cs`; agree, refuse and no-seam tests | — |
| B6 | Port import writes the file behind the window's back | **done** | `89cc7a8`; `SetupMenuViewModel.ImportPortBlock` stages into the working copy, Apply writes it | — |
| B7 | Setup has no unsaved-changes state | **done** | `89cc7a8`; `IsDirty` from serialised text, dirty mark, Cancel and window close ask | — |

One extra commit, `d7c5b71`, fixed two lamps that still read wrong on a rendered window. No chunk is open.

**Where this sits:** these are defects, not preferences. Each one either shows a
wrong state, loses a value, or lets a destructive action happen without a warning.
Do this plan first: it is the smallest of the three, and plans 2 and 3 will touch
the same files.

**Already fixed in the working tree** (do not redo): port settings lost on save;
Setup closing after a failed save; Kill without confirmation; Applications save
error in grey; `Watermark` (obsolete) replaced by `PlaceholderText`; window titles;
Sysop password masked; `STATSRETENTION` and NET/ROM tuning missing from Setup; most
duplicate menu letters — **one clash remains in the Node menu and is fixed first in
plan 2, M1**.

**Where this sits:** an independent track from `PLAN.md`. Chunk 47 there is the
release; nothing in this plan blocks it, and this plan does not renumber it.

**Gate for every chunk:**

```bash
dotnet build QSPacket.sln -c Release --nologo
dotnet test tests/QSPacket.Core.Tests/QSPacket.Core.Tests.csproj -c Release --no-build
dotnet test tests/QSPacket.App.Tests/QSPacket.App.Tests.csproj -c Release --no-build
```

One chunk = one session = one commit. Do not start a chunk before the one above it
unless it says it is independent.

---

## B1 — A lamp must not say "fault" when the answer is "off"

**The defect.** `BoolToStateBrushConverter` (`src/QSPacket.App/Converters/Converters.cs:33`)
maps `false` to `DownBrush`, which is red `#D16B6B`. Four bindings use it:

| Line | Binding | What it is |
|---|---|---|
| `MainWindow.axaml:371` | `IsRunning` | node status lamp |
| `MainWindow.axaml:417` | `IsActive` | one port row |
| `MainWindow.axaml:543` | `IsLive` | one application card |
| `MainWindow.axaml:575` | `HfIsLive` | the Winlink HF bearer |

So every application that is switched off — RMS, Winlink HF, chat — shows a red
lamp. Red then means two different things, and the one colour reserved for faults
stops carrying information.

The **session tabs are a fifth path** and are not covered by this converter: they use
`TerminalStateWords.BrushKey` through `PaletteBrushConverter` (`MainWindow.axaml:848`,
`TerminalTabViewModel.cs:164`). Check that path too, or half the lamps stay wrong.

**The reason it needs a design step.** Some `false` values are faults: a port that
was configured and then died. Others are choices: an application the sysop never
turned on. A single boolean cannot tell them apart, so the fix starts in the model.

**Steps**
1. Inventory all five paths (the four in the table plus the session tab brush key).
   For each, write down what the underlying model property means and whether a fault
   state exists. Record the list in the chunk commit message.
2. Add an explicit three-state value where the state is produced (port row, session
   tab, app row, HF bearer): `Off`, `Up`, `Fault`. Keep it next to the existing bool
   so nothing has to be re-bound before the next step.
3. Add `StateBrushConverter` mapping `Off → MutedBrush`, `Up → UpBrush`,
   `Fault → DownBrush`. Leave the old converter for any binding that truly has only
   "up or fault"; delete it when nothing uses it.
4. Re-bind the four lamps, and give the session tab's state words the same three
   meanings. Keep the ring/filled shape cue that already exists
   (`MainWindow.axaml:368-372, 540-548`), because it is the colour-blind channel.
5. Test: one test per state, asserting the brush name the converter returns. A test
   that only checks "not red" is not enough.

**Done when:** no lamp is red because something is switched off, and a configured
port that has failed is still red.

**Risk:** the model may not know why a port is down. If so, do not invent it in the
converter. Add the reason to the port state where the runtime already knows it, and
leave the lamp grey until then.

---

## B2 — The Warnings tile is orange while it reads 0

**The defect.** `MainWindow.axaml:1037` sets `Foreground="{DynamicResource WarnBrush}"`
on the warning count unconditionally, unlike every other tile.

**Steps**
1. Add `HasWarnings => WarningCount > 0` to the state view model.
2. Bind the foreground through a converter, or add a `WarningCountBrush` property
   that returns `TextBrush` at zero and `WarnBrush` above it.
3. Test both values.

**Done when:** a quiet node shows an ordinary-coloured 0, and an amber count means
there is something to read.

**Independent** of B1.

---

## B3 — Counts and empty text are shown for applications that are off

**The defect.** An application that is switched off still prints a users count
("0 users") in its card, and the literal `nothing yet` (`NodeStateViewModel.cs:844`)
repeats in six tiles. A new sysop reads six separate problems where there is one
quiet node.

**Steps**
1. In the application card template (`MainWindow.axaml:521-560`), hide the users line
   when the application is off, and say "off" once instead. Keep the card, so the
   slot is still visible.
2. Collect the six empty strings into one line per table, and show one node-level
   line when every table is empty: "Node idle: waiting for the first station heard."
   Do not remove the per-table empty text; make it the only thing shown in that table.
3. Test the view-model text, not the XAML.

**Done when:** an idle node reads as idle, not as six failures.

**Depends on B1**: hiding the users line for an application that is *off* needs the
off/live distinction B1 adds. Do B1 first.

---

## B4 — The main window table header runs past the panel

**Reported, not yet reproduced.** The Call/Alias/Qual/Rts header is said to spill
past the right edge of the right column.

**Steps**
1. Reproduce first. Set the window to its minimum width, open the Heard table, and
   measure. If it does not reproduce, close the chunk as "not a defect" and say so.
2. If it does: the header and the rows must share one column definition set. Find
   whether the `DataGrid` is inside a `ScrollViewer` with horizontal scrolling
   disabled, or whether a fixed column width exceeds the panel. Fix the shared width,
   not the header alone.
3. Add a note in the chunk about which window width and table showed it.

**Done when:** the header lines up with its columns at the minimum window width.

---

## B5 — Removing an application has no confirmation

**The defect.** `ApplicationsWindow.axaml` has "Remove" next to "Add application…"
and removes the tab at once. It only applies to a hand-added application
(`CanRemoveSelected`), but the settings on that tab go with it.

**Note:** Applications has **no** confirm seam today. Only Setup, the mailbox, the
licence settings and the model settings have one.

**Steps**
1. Add `Func<ConfirmRequest, Task<bool>>? ConfirmAsync` to `ApplicationsViewModel`,
   mirroring `BbsWindowViewModel.ConfirmAsync`.
2. Wire it in `ApplicationsWindow.axaml.cs` through `ConfirmDialog.ShowAsync`, the way
   `SetupMenuWindow.axaml.cs:218` does.
3. Refuse the removal when no seam is wired, and say so in the status line.
4. Test: agree removes, refuse keeps the tab, no seam keeps the tab.

**Done when:** no application can be removed by one click.

**Independent** of B4.

---

## B6 — Port import writes the file behind the window's back

**The defect.** `SetupMenuViewModel.ImportPortBlockAsync` backs up and writes
`qspacket.cfg` directly, reloads the node, and rebuilds the port rows. Every other
field in the window edits a draft that is written on Apply. So an import can save
edits the sysop has not applied, and it says so in its own message.

**Steps**
1. Parse the block with `PortBlock` and stage the resulting port in the working copy,
   replacing the matching port number.
2. Let the normal Apply path write it. Remove the direct write and the reload.
3. Keep the backup: Apply already copies the file before saving.
4. Update the message: "Port 3 is on screen. Press Apply to save it."
5. Test: import, then Cancel, leaves the file byte-identical. Import, then Apply,
   writes the new block and keeps the rest of the file.

**Done when:** import behaves like every other edit in the window.

**Do after B1** if both touch the port editor, because B1 changes the port row model.

---

## B7 — Setup has no unsaved-changes state

**The defect.** Apply is enabled when nothing has changed, and closing the window
with edits discards them silently. The OK path is fixed (it no longer closes after a
failed save), but the "you have unsaved edits" half is still missing.

**Steps**
1. Keep a snapshot of the working copy taken when the window opens and after each
   successful save.
2. Add `IsDirty`: compare serialised configuration text (`ConfigParser.Serialize`),
   not the fields one by one.
3. Grey out Apply and OK's save path while clean. Mark changed **sections** with a
   dot — plan 2, M2 replaces the tab strip with a section list, so do not write
   "tab" into the code or the test.
4. On Cancel, if dirty, ask through the confirm seam. Do not add a new dialog type.
5. Cover the window-chrome close as well as Cancel. `SetupMenuWindow.axaml.cs` has no
   `OnClosing` handler today, so the title-bar X is the silent-loss path.
6. Test: typing one character sets dirty; Cancel with dirty asks; a saved change
   clears dirty.

**Done when:** a sysop cannot lose edits without being asked.

**Do last in this plan**, because B6 changes what counts as "a change".

---

## Outstanding issues and bugs

None of these blocks a release. Each is a thing the plan could not close.

1. **B4 is unconfirmed, not disproved (low).** The header overflow was measured at the
   minimum window width and did not appear. The original report stays open as
   unconfirmed. If a sysop sees it, ask for the window width, the screen scaling, the
   table name, and a screenshot; then reopen B4 with those facts.
2. **The lamp shape cue was never seen by a person (low).** The ring for down and the
   filled dot for up are in the view and were checked in a headless render, but no
   colour-blind user has read the window. Ask for that in the first test report.
3. **`IsDirty` compares serialised text (by design).** A change that writes the same
   text back, such as a comment the editor does not keep, does not count as a change.
   This is intended, and it is the reason the check is cheap. No action.

## Order

B1 → B2 → B3 → B4 → B5 → B6 → B7.

B2, B3 and B5 are independent and can be done in any order. B1 first, because its
model change touches the same view models B3 and B6 will use.
