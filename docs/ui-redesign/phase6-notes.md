# Phase 6 notes

Issues found while building the Dashboard, kept for the later refinement pass.
Both of the notice items below were closed in Phase 6a on 12 December 2026; the
outcome is written under each one.

## Notice refinement

- **The banner repeats an Attention row.** A condition that is a note, such as
  safe mode or no ports, appears twice on one screen: once as the bar under the
  menu with Show warnings and Dismiss, and once in Attention. In
  `dashboard-no-ports.png` the same sentence is on both.

  The bar is older than the Attention panel. When the notice system is
  reworked, one of the two should own the message:

  - the bar keeps only news that is not a standing condition (new mail, an
    inbound station, a forwarding run);
  - or the bar goes, and its Show warnings action moves into the Attention row.

  Either way the rule should be one sentence, in one place: a condition that is
  still true is Attention; something that just happened is a notice.

  **Closed.** The second way was taken: the banner is gone, the conditions it
  carried are Attention rows, and the notices are in the status bar.

- **A dismissed note is hidden everywhere.** Dismissal was built when the bar
  was the only place a note appeared. Safe mode is now the exception: its row
  comes from the run's own state, so dismissing the banner cannot hide it. The
  rest of the notes still disappear when dismissed, which is what the Warnings
  table is for.

  **Closed.** Nothing dismisses a condition now: the banner and its Dismiss went
  with it, and `RefreshNotes` keeps every current note.
