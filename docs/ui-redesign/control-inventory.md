# Control inventory

**Status:** current as of 11 December 2026. **Owner:** Rob.

**What this is.** One row per control the visual-appeal work touched, from the
compact port card (item 3b) onward. It names the one place each fact is worked
out, the control that reads it, and the status with the test or capture that
holds it. No second
copy of this list exists: plan 4 (`docs/plans/04-sysop-experience.md`) links
here.

**Rules.**

- One fact, one place that works it out. A control reads that place; it never
  computes its own answer.
- A control never hides a fact a sysop needs. Overflow is counted and linked to
  its owner, never dropped.
- Shape and word carry a state; colour only agrees with them.

| Control | Fact, and the one place it is worked out | What the control shows | Status · held by |
|---|---|---|---|
| Node badge (Dashboard) | `MainWindowViewModel.IsSafeMode`, `NodeStatusWord` | The state word, plus `· Safe mode` with an amber dot when the run is in safe mode | Done · `SafeModeTests`; `dashboard-safe-mode.png` |
| Attention row for safe mode | `MainWindowViewModel.AttentionWarnings()`, detail by note id `safe-mode` | Title `Safe mode is on`, the note's own sentence, one action: Show warnings | Done · `SafeModeTests` |
| Attention list and cap | `DashboardViewModel.RebuildFaults()` | Three rows at most: faults first, then warnings, feed order kept inside one severity | Done · `AttentionCapTests` |
| "and N more" line | `DashboardViewModel.MoreFaultsText`, `MoreFaultsTarget` | The count left over after the cap, and a link to the owner: the Warnings table when every hidden row is a warning, the log when a fault is among them | Done · `AttentionCapTests` (both cases) |
| Attention row action | `ActivityRow.ActionLabel` / `ActionKey`, built by `DashboardFeed` and `AttentionWarnings()` | One action per row, at most; the key opens the setting or the table that fixes it | Done · `AttentionCapTests` |
| Compact port card | `PortRow` (`IsFault`, `CanRestart`), `NodeStateViewModel` | Details and Traffic always; Try again only when the port has failed; Restart and the sparkline inside Details | Done · `PortCardCompactTests` |
| Compact port row (more than 6 ports) | `NodeStateViewModel.UsesCompactRows`, `ManyPorts` | Marker, id, state word, RX, the three actions, then the summary in the last column | Done · `DashboardLayoutTests`; `dashboard-eight-ports.png`, `dashboard-eight-ports-150pct.png` |
| Port row action width | XAML `MinWidth` on each button, auto-sized action column | Each button fits its own label at every text scale; RX and the summary give way first | Done · `dashboard-eight-ports.png`, `dashboard-eight-ports-150pct.png` |
| Dashboard stack below 900 | `MainWindowViewModel.IsNarrowDashboard`, styles `Border.dashNode.narrow` / `.narrow` on Attention | The node card spans the row and Attention goes under it | Done · `DashboardLayoutTests`; `dashboard-narrow.png` |
| Console item badge | `MainWindowViewModel.UnreadTotal`, `UnreadBadgeText`, `ConsoleNavName` | A count on the sidebar item and on the rail; the count is also in the accessible name | Done · `ConsoleUnreadTests`; `console-unread.png` |
| Session tab unread mark | `TerminalTabViewModel.UnreadCount`, `IsWatched`, `TabAccessibleName` | A dot on the tab while it holds unread lines; the count in its accessible name; selecting the tab clears it | Done · `ConsoleUnreadTests`; `console-unread.png` |
| "N new lines ↓" control | `ConsoleViewModel.IsFollowingNewest`, `NewLineCount`, `NewLinesText` | Shown only while the console is scrolled up and lines are waiting; the view never moves by itself | Done · `ConsolePinTests`; `console-unread.png` |
| Incoming station | `NoticesViewModel` (Core `NoticeSampler`), console lines | A notice in the status-bar list and a console line. No workspace switch, no focus move | Done · `IncomingSessionFocusTests` |
| Port state, reason, failed link, advice | `PortStatus` + `PortFaultChain` | Port card; the port-down notice; the node check | Done · `PortCardRealDataTests` |
| A fault worth a sentence | `AssistantRules` (fixed rules, no model) | The status-bar list | Done · `NoticeSuggestionTests` |
| The Notices item (status bar) | `NoticesViewModel.Label`, `UnreadCount`, `IsOpen`, `ToggleListCommand` | One item at the right of the bar. The count is what arrived since the list was last opened; clicking it opens the list above the bar, and clicking again closes it | Done · `NoticesStatusBarTests`, `StatusBarLayoutTests`; `status-bar-notices.png`, `notices-list.png` |
| The Notices list, from the keyboard | `MainWindow.axaml` (`NoticesButton`, `NoticesPanel`), `MainWindow.axaml.cs` (`OnNoticesEscape`, `OnPointerPressed`, `FocusFirstNotice`), `NoticesViewModel.AccessibleName` | Enter on the item opens the list and puts the keyboard on the newest entry's first button; Tab walks each entry's buttons; Escape closes the list and gives the keyboard back to the item; a click anywhere else closes it and still reaches what it was aimed at. The item's accessible name carries the unread count | Done · `NoticesKeyboardTests`, `NoticesStatusBarTests` (the name carries the count) |
| One notice and its buttons | `NoticeItem` (`Open`, `Run`, `Dismiss`), `NoticesViewModel.Dismiss` | Each list entry keeps its own button — Mailbox on new mail, Show port, Show log or Propose change on a suggestion — and its own Dismiss. Propose change still waits for Enter in the assistant bar | Done · `NoticesStatusBarTests` (the proposal reaches the bar), `NoticeSuggestionTests` |
| The five notice toggles | `NoticeSettings.IsOn`, View → Notices | Each kind on or off, forwarding off by default; a kind that is off is never added to the list | Done · `NoticesStatusBarTests` (new mail off, forwarding off at the default); Core `NoticeSampler` tests |
| The floating notice cards | removed | They were pinned bottom-right over the window; the list above the status bar replaces them. At most four are kept, newest first | Done · `notices-list.png` |
| The banner and its Dismiss | removed | A condition that is still true is read in Attention and the Warnings table only; nothing on screen can dismiss it | Done · `FirstRunTests`, `SafeModeTests` |
| Configuration warnings Attention did not carry | `ReviewWarnings` (Core), by note id | One grouped row: "N configuration warnings need review", action Show warnings. Being a warning, it cannot outrank a fault under the cap of 3. The two Info notes stay in the Warnings table | Done · `ReviewWarningsTests`, `AttentionCapTests`; `dashboard-warning-review.png` |
| A short "done" message | `StatusBarViewModel.Say` / `SayFailure` / `Expire`, `DisplayLine` | A save, a reload or a backup answers in the bar for 8 s, then the node summary returns; a failure stays until the next action. The console line is unchanged | Done · `StatusBarMessageTests` |
| A condition of the configuration | `ConfigNotes` | The Warnings table, and Attention when it is a warning | Done · `NoticesAndLogTests` |
| Is the node ready | `CheckReport` | The console, on the Check this node button | Done · `NodeCheckCommandTests` |
| Old menus | `MainWindow.axaml` menu bar | File, Node, Setup, View and Help keep their names and their entries from main; the one menu change is in View, where the three workspaces replace the panel entries | Done · `MenuLayoutTests` (letters, Setup routes, ellipses) |
| Workspace shortcuts (Ctrl+1/2/3) | `ShowDashboardCommand`, `ShowConsoleCommand`, `ShowNetworkCommand`; key bindings `Ctrl+D1` to `Ctrl+D3` | The three workspaces, from the keyboard, the View menu (`InputGesture`) and the sidebar tooltips, which all name the same keys | Done · `WorkspaceKeyTests` (Ctrl+1/2/3 switch with a box focused; a digit typed into the command box or the table search stays text) |
| The three View toggles | `ToggleSidebarCommand`, `FocusConsoleCommand`, `SidebarMenuText` | Shrink the sidebar to a rail, or open it again; Console only does both in one step. The third toggle, the right panel, went with the panel | Done · `ShellViewTests` |
| The eight tiles | `NodeStateViewModel.TabLabel`, `PublishTabLabels` | Seven tiles became the Network segment buttons, and each carries its count (`Nodes 12`) at most once a second; the eighth, Dashboard, is a workspace | Done · `NetworkTabLabelTests` |
| Sidebar rows | `SelectWorkspaceCommand`; groups WORKSPACES and TOOLS | Dashboard, Console with its unread count, Network; then Mailbox, Forwarding, Statistics, Map and Log; Setup and About sit at the foot | Done · `SidebarWindowTests`; `sidebar-console-default.png` |
| The window mark | XAML content and `AutomationProperties.Name` on the seven window entries | A trailing ↗ and "(opens in a window)" in the accessible name on Mailbox, Forwarding, Statistics, Map, Log, Setup and About; the three workspaces carry neither | Done · `SidebarWindowTests` |
| An open window, clicked again | The `_wizard`, `_setup`, `_bbs`, `_log`, `_forwarding`, `_topology`, `_map`, `_statistics` fields in `MainWindow` | The window is brought forward, never opened twice; the mailbox can only be opened while a BBS runs, so it is not in the headless test | Done · `SidebarWindowTests` (no second window, for Setup, About, Log, Map, Statistics). **Manual check:** bring-to-front, step 1 of `phase7-list.md` |
| The mailbox, clicked twice | `_bbs` in `MainWindow`; the BBS switch | One mailbox window, brought forward on the second click; with the BBS off, a message and no window | **Manual check** · needs a running BBS, so no headless test; step 2 of `phase7-list.md` |
| Rail rows | `IsSidebarCollapsed`, `SidebarRailWidth` | D, C with its unread count, and N; the rail is only the three workspaces | Done · `ShellViewTests` |
| Tools, Setup and About in rail mode | View and Help menus; `OpenSetupMenuCommand` | The rail leaves out the Tools group and the foot; the View menu lists every tool and Setup, and Help lists About, so nothing is lost | Done · `WindowReachTests` (each one has a menu entry, a command that resolves, and a palette entry); the rail's own list is read in the markup |
| The right panel | `ShellState.RightWidth`, read and written back | Removed from the window, so the console and the tables have the width; an older layout file still loads because its width key is kept | Done · `ShellViewTests` |
| Traffic detail | `Monitor.SelectedLine`, `DetailHeading`, `DetailAddresses`, `DetailType`; `MainWindowViewModel.IsWideDetail` | The selected frame, field by field: a 340 column beside the table from 1100 layout units, below it under that | Done · `TrafficDetailLayoutTests` |
| A tick box or radio button, focused | `NodeTheme.axaml` (`CheckBox:focus /template/ Border#NormalRectangle`, `RadioButton:focus /template/ Ellipse#OuterEllipse`) | The box itself turns to the focus ring shade at 2 px; the rule is on the whole control family, so a new tick box is covered | Done · `FocusRingTests` (every preset) |
| A drop-down, focused | `NodeTheme.axaml` (`ComboBox:focus`, `:focus-within`, `:focus-visible /template/ Border#Background`) | The template's own edge turns to the focus ring shade; the table toolbar box and the Log severity box are both covered | Done · `FocusRingTests` (every preset, and the Log box) |
| A selected table row | `NodeTheme.axaml` (`DataGridRow:selected /template/ Rectangle#BackgroundRectangle`, `Border#RowBorder`, `DataGridCell`) | A flat SelectedSurface fill, MainText words, and the selection bar on the row's leading edge; a pointer over it takes SelectedHover. No framework accent | Done · `TableSelectionTests` (every preset); `network-selected-default.png`, `network-selected-night.png`, `network-selected-paper.png` |
| A network table, from the keyboard | the five DataGrids; `TableViewModel.Selected`, `HasSelection` | Tab reaches the grid from the toolbar; the arrow keys move the selected row, and the row actions enable; with no row chosen, no row looks chosen | Done · headless check in `TableSelectionTests` (reach and no false selection); the real keyboard is a Phase 7 check |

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
