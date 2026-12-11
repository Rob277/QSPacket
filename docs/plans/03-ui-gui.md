# Plan 3 — General UI and GUI improvements

**Status:** done — G1 to G11. G2c was stopped by its own rule (see its note). **Owner:** Rob. **Last updated:** 10 December 2026.

## Chunk checklist

Checked against the code and the git log on 11 December 2026.

| Chunk | What | Status | Where it is | Not verified |
|---|---|---|---|---|
| G1a | Four text styles in the theme | **done** | `f67eee5`; `TextBlock.caption/body/subhead/title` in `NodeTheme.axaml` | — |
| G1b | Convert every window to the styles | **done** | 11 commits: Log `30750d3`, Topology `2f25115`, user directory `7995baa`, Mailbox `b42e8b4`, Forwarding `48f3e60`, Applications `e599d43`, Map `9e98686`, About `e0161f8`, Setup `5f506f8`, Setup wizard `9defd57`, main window `378364c` | Layout of each window was not looked at on a screen after conversion |
| G2a | Row actions only when a row is selected | **done** | `001762c`; four row actions and Export rows bound to `HasSelection`, test `Row_actions_wait_for_a_row` | — |
| G2b | Each fact in one place | **done** | `001762c`; port count only in the status chip, sessions count only in the chip, `PortsSummary` deleted | — |
| G1c | A 12 px floor and readable grey | **done, one tidy-up left** | `59c4cea`; style setters raised to 12, 75 local sizes removed, contrast recorded in the commit (muted `#8A9199` = 5.30:1 on `#1B1D21`, 4.76:1 on `#23262B`, 5.69:1 on inset). 12 literal sizes above 12 remain, so the four styles are not the only sizes yet, but no size is below the floor | Contrast measured by calculation, not with a meter on a screen |
| G2c | Tile opens the table in the middle | **stopped by its own rule** | Note under G2c; no measurement of the first question was available, so the right column stays | Never measured |
| G2d | Table header overflow | **closed in plan 1 B4** | `89cc7a8`; measured at the minimum width and did not reproduce | Not reproduced |
| G3a | Console labels | **done** | `f6910bb`; "Clear console" with a tooltip, two toolbar groups, disabled tab style | — |
| G3b | Tab strip position | **decided** | `f6910bb`; tab strip stays at the bottom, reason in `docs/UI-REVIEW.md` §4 | — |
| G4a | Mailbox find and scan | **done** | `7f50b8e`; one search box with Any/From/Subject/Text, P/B badge, bold unread, date and size columns | Not looked at on a screen |
| G4b | Mailbox layout and actions | **done** | `7950692`; draggable remembered list width, Kill moved to the reader bar | Not looked at on a screen |
| G5 | Forwarding | **done** | `a05bf54`; per-card Forward now / Retry / Hold-Release, next attempt, state badges, test `ACardActsOnItsOwnPeerNotOnTheChosenOne` | Not looked at on a screen |
| G6 | Topology | **done, sort corrected 11 December** | `12c1a4a`; sortable routes and neighbours, quality bar, fading expiry style. Hops and Expires were sorted as text (10 before 2); both now sort on `SortHops` and `SortExpiryMinutes`, with two Core tests | Not looked at on a screen |
| G7a | Statistics chart | **done** | `ae0781d`; scaled chart with axis and week marks, metric and range switches | Chart checked by its computed numbers, not by eye |
| G7b | Statistics table and CSV | **done** | `ae0781d`; sortable numeric columns, **Export CSV** | — |
| G8 | User directory | **done** | `87c0361`; All/Listed/Blocked filter, Blocked badge, number pickers with "0 = no limit", `SentToday`. Last port and per-caller held count are not in the store and were left out (note under G8) | — |
| G9 | Applications | **done** | `7e6bcb7`; lamp per tab, dimmed off tab, reach line, test `TheReachLineIsBuiltFromTheCallsignAndAlias` | Not looked at on a screen |
| G10 | Setup wizard | **done** | `c974baf`; step words instead of the 3 px bar, reasons under the callsign and alias fields, optional settings folded under **More**. Two tests | The stepper and the folded section were not looked at on a screen. The stepper uses the wizard's six real pages, not the five names in this plan |
| G11 | README and first-run presentation | **done, one step incomplete** | `a391399`, then a README pass; five-minute quick start, Coming from BPQ table, assistant stated as off by default with the control-operator line, Looking for test sysops, current counts, and an "At a glance" list of one-line bullets that links to the detail | Step 3 not done: the screenshot still shows an idle node, because this machine has no traffic, routes or mail to show |

