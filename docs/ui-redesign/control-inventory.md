# Control inventory

**Status:** current as of 11 December 2026. **Owner:** Rob.

**What this is.** One row per control the visual-appeal work touched, from the
compact port card (item 3b) onward. It names the one place each fact is worked
out, the control that reads it, and the test or capture that holds it. No second
copy of this list exists: plan 4 (`docs/plans/04-sysop-experience.md`) links
here.

**Rules.**

- One fact, one place that works it out. A control reads that place; it never
  computes its own answer.
- A control never hides a fact a sysop needs. Overflow is counted and linked to
  its owner, never dropped.
- Shape and word carry a state; colour only agrees with them.

| Control | Fact, and the one place it is worked out | What the control shows | Held by |
|---|---|---|---|
| Node badge (Dashboard) | `MainWindowViewModel.IsSafeMode`, `NodeStatusWord` | The state word, plus `· Safe mode` with an amber dot when the run is in safe mode | `SafeModeTests`; `dashboard-safe-mode.png` |
| Attention row for safe mode | `MainWindowViewModel.AttentionWarnings()`, detail by note id `safe-mode` | Title `Safe mode is on`, the note's own sentence, one action: Show warnings | `SafeModeTests` |
| Attention list and cap | `DashboardViewModel.RebuildFaults()` | Three rows at most: faults first, then warnings, feed order kept inside one severity | `AttentionCapTests` |
| "and N more" line | `DashboardViewModel.MoreFaultsText`, `MoreFaultsTarget` | The count left over after the cap, and a link to the owner: the Warnings table when every hidden row is a warning, the log when a fault is among them | `AttentionCapTests` (both cases) |
| Attention row action | `ActivityRow.ActionLabel` / `ActionKey`, built by `DashboardFeed` and `AttentionWarnings()` | One action per row, at most; the key opens the setting or the table that fixes it | `AttentionCapTests` |
| Compact port card | `PortRow` (`IsFault`, `CanRestart`), `NodeStateViewModel` | Details and Traffic always; Try again only when the port has failed; Restart and the sparkline inside Details | `PortCardCompactTests` |
| Compact port row (more than 6 ports) | `NodeStateViewModel.UsesCompactRows`, `ManyPorts` | Marker, id, state word, RX, the three actions, then the summary in the last column | `DashboardLayoutTests`; `dashboard-eight-ports.png`, `dashboard-eight-ports-150pct.png` |
| Port row action width | XAML `MinWidth` on each button, auto-sized action column | Each button fits its own label at every text scale; RX and the summary give way first | `dashboard-eight-ports.png`, `dashboard-eight-ports-150pct.png` |
| Dashboard stack below 900 | `MainWindowViewModel.IsNarrowDashboard`, styles `Border.dashNode.narrow` / `.narrow` on Attention | The node card spans the row and Attention goes under it | `DashboardLayoutTests`; `dashboard-narrow.png` |
| Console item badge | `MainWindowViewModel.UnreadTotal`, `UnreadBadgeText`, `ConsoleNavName` | A count on the sidebar item and on the rail; the count is also in the accessible name | `ConsoleUnreadTests`; `console-unread.png` |
| Session tab unread mark | `TerminalTabViewModel.UnreadCount`, `IsWatched`, `TabAccessibleName` | A dot on the tab while it holds unread lines; the count in its accessible name; selecting the tab clears it | `ConsoleUnreadTests`; `console-unread.png` |
| "N new lines ↓" control | `ConsoleViewModel.IsFollowingNewest`, `NewLineCount`, `NewLinesText` | Shown only while the console is scrolled up and lines are waiting; the view never moves by itself | `ConsolePinTests`; `console-unread.png` |
| Incoming station | `NoticesViewModel` (Core `NoticeSampler`), console lines | A notice and a console line. No workspace switch, no focus move | `IncomingSessionFocusTests` |
| Port state, reason, failed link, advice | `PortStatus` + `PortFaultChain` | Port card; the port-down notice; the node check | `PortCardRealDataTests` |
| A fault worth a sentence | `AssistantRules` (fixed rules, no model) | Notices | `NoticeSuggestionTests` |
| A condition of the configuration | `ConfigNotes` | The banner and the Warnings table | `NoticesAndLogTests` |
| Is the node ready | `CheckReport` | The console, on the Check this node button | `NodeCheckCommandTests` |

The surfaces above read the same computed values; none of them computes a second
answer. The timing explanations in `ConfigNotes` and the `TXDELAY` proposal in
`AssistantRules` both name the same directive, but they do different jobs: one
explains a value that is set, the other offers a value that is missing, and the
proposal fires only at 0.

**Window floor.** The smallest window is the design size times the text scale
(`MainWindowViewModel.MinWindowWidth` / `MinWindowHeight`), unchanged. The 640
floor is `ContentMinWidth`, the content's own minimum width, and it applies only
below 900 layout units: there the Dashboard stacks instead of clipping at the
right edge. It never lowers the window's minimum.
