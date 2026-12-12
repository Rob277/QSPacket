# Phase 7 real-node script

This is the part no headless test can prove. It needs a real computer, a real
radio and a real node. Each step gives an expected result. Write **Pass** or
**Fail** in the fourth column, and put a screenshot or a short note in the
**Evidence** column when a row fails or you are not sure.

## Before you start

These steps are not optional. A mistake here can change the live node's files
or put two builds on one radio port.

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Back up the live configuration and settings. Copy `qspacket.cfg`, the settings file beside it, `themes.json`, the mailbox store and the theme file into a dated folder outside the program folder | The backup folder holds every file, and the live folder is unchanged | | |
| Copy the same files into a separate folder for this test, for example `C:\qspacket-trial\` | The test folder has its own `qspacket.cfg`. The live files are not touched again | | |
| Record the commit hash, the build date and the sign-in name of **both** builds under test | The table below is filled in | | |
| Close the old build before the new build opens a radio or audio port | Only one build holds a serial port or a sound device at a time | | |

> **One build owns the ports.** Two builds must never hold the same serial or
> audio ports at once. They will fight for the device, and neither result means
> anything. When you compare, use one build at a time, or give the test build
> ports that the live node does not use.

| | |
|---|---|
| New build commit | |
| New build date | |
| Old build commit | |
| Old build date | |
| Radio and interface | |
| Operator, machine and date | |
| Backup folder | |

### Build and launch this branch beside the installed build

1. Build the branch to its own output folder, so the installed build keeps its
   files:

   ```bash
   export PATH="$HOME/.dotnet:$PATH"
   dotnet build src/QSPacket.App/QSPacket.App.csproj -c Release -o "$HOME/qspacket-new"
   ```

2. Start it on the **copy** of the configuration:

   ```bash
   "$HOME/qspacket-new/QSPacket.exe" --config "C:\qspacket-trial\qspacket.cfg"
   ```

   On Linux the binary has no `.exe`:

   ```bash
   "$HOME/qspacket-new/QSPacket" --config "/home/you/qspacket-trial/qspacket.cfg"
   ```

   `--config <path>` and `--config=<path>` are the same. Everything the node
   writes (settings, themes, mailbox) sits beside that file, so the copy and its
   neighbours are the only files the test build writes.

   **Where the settings live.** `qspacket.settings.json` (window layout, palette
   and notes) and `themes.json` (the saved theme shelf) sit beside the
   configuration file, not in the program folder. With `--config` they live in
   the copy's folder, so the test build and the installed build do **not** share
   them. The cross-build test in §7 copies those two files between the folders
   on purpose. If you point `--config` at the live folder, both builds would
   share them: do not do that.

3. Start the installed build as usual, but not at the same time on the same
   ports. Close one before you start the other.

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Run `QSPacket.exe --config <copy>` | The window opens on the copied configuration, with the copied call sign and ports | | |
| Check the title and the Setup page against the copy | The values are the copy's, not the live node's | | |
| Close the test build and start the installed build | The installed build opens its own files, unchanged | | |

### Rollback

Do this if the new build misbehaves.

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Close the new build | No new-build process is left in Task Manager | | |
| Restore the backup over the live configuration, settings and mailbox | The files are the ones from before the test | | |
| Start the installed build | It runs on the restored files, exactly as before the test | | |
| Delete or keep the test folder, as you prefer | The test copy cannot be started by mistake later | | |

## 1. First run

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Start the new build with no settings file in a clean folder | Setup opens, or the Dashboard says the node is not configured, with one clear action | | |
| Start it with the copied configuration | Dashboard opens, the call and alias are right, and the node is not running yet | | |
| Read the status bar with nothing running | It says not configured or stopped, with zero nodes, links and heard. Nothing claims the node is up | | |

## 2. A running node

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Start the node | The badge says Running, the status bar changes, and the Dashboard counts update | | |
| Watch the ports for one minute | Each port has its marker, state word and rate. The rates move at most once a second | | |
| Leave it running for ten minutes | No window hangs, no CPU runaway, and the console keeps its place when you are scrolled up | | |

## 3. Ports up and a fault

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Confirm each port is up | The card says Up with a green marker and the right speed | | |
| Unplug one radio or sound device | The card goes to Fault or Down, gives the reason in a sentence, and Try again appears | | |
| Plug it back and press **Try again** | The port opens again, or the card says why it did not. Nothing else on the page moves | | |
| Start the node with no ports configured | Attention says no ports are configured, with one action to open Setup → Ports | | |

## 4. Safe mode

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Start the node in safe mode | The badge adds `· Safe mode`, and a warning row explains it | | |
| Look at the ports and services in safe mode | They show what safe mode allows, with no card claiming a port is up when it is not | | |

## 5. An incoming connection, mail and forwarding

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Let another station connect to the node | A notice appears in the status-bar list and a line appears in the console. The workspace does **not** change and the keyboard does **not** move | | |
| Send mail to the node from the other station | The mailbox count rises, the Notices count rises, and the item's accessible name carries the count | | |
| Open the Notices list and press its Mailbox button | The mailbox opens on the new message. The notice can be dismissed | | |
| Run a forwarding turn to a peer | The Forwarding window shows the peer and its last attempt, and the node keeps running | | |

## 6. Saving, reloading and backup

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Save a setting from Setup | The status bar says it was saved, and the file on disk changes | | |
| Reload the configuration | The status bar says it was reloaded, and the page shows the reloaded value | | |
| Run a backup | The status bar says where the backup went, and the file exists | | |
| Make a save fail (point the config at a read-only folder) | The status bar says it failed and why. Nothing claims success | | |

## 7. Settings file across both builds

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Back up `qspacket.settings.json` and `themes.json` in both folders, then save a copied setting with the new build | The new build writes `qspacket.settings.json` in the copy folder. The live folder is unchanged | | |
| Copy the new build's `qspacket.settings.json` (and `themes.json`) into the old build's folder, then start the old build on `main` | The old build starts and its Setup and colours show the same values | | |
| Change a setting in the old build, copy its `qspacket.settings.json` back into the copy folder, then start the new build | The new build starts and shows the old build's values | | |
| Check the file by eye | The directives are the ones the old build writes. No new key was added for this work | | |

## 8. A real display at 125% and 150%

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Set Windows scaling to 125% and restart the test build | Menus, dialogs and tables are sharp. No text is cut and no control is off the window | | |
| Repeat at 150% | The smallest window is the design size times the text scale, and the Dashboard stacks below 900 layout units | | |
| Open Setup, Setup Wizard, Log, Mailbox, Map, Statistics and About at 150% | Every window fits its content, and no button sits outside its edge | | |

## 9. Keyboard only

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Put the mouse aside for the whole pass | Every task below is reachable | | |
| Tab through Dashboard, Console and Network | The order follows the page. Every button, field, drop-down, tick box and radio button shows the focus ring | | |
| Reach a Network table with Tab, then use the arrow keys | The grid shows the focus ring, the selected row moves, takes the selection shade, and shows the bar at its leading edge | | |
| Press Enter on the Notices item, Tab through it, press Escape | The list opens, walks its buttons, closes, and gives the keyboard back to the item | | |
| Open Setup, the Setup Wizard and Log from the keyboard | Each opens, and each can be closed without the mouse | | |
| Switch workspace with Ctrl+1, Ctrl+2 and Ctrl+3 | Each switches. A digit typed into a field stays text | | |

## 10. NVDA and Narrator

Do this section once with NVDA and once with Narrator.

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Read the window once with the reader | The reader names the window and the main page | | |
| Start the node, then bring a port up and down | The state change is spoken once. Ticking counters stay silent | | |
| Let a station connect, and let mail arrive | The incoming session and the new notice are spoken once each | | |
| Move with Tab through each control | Every control has a name that says what it does | | |
| **Silence check:** wait ten seconds with nothing changing | The reader says nothing on its own | | |
| **Speech check:** change a port state | The reader speaks the change, not the whole page | | |
| If the reader stays silent | Note it here first. Then try the larger element or full opacity, as `QSPacket-Unified-Redesign-v2.md` §Phase 7 says | | |

## 11. Linux

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Run the build on Linux with the copied configuration | It starts, and the Dashboard looks as it does on Windows | | |
| Open each tool window and click its sidebar row twice | One window, brought to the front | | |
| Use the Notices list by hand | Escape closes it, Tab walks it, a click outside closes it | | |
| Check the focus ring and the selected row in Paper | Both are visible on a light page | | |

## 12. All seven presets by eye

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Look at Default, Midnight, Amber, Phosphor, Night, Shack and Paper | Every page is readable: text, field edges, panels, markers, the focus ring and the selected row | | |
| Check Paper in a bright room | The page is warm white, not glaring, and the ink is dark | | |
| Check Night in a dark room | Red light only, and a healthy marker stays apart from a fault | | |
| Check that a fault is told apart by shape and word in every preset | Colour only agrees with the state; it never carries it alone | | |

## 13. Rows the spec calls out by name

These are the manual rows in `QSPacket-Unified-Redesign-v2.md` §11 and
`control-inventory.md`. The steps above repeat some of them; this table is the
list the owner signs off.

| Step | Expected result | Pass/Fail | Evidence |
|---|---|---|---|
| Open Log from the sidebar, switch to the Dashboard, then click **Log ↗** again | One Log window, in front after the second click. No second window on the task bar. Repeat for Forwarding, Statistics, Map, Setup and About | | |
| With the BBS running and a session open, open **Mailbox ↗**, switch away, open it again | One mailbox window, in front after the second click. With the BBS off, the click says the mailbox is not open and no window appears | | |
| Open the Notices list, press **Propose change** on a suggestion, and read the assistant bar above the command box | The bar shows the exact change, here a `TXDELAY` value, and nothing is written yet. Enter or a typed `CONFIRM` writes it once. **Do NOT confirm on a live radio unless you intend to change the node** | | |
| NVDA silence and speech | Silence while nothing changes; speech for a state change (see §10) | | |
| Notices list by hand | Escape closes it, Tab walks it, a click outside closes it, and Enter returns the keyboard | | |
| Linux run | The build starts, the windows come to the front, and the list above holds (see §11) | | |

## 14. Ready to merge

Mark this gate only when every line above is Pass or has a written reason.

| Condition | Pass/Fail | Evidence |
|---|---|---|
| Every step in this script is Pass, or has a reason written in Evidence | | |
| The gate is green: build, Core and App suites, one after the other. A failure is acceptable **only** if it is a named entry in `known-flakes.md` **and** it passes on the rerun. Any new or unnamed failure blocks the merge | | |
| The branch is rebased onto the current `main`, and the trial rebase showed no surprise | | |
| `main` has no new guided-setup commit touching this branch's files since the rebase | | |
| The inventory has no row pending except the manual checks this script covers | | |
| The old build and the new build read each other's settings file | | |
| The owner has read this script's result and agrees to merge | | |