**Goal:** the same node, easier to read and use, without changing what it does.

**Rules for this plan**
- One window per chunk where possible. Two windows in one chunk only if they share a
  style.
- Every chunk ends with the build and both test suites green.
- Nothing here may change a saved value, a directive or a default. If a chunk needs
  that, it belongs in plan 1 or 2.
- Check every chunk at the minimum window size and at 125% scaling.
- When a chunk changes a setting, a menu or a window, update `README.md` in the same
  chunk. This is `PLAN.md`'s rule and it applies here too.

**Where this sits:** an independent track from `PLAN.md`. Chunk 47 there is the
release. G1b changes every window, so finish it before packaging, or the release ships
with half the windows on the new styles.

**Already done** (do not redo): window titles, menu names, masked password,
Applications save-error colour, consistent placeholders, `Out`/`In` headers.

---

## G1 — Four text styles, a 12 px floor, and readable grey

**Why.** Sizes are set on nearly every label by hand. Grepping the views finds **13**
distinct sizes: 9.5, 10, 10.5, 11, 11.5, 12, 12.5, 13, 13.5, 14, 16, 17 and 24. That is
why the text-size setting has to scale the whole window through
a `LayoutTransformControl` (`MainWindow.axaml:60`) instead of the fonts. The muted
colour is `#8A9199` (`NodeTheme.axaml:13`), used at 10.5–11 px for hints.

**This is the largest chunk. Split it into three commits.**

**G1a — Add the styles, change nothing else.**
1. Define `Caption` (12), `Body` (13), `Subhead` (14 semibold), `Title` (16 semibold)
   in `NodeTheme.axaml`. Text sizes only; no colours yet.
2. Add them to one window (Statistics is the smallest) as a trial. No other window.

**G1b — Convert window by window.** Smallest first: Log, Topology, Statistics, User
directory, Mailbox, Forwarding, Applications, Setup, Main, Wizard. One commit per
window. Map 10.5/11 → `Caption`, 11.5/12 → `Body`, 12.5/13 → `Body`, 13.5/14 →
`Subhead`, 16 → `Title`.

**G1c — Raise the floor and the contrast.** Do this after G2b, not straight after G1b:
bigger text costs vertical space in the right column, and G2b is the chunk that removes
the duplicated lines there.
1. No size below 12 anywhere. Grep for `FontSize="10` and `FontSize="11"` and work
   the list to zero.
2. Measure the contrast of `MutedColor` against `SurfaceColor` and `PanelColor`.
   Raise it until small text passes 4.5:1. Change the colour, not the size, if both
   cannot be had without crowding. Record the measured ratios in the commit.

**Done when:** no literal `FontSize` below 12 exists in a view, and the four styles
are the only sizes in the new code. The 17 and 24 sizes are headers, not text; keep
them or map them to `Title`, but say which in the commit.

**Risk:** the main window will need a second pass after G1c. That is expected, and it
is why the effort table converts the main window last among the views.

---

## G2 — The main window's right column

**The state now.** One column holds sessions, six tiles, two full-width bars, a table
toolbar, five row actions and one table. The tile click is already the table
selector: `Classes.active` binds to `SelectedTableIndex` — so the highlighted tile is
the open table, not a stray selection.

**G2a — Row actions only when a row is selected (small).**
1. Bind the five actions' `IsEnabled` to "a row is selected". Keep them visible so
   their place does not move; disable, do not hide.
2. Test the `IsEnabled` state in the view model.

**G2b — Each fact in one place (small).**
1. List every repeated fact: TX/RX counts (port card and Frames tile), port/node/link
   counts (tiles, left status bar, right status bar).
2. Pick one home per fact and delete the other. Keep the status bar counts: they are
   the only ones visible when the right panel is hidden.
3. Do not remove the Frames tile's rate, only the duplicate totals.

