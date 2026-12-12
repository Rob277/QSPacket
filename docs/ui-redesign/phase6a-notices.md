# Phase 6a — Notices, before the move to the status bar

**Status:** report for the owner. No code changed. The decision taken: notices
move into the status bar, conditions stay in Attention only, and no notice that
carries an action is removed.

## 1. What shows today

Two separate things sit over the window. They are easy to confuse, and the
inventory calls both "notices".

### 1.1 The floating overlay

`MainWindow.axaml` draws `Notices.Items` as an `ItemsControl` pinned bottom-right
of the window, 56 px above the bottom edge. At most **four** cards are kept,
newest first; a fifth removes the oldest with no record. Each card shows the
sentence, its time, and these buttons:

| Card | Toggle in View → Notices | Default | Buttons |
|---|---|---|---|
| New mail | **New mail: on/off** | on | **Mailbox**, Dismiss |
| An inbound station | **An inbound station: on/off** | on | Dismiss |
| A port going down | **A port going down: on/off** | on | Dismiss |
| A forwarding run | **A forwarding run: on/off** | **off** | Dismiss |
| An assistant suggestion | **An assistant suggestion: on/off** | on | the rule's one action (**Show port**, **Show log** or **Propose change**) when it has one, then Dismiss |

Nothing else adds a card. A card is dismissed for good; the same sentence about
the same subject is held back for 20 s, and the card is gone from the list, not
from disk.

### 1.2 The banner

A border under the menu shows the worst unread note from `ConfigNotes`, with
**Show warnings** and **Dismiss**. Dismissal is stored by note id in
`qspacket.settings.json`, so it survives a restart. This is the duplicated one:
safe mode is a note and an Attention row with the same sentence.

## 2. Notices that carry an action — keep all of them

- **Mailbox** on a new-mail card: opens the mailbox.
- **Show port** on an assistant suggestion: the dashboard and that port's details.
- **Show log** on an assistant suggestion: the log window.
- **Propose change** on the `TXDELAY` rule: fills the assistant bar, and only
  Enter in that bar applies the change through the existing `CONFIRM` path. This
  is safety-relevant: the notice is the only route to that proposal.
- **Show warnings** on the banner: the Warnings table.

None of these is removed when the overlay goes. The plan is that the status-bar
list carries the same buttons on each row.

## 3. Where action feedback lives today — it is not in the overlay

A short "done" message never appears as a notice card. It appears in four other
places, and all four stay:

| Feedback | Where it shows |
|---|---|
| Configuration saved, reloaded, backup written, diagnostics written, console exported | A console line |
| Table search or CSV export | The table toolbar (`TableNotice`) |
| Traffic trace or pcap saved | The traffic toolbar (`Monitor.Notice`) |
| Setup, Statistics, Theme, port block, Applications | The owning window's own message |

**Proposal for the gap.** On the Dashboard the console is out of sight, so a
Ctrl+S there gives no visible answer. Let the status bar's summary line hold a
short confirmation for about eight seconds — "Saved to <path>", "Reloaded",
"Backup written" — then return to the node summary. One line, no new setting, no
new file, and it never replaces the chips. This is the only behaviour I would
add beyond the move itself.

## 4. What happens to the banner's notes

Today the banner is the only place in the main window for several conditions.
Each one needs a home before the banner goes.

| Note id | Severity | In Attention today | In the Warnings table | Proposal |
|---|---|---|---|---|
| `safe-mode` | Error | **Yes**, as "Safe mode is on" | Yes | Keep the Attention row. Nothing new. |
| `no-ports` | Warning | **Yes**, readiness row | Yes | Keep. |
| `no-callsign` | Error | Only through the Not configured state | Yes | Keep as it is: the Not-configured card owns it. |
| `telnet-exposed`, `snmp-exposed`, `web-status-exposed`, `rms-telnet-exposed` | Warning | **No** | Yes | New Attention row, one per note, action **Show warnings** |
| `ardop-exposed` | Warning | **No** | Yes | New Attention row, action **Show warnings** |
| `no-model` | Warning | **No** | Yes | New Attention row, action **Open Setup** (`setup:Models`) |
| `licence-db-old` | Info | **No** | Yes | Warnings table only; Info must not push a fault off the 3-row cap |
| `port-timing-<n>` | Info | **No** | Yes | Warnings table only, for the same reason |

With the cap of three this stays calm: a real fault, then a warning, then "and
N more" linked to the Warnings table, which is where every note is already
listed. Dismissal stops at that point: a condition that is still true cannot be
dismissed. `ConfigNoteStore` keeps reading the saved ids so an existing settings
file still loads, and nothing writes a new dismissal.

## 5. The Notices item in the status bar

- One item at the right of the status bar: the word **Notices** and an **unread
  count**. Hidden when the count is zero, so the bar stays quiet.
- A click, or Enter when it has focus, opens the list above the bar: the same
  cards, newest first, each with its own **Dismiss** and its own action button.
- Opening the list marks the cards read and clears the count. A new card raises
  the count again.
- The five menu toggles keep their names, their defaults and their effect on
  whether a kind is raised at all.
- The list is one element that exists from the start, which is the shape a live
  region needs (Phase 6b).

## 6. Risks to decide

1. **Four at most.** The list in the status bar can hold more than four; the
   overlay dropped the oldest silently. I propose the list keeps every card from
   this run, newest first, and the count is the real number.
2. **Reading the list by keyboard.** The list needs a key to open and close, and
   Escape must close it. I propose Enter and Escape, like the palette.
3. **Screen readers.** Nothing announces today. Phase 6b covers that, on
   Windows only.
4. **Tests.** `NoticesAndLogTests` and `NoticeSuggestionTests` read the view
   model, not the overlay, so they stay valid. A new test will check the count,
   the list, and that Dismiss clears one card only.
