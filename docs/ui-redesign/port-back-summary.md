# Port back: theme and accessibility fixes to main

Branch `fix/theme-and-focus`, cut from `main` at `bb71d69`. The redesign is not
merged: `ui/visual-appeal` and `ui/control-room-redesign` stay as they are, with
local tags `archive/redesign-visual-appeal` and `archive/redesign-control-room`.
Nothing was pushed. The owner's stash is untouched.

Every item was written fresh against main. No commit was cherry-picked or
merged, and no layout, Dashboard, sidebar, console or Network view changed.

## Items

| # | Item | Commit | Result |
|---|---|---|---|
| 1 | ConfigNotes wording | `55a4fcd` | Four notes now say `Setup -> Station`, `Setup -> Ports`, `Setup -> Models`, `Setup -> Callsigns`. One test updated. |
| 2 | Activity across midnight | `4bd6fc0` | Test only. `RecentActivity.Render` already sorts by the stored time. |
| 3 | Accent text contrast | none | Already on main: `ButtonTextReadsOnTheAccent` runs over all seven presets at 4.5:1 and passed. No change was needed, so there is no commit. |
| 4 | Command-line field edge | `0d7e7f9` | New derived shade `ControlBorderBrush`, 3:1 on canvas, card, raised row and the field fill. The command box uses it. Test reads the real `CommandBox`. |
| 5 | DataGrid selection | `7e7bf92` | Selected row takes `SelectedBrush` flat, `SelectedHoverBrush` under the pointer, and `TextBrush`. Test over every preset; with the fill rule removed it fails at the opacity check. |
| 6 | Paper and the light variant | `fb04a5e` | `IsLight`, variant set from brightness in `Apply`, framework button/field/drop-down/tick/radio/scroll bar/table/colour-picker names taken from the existing palette brushes, soft 6% inset on light pages, `AccentButtonForeground*` = `AccentTextBrush`. Captures of all seven presets in `docs/ui-redesign/captures/theme-*.png`. |
| 7 | Focus rings | `e906985` | New derived shade `FocusRingBrush`, 3.5:1 on canvas, card and raised row. Rings on CheckBox, RadioButton, ComboBox, DataGrid, TextBox and Button template parts. Test focuses each control in every preset; with the TextBox rule removed it fails (`#84868C`, not the ring). |
| 8 | Shell capture and blank-frame check | `5904f83` | `HeadlessCapture` fails under 24 colours; `shell-main.png` written; `Category=Captures`. |
| 9 | Safe-mode badge | `8c927ab` | Badge reads `Running · Safe mode` with an amber marker, from the existing safe-mode state. Clears on a clean reload. |

## Tokens added

Only two, both in the existing `Derived()` code and both computed per preset:

- `FocusRingBrush`: info blue lifted to 3.5:1 on the canvas, a card and a raised row.
- `ControlBorderBrush`: the usable edge, 3:1 on the canvas, a card, a raised row and the field fill.

Text on the accent reuses `AccentTextBrush`. There is no alias table and no
larger token set.

## Contrast numbers

Text on the accent button, measured with the palette's own formula:

| Preset | Ratio |
|---|---|
| Default | 6.43:1 |
| Midnight | 5.60:1 |
| Amber | 7.89:1 |
| Phosphor | 9.24:1 |
| Night | 6.97:1 |
| Shack | 11.38:1 |
| Paper | 4.54:1 |

Paper is the lowest and still above 4.5. Its accent is dark, so its button text
is the light `AccentTextBrush`; the light variant alone would have used a dark
word there.

Text on the selected row, lowest first: Night 6.09:1, Amber 6.42:1, Default
6.55:1, Phosphor 6.71:1, Midnight 7.48:1, Shack 8.73:1, Paper 9.53:1. All pass
4.5:1 in the test.

The field edge and the focus ring are checked by the tests against every
background each can meet; all seven presets pass.

## Gate

Run after every commit, and once more at the end:

- `dotnet build QSPacket.sln -c Release`: 0 errors.
- Core: 1553 passed.
- App with `Category!=Captures`: 623 passed.
- Captures on demand: 2 passed.

No test failed at any point, so no flake was recorded and
`known-flakes.md` was not changed.

## Not done, and why

- Item 3 has no commit: the test and the 4.5:1 floor are already on main.
- The Paper comparison used the old picture taken from the branch
  (`old-ui-main-paper.png`, grey widgets on a light page), read from the object
  store, not merged. The new `theme-paper.png` draws light widgets on the same
  page.
- The colour-picker keys are the names the picker asks for; the Theme tab is not
  in this port, so they are not checked on a running screen.
- No physical screen, screen reader or capture of the whole app was used: the
  pictures are headless renders of real controls, not a live node.