**G2c — Tile opens the table in the middle (large; its own session).**
1. Measure first: count how often a sysop needs the table and the console at the same
   time. If the answer is "usually", stop and keep the column. This is the one place
   where the outside reviews assume rather than measure.
2. If it proceeds: add a "Tables" tab host beside Console, move the `DockPanel` table
   block into it, keep the tile row as the selector, and keep the right column for
   status only.
3. Persist the selected table and the panel widths the way the existing layout does.

**Outcome: not done.** No measurement of the first question was available (no field
reports yet, and measuring our own use proves nothing about a sysop's). The step says
to stop when the answer is not a clear "rarely", so the right column stays. Revisit
when reports from real sysops show the table and the console are rarely wanted
together.

**G2d — Table header overflow.** Covered by plan 1, B4. Do not duplicate it here.

---

## G3 — The console

**G3a — Labels (small).**
1. The "Clear" button next to the command line clears the console
   (`MainWindow.axaml:300`). Rename it "Clear console" and give it the tooltip.
2. Check the disabled "Disconnect" button (`MainWindow.axaml:631-635`). Raise its
   disabled contrast in the `tab` style so it can be read while greyed.
3. Split the toolbar into session actions (Connect, Disconnect, File transfer) and
   view actions (Pause, Find, History) with a separator. Do not move any button to a
   different row; the bar is already narrow.

**G3b — Tab strip position (decision, not code).**
The strip is at the bottom on purpose: the comment says "as EasyTerm puts them above
the status line". Two sysops may read that comment differently. Decide once: keep it
and say why in `docs/UI-REVIEW.md`, or move it to the top in one commit. Do not leave
it as an open question.

---

## G4 — Mailbox

**Facts:** the Kill button is in the footer (`BbsWindow.axaml:29`), the list column is
fixed at 380 px (`BbsWindow.axaml:44`), and there are three filter boxes.

**Two sessions.** G4a is the searching and reading; G4b is the layout and the actions.

### G4a — Find and scan

1. **One search box.** Replace the three boxes with one box and a filter choice
   (From / Subject / Text / Any). Keep the same query object, so the search behaviour
   does not change.
2. **Rows.** Add a type letter badge (P/B/T), bold the unread subject, and right-align
   the size and date in a fixed-width column.
3. Test the filter: each choice still returns the same set the old box returned.

### G4b — Layout and actions

1. **Resizable list.** Replace `380` with a `GridSplitter` at the same place, and
   remember the width beside the existing layout settings.
2. **Kill.** Move it from the footer to the reader's own toolbar, above the body. It
   already confirms (plan 1). Keep the footer for Refresh and Write.
3. **Compose.** Draw the compose form in the reader pane instead of over the list, so
   the list stays readable while a message is written.
4. **Housekeeping.** Move it after a separator, or into an overflow menu, so "Write"
   is the last button in the row.

**Done when:** the list, the reader and the compose form each have one clear place,
and the window survives a 700 px width.

---

## G5 — Forwarding queue

**Facts:** the four actions sit in a bottom bar and act on the peer chosen in a
dropdown (`ForwardingWindow.axaml:54-78`), while the peers are cards above.

**Steps**
1. Put Forward now / Retry / Hold on each peer card. Keep the bottom bar for the
   schedule of the selected peer only.
2. Merge Hold and Release into one button whose label follows the state.
3. Make the schedule row readable: number pickers, label it "Window 08 → 22 UTC", and
   show the computed next attempt from the model that already produces
   `NextAttempt`.
4. Add a state badge to each card: Waiting, Backing off, Held, Outside window, Out of
   tries. Text first, colour second.
5. Test: the per-card command acts on that card's peer, not on `Selected`.

**Done when:** no action can be aimed at the wrong peer.

---

## G6 — NET/ROM topology as a table

**Facts:** routes and neighbours are `ItemsControl` rows of wrapped `TextBlock`
(`TopologyWindow.axaml:87-95` for routes, `:101-109` for neighbours), so nothing can be
sorted.

**Steps**
1. Add a `TopologyRouteRow` view-model shape with separate fields: Dest, Alias, Next
   hop, Port, Quality, Hops, Source (INP3/NODES), RTT, Expires. Keep `Text` for the
   existing copy/export path until nothing uses it.
2. Replace the routes list with a read-only `DataGrid`, sorting on by column.
3. Add a small quality bar in the Quality cell, and a muted style for a route that
   expires within one broadcast interval.
4. Do the neighbours list the same way, in the same chunk. It is the same shape.
5. Leave the route-change history as text in this chunk; it needs a timeline design.

**Done when:** a sysop can sort by hops and see at a glance which routes are fading.

---

## G7 — Statistics chart and table

**Facts:** bars are fixed `Width="9"` with no axis or dates (`StatisticsWindow.axaml:45`),
and the table is not sortable (`:80`).

**Two sessions.** G7a is the chart; G7b is the table and the export.

### G7a — The chart

1. Draw the bars in a fixed-height canvas whose width is the available width, so 7
   days and 90 days both fill the pane. Height comes from the maximum in the range,
   not a fixed scale.
2. Add a Y-axis with two or three tick labels and date marks at week starts.
3. Add a metric switch: Frames / Stations / Connects / Messages / Forwards. Reuse the
   existing day records; do not add a new file.
4. Add a range picker (7 / 30 / 90 / All) that filters the same records.

### G7b — The table

1. Enable column sorting. The numeric columns already bind to numbers on some rows and
   to formatted text on others; sort on the number, and keep the text for display.
2. Right-align the numeric columns with tabular figures.
3. Add "Export CSV" that writes exactly the visible rows, with a header line.

**Done when:** a chart can be read without hovering, and the data behind it can leave
the window.

---

## G8 — User directory

**Facts:** Save and Lift block already exist (`UserDirectoryWindow.axaml:149-151`); a
footer Close is not the whole story. Do not "add Save" — it is there.

**Steps**
1. Add All / Listed / Blocked filters above the list, reusing the existing block flag.
2. Add a "Blocked" badge on rows and make the block checkbox visually distinct.
3. Replace the free-text limits with number pickers, and put "0 = unlimited" inside
   the control rather than in the footer sentence.
4. Show activity per caller: messages sent and held, last port, last connect. Use the
   fields the store already holds; if one is missing, add it to this chunk's list and
   stop rather than inventing it.

**Done when:** a sysop can see who is blocked without opening records one by one.

**Missing facts (G8):** the user store holds the last connect time and today's send
count, and both are shown. It holds no last port and no per-caller count of mail held,
so neither is shown. Adding them needs a store field written when the caller connects;
that is a later chunk, not an invention here.

---

## G9 — Applications

**Steps**
1. Put the on/off state beside the tab name (a lamp), with the switch at the top of
   the tab. Keep the existing checkbox until the switch is proved, then remove it.
2. Add a preview line under "Reached on": "Stations connect to W1ABC-1 or type BBS."
   Build it from the same callsign and alias the node uses, not from a hand-written
   string.
3. Make a disabled tab readable: keep the lamp, dim the content, never hide the tab.

**Done when:** the tab strip answers "what is on" without opening a tab.

---

## G10 — Setup wizard

**Steps**
1. Replace the 3 px progress bar with a labelled stepper: Station, Ports,
   Applications, Mail, Finish. Words, not numbered circles.
2. Move idle timeout, description and connect text under an optional "More" section.
   They have defaults; a first-time sysop should not have to think about them.
3. Show the reason next to the field that blocks Next, not only in the footer. Reuse
   `SetupValidationTests` helpers, and add a test that the message names the field.
4. Keep the preset check: the wizard does not replace an existing port list.
   **Note:** this means the **Add port** preset, which appends one port and never
   clears the list. The **Start with** box is different by design: choosing a whole set
   replaces the list and says so on screen before Apply, as the README states.

**Done when:** a first-time sysop can finish the wizard without asking what a field
means.

---

## G11 — README and first-run presentation

**Facts:** the screenshot caption date matches the capture, and Qwen3 1.7B is a model
the README lists, so neither needs "fixing".

**Steps**
1. Add a five-minute quick start near the top: install, one port, first connect.
2. Add a "Coming from BPQ" table: BPQ directive → QSPacket place. This is the main
   pitch for this audience.
3. Replace the idle screenshot with one showing traffic, routes and mail.
4. Cut feature bullets to one line each and link to the section that explains them.
   The assistant bullet is the longest.
5. State plainly that the assistant is off by default and runs locally, and add one
   line on control-operator responsibility for automated replies.
6. Add "Looking for test sysops" with what a report must contain.

**Done when:** a new sysop can find the first port and the BPQ mapping without
reading the whole file.

---

## Order and effort

| # | Chunk | Size | Depends on |
|---|---|---|---|
| 1 | G1a styles | small | — |
| 2 | G1b window conversion, smallest windows first | large (one commit per window) | G1a |
| 3 | G2a, G2b | small | — |
| 4 | G1b main window and wizard (second pass) | medium | G2b |
| 5 | G1c floor and contrast | medium | G1b, G2b |
| 6 | G3a, G3b | small | — |
| 7 | G4a Mailbox search and rows | small | — |
| 8 | G4b Mailbox layout and actions | medium | G4a |
| 9 | G5 Forwarding | medium | — (independent of plan 1) |
| 10 | G6 Topology | medium | G1b |
| 11 | G7a Statistics chart | medium | G1b |
| 12 | G7b Statistics table and CSV | small | G7a |
| 13 | G8 User directory | small | — |
| 14 | G9 Applications | small | plan 1 B1 (lamp states) |
| 15 | G10 Wizard | medium | G1b |
| 16 | G11 README | small | G2, G9 (screenshot) |
| 17 | G2c tables in the middle | large, optional | stopped by its stop rule |

## Outstanding issues and bugs

1. **No window was looked at on a screen at 125% scaling (high against this plan's own
   rule).** G1b, G4a, G4b, G5, G6, G7, G8, G9 and G10 were checked by a build and by
   tests, not by eye. The rule at the top of this plan asks for a check at the minimum
   size and at 125%. Open the Applications window, the Setup wizard, the mailbox, the
   forwarding queue, the topology, the statistics and the user directory at 1152x700
   and at 125%, and look for clipped labels and a stepper that wraps. A headless
   render was tried on 11 December to take this check without a screen: the test built
   the windows and wrote no image on this machine, so the check stays with a person.
2. **The screenshot still shows an idle node (medium, release-facing).** G11 asks for a
   capture with traffic, routes and mail. This machine has none. Take it on a node that
   has run for a day, then update the caption and its date.
3. **The feature detail is still long (low).** G11 step 4 now has a one-line "At a
   glance" list above the detail, and each line links to the detail section. The long
   bullets were kept rather than cut, because each one holds facts a sysop needs
   (limits, file names, defaults). Cutting them would lose that. No action unless the
   README is shortened on purpose.
4. **G2c was never measured (low).** The right column stays until reports show that a
   sysop rarely wants the table and the console together. Revisit with real reports,
   not with a guess.
5. **G8 could not show two facts (low).** The last port a station arrived on and the
   count of held messages per caller are not in the store. Showing them needs a new
   field written by the session and mail paths, which is not a UI change. The plan
   told us to stop rather than invent it; the note under G8 says which two.
6. **Found and fixed in the 11 December check:** the README still said the mailbox has
   three search boxes, which G4a replaced with one box and a field choice. Corrected.
   The same check added the "At a glance" list to `README.md`.
7. **Twelve literal sizes remain above the 12 px floor (low).** G1c's done-when says the
   four styles are the only sizes; they are not yet, because 12 hard-coded sizes of 12
   to 24 remain in the views. No size is below 12, so nothing is unreadable. Each one is
   either a heading or a tab label; move it to a style when that view is next touched.
8. **The statistics chart was checked by numbers, not by eye (low).** The axis, the
   week marks and the bar heights come from tested calculations. Nobody has looked at
   the drawn chart, so a scaling fault in the view would not show in the tests.

## What this plan does not do

- **One window with a sidebar instead of seven.** It is a rewrite of the main window
  and every view, and it fixes no wrong value. Revisit only after G2c, which answers
  the same question for one column with much less risk.
- **Map imagery or downloaded outlines.** The map promises that it downloads nothing.
  A bundled low-detail outline is allowed only if it is a file in the repository and
  the badge still says "no imagery downloaded".
- **Animation.** Nothing here needs it.
