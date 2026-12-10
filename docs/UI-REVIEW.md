# QSPacket UI review: what is fixed, what is open

**Scope:** the Avalonia windows in `src/QSPacket.App` and `README.md`. Built from my
own reading of the source and from four outside reviews (Gemini, GPT, Nemotron and
UX Pilot). Each claim below was checked against the code before it was listed.

**Status:** work in the working tree, not yet committed. The app was built and its
tests were run, but the windows were **not** opened on screen. Items marked
"not verified" were reported by a review and not yet checked in the source.

**Next steps live in [plans](plans/README.md):** [bug fixes](plans/01-bug-fixes.md),
[menu system](plans/02-menu-system.md) and [general UI](plans/03-ui-gui.md).

---

## 1. Fixed

| Item | What changed |
|---|---|
| Menu split | File holds only files and Exit. Node holds what you do to the running node. Setup holds every setting, each entry opening Setup on its own tab. View holds the read-only windows and the layout. Help holds About. |
| View names | "Show the …" entries are now plain nouns with no trailing ellipsis: Mailbox, Log, Forwarding queue, Topology (NET/ROM), Map, Statistics, User directory. |
| Menu letters | Duplicate shortcut letters removed (File Reload/Restore, Node Connect/Clear Console, Setup Station/services and Ports/Starting points). |
| Window titles | All follow `QSPacket — <Name>`. The wizard is `QSPacket — First-time Setup`, so it no longer has the same title as Setup. `Users` is now `QSPacket — User directory`. |
| Sysop password | Masked in Setup and in the wizard, with a "Show" checkbox to reveal it. |
| Save error colour | The Applications window shows a failed save in the same warning colour Setup uses, not in grey hint text. |
| Kill (mail) | Asks first through the existing confirm dialog. Refuses to kill when the window cannot ask. |
| Port settings lost on save | Setup rebuilt each port from the editor's fields only, so `MAXFRAME`, `TXTAIL`, `FULLDUP` and hand-written port directives were dropped by any save. All four are now carried through, and the three values are editable under Setup → Ports → Advanced. |
| OK closed after a failed save | Setup's OK closed the window whether or not the file was written, or the save was cancelled. It now closes only after a save that happened. |
| NET/ROM tuning | `OBSINIT`, `OBSMIN`, `MINQUAL`, `MAXNODES` and `NODESPACLEN` were file-only. They are now in Setup → Network → Advanced, with a warning if `OBSMIN` is above `OBSINIT`, and all are in the settings search. |
| Statistics retention | `STATSRETENTION` was file-only. It is now in Setup → Network → Advanced and in the settings search. |
| Placeholder text | Every text box now uses `PlaceholderText`. `Watermark` was obsolete in Avalonia and produced a build warning in each window that used it. |
| Statistics headers | `OUT` and `IN` are `Out` and `In`, like the other columns. |

Two claims from the outside reviews were **wrong** and needed no work:

- The port presets and the per-user Block already asked before acting. Only Kill did not.
- The README screenshot caption date (9 December 2026) matches the capture, and the
  README's Qwen2.5 recommendation sits beside Qwen3 1.7B as an installable choice, so
  the console line in the screenshot is not a contradiction.

---

## 2. Open, checked, and worth doing

Ordered by value for a new sysop, not by effort.

1. **One set of text styles.** Sizes are set label by label (10.5 up to 16). Four
   styles (Caption 12, Body 13, Subhead 14, Title 16) would let the text-size
   setting scale fonts instead of the whole window through a layout transform.
2. **Readability floor.** Much of the muted text is 10.5–11 px. Make 12 px the
   smallest size and raise the contrast of the muted colour.
3. **Setup: unsaved-changes state.** Apply is always enabled and nothing marks a
   changed tab. Disable Apply when clean, mark changed tabs, and confirm on close.
4. **Setup problems list.** Validation notes stack as small text at the top. A
   collapsible "3 issues" bar, with each issue jumping to its field, reuses the
   search-result jump that already exists.
5. **Setup: vertical section list.** Eight tabs plus Advanced is already a wide top
   row; a list down the left scales better.
6. **Search reaches the tab, not the field.** Selecting a result should also turn on
   Advanced when the field is hidden, then scroll it into view.
7. **Port import writes the file directly.** It bypasses the draft/apply path and
   says so. Staging it in the working copy would make it like every other edit.
8. **Statistics chart.** Fixed 9 px bars, one colour, no axis, no dates, values only
   on hover. Needs a scale, date marks, a metric switch, and a 7/30/90-day range.
9. **Topology routes as a table.** Routes and neighbours are wrapped sentences, so
   they cannot be sorted or scanned. Columns: Dest, Alias, Next hop, Port, Quality,
   Hops, Source, RTT, Expires.
10. **Forwarding: actions on each peer card.** Actions currently need the peer picked
    in a separate dropdown while the peers are shown as cards.

## 3. Reported by an outside review, not verified here

These are plausible but were not checked in the source, so treat them as leads.

- Main window: status lamps for switched-off applications shown in red instead of
  grey; the Warnings tile coloured while it reads 0; a table header that runs past
  the panel edge; the console tab strip at the bottom of the pane; row action buttons
  visible with no row selected; counts shown for applications that are off.
- Mailbox: three stacked search boxes; Kill in the footer; the compose form drawn
  over the reader; a fixed-width list.
- User directory: Close is the only button, so saving is unclear.
- Applications: Remove has no confirmation.
- Command palette: nothing in the UI advertises Ctrl+K. It is in the View menu with
  its shortcut shown, so this is at most a discoverability gap.
- README: a five-minute quick start and a "coming from BPQ" mapping table would help
  more than any window change.

## 4. Decisions

- **The conversation tab strip stays at the bottom of the console pane.** It sits
directly above the command box, and a tab and that box belong together: the open
tab decides where the next typed line goes. At the top it would sit under the
pane's own button bar, between two rows of controls, and it would no longer meet
the status line it was copied from EasyTerm to sit beside. No code changed.

## 5. Not recommended

- **One window with a sidebar instead of seven windows.** It is a rewrite of the
  main window and every view, and it does not fix a single incorrect value. Do the
  text styles first, then decide.
- **Imagery or downloaded map outlines.** The map states that it downloads nothing;
  keeping that promise is worth more than a coastline.
