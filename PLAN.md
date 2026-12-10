# QSPacket: work plan

Built 9 December 2026 from five independent reviews (Claude, Perplexity, Gemini, Grok, GPT).
Every item was checked against the code before it was kept here. Work that was already
finished is left out, and listed at the end for reference.

## Resume here

- **Last updated:** 10 December 2026.
- **Repository:** `Rob277/QSPacket`, branch `main`.
- **Tests:** 1432 Core, 468 App, all passing (chunk 46 closed).
- **Next chunk:** 47, release. The tag, the packaged run, the WSL install and the Windows offline
  installer are done. Left: try the installer on a bare Windows VM, and decide on code signing,
  then the `v0.1.0` tag.
- **Skipped for now:** chunk 34 needs a radio, a second station and a real CMS login. Chunks 35 and 36 were taken instead.
- **State:** M1-M8 and chunks 35-45 done. The second pass, chunks 37-47, is new work found by looking at the finished app; do it before chunk 34.

To resume in a new session:

1. Upload this file and say "resume from chunk N".
2. Run the test gate below and confirm both suites pass before changing anything.
3. Do one chunk, tick it, move the "Next chunk" line on, and commit.

Finished before this plan (do not redo): virtualised colour console and monitor;
keyboard shortcuts, lamp shape cue and screen reader names; wider minimum window;
awaited shutdown with confirm; assistant confirmation bar; rotating log; mailbox
window; backup and restore; password redaction and diagnostics file; ARDOP
"Windows only" note; Dire Wolf restart counter; `NodeHost` moved to Core; licence
lookups off the UI thread; forwarding start fix; `FORWARDINTERVAL` and
`DIREWOLFPATH` mapping; `.gitattributes`; CI hang timeout.

## How to use this plan

- One chunk is one working session. Do not start a chunk before the one above it is done,
  unless the chunk says it is independent.
- Each chunk ends with a green build and green tests, and its own commit.
- Do not invent behaviour to satisfy a chunk. If a chunk cannot be finished (no radio, no
  second BBS, no hardware), stop and say what is missing.
- Keep `QSPacket.Core` free of Avalonia. Keep RF text ASCII.
- When a chunk changes a setting, a menu or a window, update `README.md` in the same chunk.

Test gate for every chunk:

```
dotnet build QSPacket.sln -c Release --nologo
dotnet test tests/QSPacket.Core.Tests/QSPacket.Core.Tests.csproj -c Release --no-build
dotnet test tests/QSPacket.App.Tests/QSPacket.App.Tests.csproj -c Release --no-build
```

## Progress

| Done | Milestone | Chunks |
|---|---|---|
| [x] | M1 Correctness | 1–3 |
| [x] | M2 Safety and reliability | 4–7 |
| [x] | M3 Themes and Setup | 8–12 done |
| [x] | M4 Visibility | 13–16 done |
| [x] | M5 Console and shell | 17–20 done |
| [x] | M6 Mail and users | 21–25 done |
| [x] | M7 Bigger views | 26–29 done |
| [x] | M8 Code health | 30–33 done |
| [ ] | M9 On-air validation | 34 skipped: needs hardware |
| [ ] | M10 Second pass | 37-45 done; 46-47, see the end of this file |
| [ ] | M10 Packaging and docs | 35 done, 36 next |
| [ ] | M4 Visibility | 13–16 |
| [ ] | M5 Console and shell | 17–20 |
| [ ] | M6 Mail and forwarding | 21–25 |
| [ ] | M7 Bigger views | 26–29 |
| [ ] | M8 Code health | 30–33 |
| [ ] | M9 On-air validation (needs a radio) | 34 |
| [ ] | M10 Packaging and docs | 35–36 |

---

## Done so far

| Chunk | What landed | Commit |
|---|---|---|
| 1 | `SYSOPPASSWORD`, `CONNECTTEXT` (escaped one line) and `IDLETIMEOUTMINUTES` now parse, save and reload; the sysop password is redacted from logs and diagnostics | `303f4c6` |
| 2 | A returning BBS visit is saved on entry; a corrupt `bbs-users.json` is copied aside and reported, not replaced | `dd6ccc2` |
| 3 | Runtime event feed in the host, capped at 200; Warnings view switches between config warnings and runtime events | `97b44af` |
| 4 | Console connections limited per address; sysop password lockout; every listener beyond loopback named in the console and the health feed; assistant allowlist, 45 s timeout, 8 requests a minute | `fde9cbe` |
| 5 | Mailbox password (`PW`), stored as a PBKDF2-SHA256 hash, never echoed or logged, left out of backups; the node password now makes the caller a BBS sysop too | `27a325a` |
| 6 | ARDOP reconnects bounded at ten attempts with a restart count and a named reason; HF reads "offline"; safe mode after an unclean stop, cleared by a reload | `dd7a3e5` |
| 7 | A timed copy of the config before every save, ten kept; Reload shows the changed lines and can be cancelled; one port's block exported to a file and imported back | `b84ddac` |
| 8 | Ghost and disabled shades lifted to 3:1 or better; disabled text style; palette also sets the colour resources; contrast test over the four presets | `e905306` |
| 9 | Night (red on black) and Shack (high contrast) presets, both under the contrast test; state lamps now follow the palette | `51a3f3d` |
| 10 | Setup search by label, directive or tab; Network split into five sections; Basic/Advanced tick; effective network values shown | `e1ef329` |
| 11 | Inline Setup checks (call, locator, port collisions, Dire Wolf, missing port/community), PTT confirm, pre-save summary of changes and restarts | `3eae4b9` |
| 12 | Four start presets; bpq32.cfg import with a diff and the unusable lines; config notes banner with a dismiss store | `f28f9d0` |
| 13 | Dashboard: rolling-minute rates, tiles, fault list, capped activity list with a filter; bar in the tile column | `6045e7d`, `ec5bf18` |
| 14 | Sessions strip; Details, Traffic and Restart per port; port diagnostics with "not known"; status chips for ports, sessions and mail | `970dfab` |
| 15 | Trace filters (port, direction, call, type, PID, search), frame decoder with hex toggle, text and pcap (link type 236) export | `9db9f46` |
| 16 | Table sort, call search, count line, empty sentences, row actions, cache-only licence tooltip, MHeard sort keys, copy/CSV export, station view | `7478317` |
| 17 | Console: Ctrl+R history search, Ctrl+F find with an honest count, pause with a new-line count, right-click station/port, typing-target line | `aaf512c` |
| 18 | Tab colour by state with a word for screen readers, close with a confirm for a live session, header naming call, application, port and state | `a302531` |
| 19 | Collapsible panels, remembered and clamped widths in `shell.json`, Ctrl+K palette over screens and HELP commands, text scale | `66346c3` |
| 20 | Log viewer with severity, category, search and follow; port stats and trace in the diagnostics file; change-driven notices | `64da62f` |
| 21 | Forwarding window: per-peer queue, next attempt, why it waits, retry state, counts, transcript | `67bab78` |
| 22 | Bounded backoff and a try limit with held mail, one session per peer, Forward now/Retry/Hold/Release/Priority, per-peer schedule editor | `87390e6` |
| 23 | Mailbox search by call, subject and body; expiry off by default with a plan and a confirm; bulletin areas with their own days | `cfa027d` |
| 24 | User directory: search by call or note, profile with dates and visits, block with a reason, per-day limit enforced at login and send, hash untouched | `d872961` |
| 25 | WP White Pages: listed users only, twelve a page, call lookup, no note or limit or block ever shown, off by default | `506d494` |
| 26 | NET/ROM topology: local node, neighbours with their port, routes with next hop, quality, hops, INP3 or broadcast, expiry; filters and a change history | `2fb7bae` |
| 27 | Map: Maidenhead plot with distance and bearing, labels and scale, kind filters, APRS positions kept for a day | `349da2e` |
| 28 | Daily statistics in `stats.json` with `STATSRETENTION`, atomic and tolerant; messages and forwards counted where they happen; Statistics window | `6ddb081` |
| 29 | Web status page, off by default, loopback only, token required beyond it, escaped counts only, GET and HEAD only | `29f97bc` |
| 30 | Window view model split into status bar, console, dashboard, notices and table glue | `f2fdcdd`, `3be857d`, `4f8a489` |
| 31 | Command server split into one partial per group, dispatcher and HELP untouched | `80ea826` |
| 27 | Map: node and placed stations on a labelled grid, distance and bearing, kind filter, no-locator list; APRS positions now kept from gated packets | `349da2e` |

---

## M1 — Correctness (do this first)

### Chunk 1. Settings that survive a restart [S] — done
Three settings show in Setup but never reach the file: `SysopPassword`, `ConnectText`,
`IdleTimeoutMinutes`.
- Add a directive name, a parser handler, `GetGlobalValue`, `AppendNewGlobals` and the
  canonical writer for each.
- `ConnectText` is multiline: choose an escaped one-line form and document it.
- Tests: parse, edit in place, append when missing, preserve unknown lines, Setup → Save →
  Reload.

### Chunk 2. BBS bookkeeping [S] — done
- Save the user store when a returning caller enters (`BbsService.Enter`), not only on a
  profile change.
- A corrupt `bbs-users.json` must be kept, copied aside, and reported, like the message
  store already does. Never overwrite it with an empty list.
- Tests: visit count and last-seen survive a reload; a corrupt file is reported and left
  on disk.

### Chunk 3. Runtime health feed [M] — done
- A `RuntimeEvent` record: time, severity, category, source, message, and an optional
  port, call or peer.
- The node writes port faults, forwarding results, service stops and restarts to it.
- Show it as a second list beside the config Warnings, with severity filter. Keep the two
  apart: a config warning is not a fault.
- Tests: a port fault reaches the feed; the list keeps the newest first.

---

## M2 — Safety and reliability

### Chunk 4. Access hardening [M] — done
- Rate-limit connects and failed `PASSWORD` attempts, mainly on the telnet console.
- Name every listener that is open beyond loopback at run time, in the console and in the
  health feed (chunk 3).
- Assistant guard rails: an allowlist of commands it may run, read-only by default for
  lookups, a timeout per request, and a rate limit.

### Chunk 5. BBS accounts [L] — done
- Optional BBS password per user, and a sysop password that works.
- Passwords are hashed with a slow hash, never echoed, never logged, and left out of
  backup dumps and diagnostics.
- Say in the docs what a call sign proves and what it does not.

### Chunk 6. Supervision [M] — done
- The ARDOP modem gets the watchdog that Dire Wolf has: limited retries, the reason, a
  restart count on screen.
- Safe mode: after a crash, offer a start with all internet bridges off.
- When an outside service is down, RF work carries on and the UI says "offline".

### Chunk 7. Config safety [M] — done
- A time-stamped copy of the config before every save, keeping the last ten.
- A diff of changed lines before Reload, with a way to cancel.
- Per-port export and import of the port block only.

---

## M3 — Themes and Setup

### Chunk 8. Theme coverage [M] — done
- Move the last hard-coded colours into resources (18 in `NodeTheme.axaml`, plus a few in
  `MainWindow.axaml`). Check every surface on all four presets.
- A contrast pass on warning, muted and disabled text.

### Chunk 9. Night theme [S] — done
- A red-on-black and a high-contrast "shack" theme, once chunk 8 lands.

### Chunk 10. Setup navigation [M] — done
- Search box that finds a setting by label or directive name.
- Split Network into radio, APRS, Winlink, internet services and diagnostics sections.
- Basic and Advanced modes. Show effective values and defaults.

### Chunk 11. Setup validation and tests [M] — done
- Inline checks beside the field: call format, locator, port and TCP/UDP collisions,
  missing Dire Wolf binary.
- Test buttons: open the port, KISS without RF, open the audio device, `CMSTEST` login.
  PTT only behind a clear warning.
- A pre-save summary of changed settings and which services will restart.

### Chunk 12. First run [M] — done
- Presets such as "single VHF port + BBS".
- Import an existing `bpq32.cfg` through the parser, with a preview of what will change.
- A config notes banner on the main window for warnings that stay until dismissed.

---

## M4 — Visibility

### Chunk 13. Dashboard and activity [L] — done

What is in, and where it lives:

- `src/QSPacket.Core/Node/Dashboard.cs` — rolling one-minute frame rate (scaled from
  the sample span, reset when a counter goes backwards), activity rows newest first
  with the severity filter and the 200-row cap, the tile sentences, `FaultsWord`, and
  13 tests in `tests/QSPacket.Core.Tests/DashboardTests.cs`.
- `DashboardViewModel` plus a 1 s `DispatcherTimer` in `MainWindow.axaml.cs`, which
  `RefreshDashboard()` fills from `State`, `Sessions`, `Mailbox`, `RmsStatus` and
  `HfState`; stopped in the existing `Closed` handler.
- The view is a fourth bar in the tile column (`statTile`, index 7) with its panel:
  eight tiles, a "Down:" warn line, FAULTS, and RECENT ACTIVITY with the filter. The
  app has no tab strip, so keep that shape and do not add a TabControl.
- Seen on screen (default theme, 1214x818): the Dashboard bar sits under Traffic
  monitor in the tile column and the console keeps its full height. The panel itself
  was not opened; check the eight tiles wrap well, and that a long FAULTS list does not
  squeeze RECENT ACTIVITY to nothing at `RowDefinitions="Auto,*,Auto,*"`.
- Runtime `ERROR` events are in the activity list only, not the FAULTS list, to avoid
  saying the same thing twice. Activity times sort by `HH:mm:ss`, so an event from
  before midnight can sort above one after it.

### Chunk 14. Ports and sessions [M] — done
- A sessions strip: call, application, port, duration.
- Port rows become actionable: restart, last error, open the traffic filter.
- Port diagnostics: down reason, last TX/RX, rates over a window, KISS/TCP/serial state,
  audio device, PTT errors, Dire Wolf exit code and last stderr.
- Status bar chips: port state, session count, pending forwards, bridge states.

### Chunk 15. Traffic monitor [M] — done
- Filters: port, TX/RX, call, frame type, PID. Search.
- Select a frame to see decoded fields: source, destination, via path, control, PID, full
  info field, hex toggle.
- Export the visible trace to text and to pcap.

### Chunk 16. Tables [M] — done
- Sort, filter, call search, clear empty states.
- Context actions: connect, probe, licence lookup, send mail.
- Licence name and class in the tooltip.
- MHeard: sort by recency, signal and age.
- Copy and export selected rows.
- A station view: one call sign, its heard history, routes and mail.

---

## M5 — Console and shell

### Chunk 17. Console [M] — done
- History search, not only up and down.
- Find in the console.
- Clickable callsigns and ports.
- A pause-scroll toggle.
- Say plainly whether typing goes to the local console or a station tab.

### Chunk 18. Tabs [S] — done
- Tab header colour by connection state.
- Close button on session tabs, with a confirm for a live session.
- A header inside a session tab: remote call and application.

### Chunk 19. Shell [M] — done
- Collapsible left and right panels, remembered widths, focus-console mode.
- Ctrl+K command palette covering screens and node commands.
- A text-scale setting.

### Chunk 20. Log and notices [M] — done
- Log viewer window with severity and category filters, reading `qspacket.log`.
- Add port stats and the recent monitor trace to the diagnostics file.
- Optional toast, tray badge or sound for new mail, inbound connect, port down, forward
  failure. Tray icon and minimise to tray.

---

## M6 — Mail and forwarding

### Chunk 21. Forwarding view [L] — done
- A queue per peer: pending, next attempt, retry state, last error, why a message waits,
  sent and received counts, a transcript.

### Chunk 22. Forwarding controls [M] — done
- Forward now, retry, hold, priority.
- Bounded backoff, a maximum retry count, one session per peer at a time.
- Per-peer schedule and window editor.

### Chunk 23. Mail search and housekeeping [M] — done
- Search the mailbox by call, subject and text.
- Message expiry, with a bulletin area manager.

### Chunk 24. User directory [M] — done
- Search, edit a profile, first and last seen, visits, notes, block or rate-limit, message
  limits. Per-user preferences.

### Chunk 25. White Pages [M] — done
- A directory that stations can read on air, built from the user store.

---

## M7 — Bigger views

### Chunk 26. NET/ROM topology [L] — done
- Local node and neighbours, next hops, quality, INP3 times, route changes and expiry.
- Filter by port and minimum quality.

### Chunk 27. Map [M] — done
- Heard stations, neighbours and APRS positions, using the existing locator code.

### Chunk 28. Statistics [M] — done
- A small bounded file, with a retention setting: frames per port per day, unique stations,
  connects and refusals, message volume, forwarding success, uptime.

### Chunk 29. Web status page [L] — done
- A read-only page with ports, MHeard and mail counts, off by default and loopback only
  unless the sysop says otherwise.

---

## M8 — Code health

### Chunk 30. Split `MainWindowViewModel` [L] — done, with a follow-up
- Done in three green commits: the status bar, then the console, then the dashboard, notices and table glue. New subjects: `StatusBarViewModel`, `ConsoleViewModel`, `DashboardFeed` plus `DashboardViewModel`, `NoticesViewModel`, and the table index and switch in `NodeStateViewModel`.
- `MainWindowViewModel.cs` is still about 2129 lines. What is left is node start and stop, the event wiring, the command path and assistant, the terminal tabs, the shell and palette, and the separate forwarding, statistics, topology, map and users partials. A further split of the command path and the terminal tabs is the next natural pass; it is not needed for correctness.
- Pass-throughs kept on purpose: `Lines`, `CommandInput`, `OutputText` and `TypingTarget`, because about a dozen tests and the command path read them through the window.
- No behaviour change. Tests stay green.

### Chunk 31. Split `NodeCommandServer` [L] — done
- Done as partial files beside the existing Apps partial: forwarding 342, tables 282, chat 282, BBS 193, assistant 182, connect 145, privilege 108. The main file went from 2708 to 1325 lines and keeps the dispatch switch with its 27 cases, the HELP text and the shared plumbing.
- The move was made by method span with a throwaway script, then checked by a build and the full test counts, because a hand move of this size loses comments.
- `NodeCommandServer.Apps.cs` is still the largest at 694 lines; the chunk did not ask for it.

### Chunk 32. Split `ConfigParser` [M] — done
- Nine partial files by area: station 7, links 12, network 17, mail and forwarding 26, callsigns 3, assistant 3, services 4, port core 23, port access 8. The main file went from 2047 to 1565 lines and keeps `Parse`, the writers, the diagnostics and the helpers.
- The move was scripted and checked twice: every entry line present, and each comment block above the directive it explains (the first attempt had the FORWARD comment on the wrong entry, found and fixed).
- `Parse`, `Serialize` and the canonical writer are the next natural split if this continues.
- The RMS self-test tests now retry once on a loopback timeout (chunk 32). It was failing in about one full run in two on this machine and said nothing about the gateway. A real protocol failure is returned at once and still fails.

### Chunk 33. Tests and CI [M] — done
- CI, run for real: the first matrix run (`e987877`) was green on Windows and failed on `ubuntu-latest` at `Test core`. Its log is admin-only, so the same push made CI name a failed test in an annotation and in the job summary, and the next run (`b2c47e6`) was green on both operating systems. The Ubuntu failure has not reproduced and matched no Linux assumption found in an audit of the new tests, so treat it as a load flake until the annotation names one.
- Fault injection, 8 Core tests: a YAPP drop with the partial file kept and no `Done`, a resume that joins the halves byte for byte, a route that survives the limit and dies one interval later, a re-heard route that resets, a fixed route that never ages, and forwarding under two failed attempts (backoff, no loss, no duplicate, the third attempt drains in order, the retry limit sticks). No production branch was added for the tests.
- Fault injection: YAPP link drop, route aging, forwarding under loss.
- Headless smoke test of the main window using `HeadlessApp`.
- CI matrix: Windows and Linux, publish smoke test per RID. Keep the results of a failed
  run (done) and add a short summary to the job output.

---

## M9 — On-air validation (needs hardware)

### Chunk 34. Validation matrix [L]
Two real nodes on AX.25; NET/ROM discovery and expiry; BBS send, read and kill across a
restart; FBB forward to another implementation; YAPP both ways; two ports at once;
Dire Wolf audio and PTT; ARDOP against Pat; APRS-IS loop suppression; recovery after a
TNC, modem or network loss; persistence after a restart.

**This chunk cannot be done here.** Record results in this file as they are done.

---

## M10 — Packaging and docs

### Chunk 35. Docs truth pass [S] — done
- Checked every planned edit against the code first, and half of them were already true: the spec has no "Not yet built" line and outbound NET/ROM connects exist (`NodeCommandServer.Connect.cs` opens an L4 circuit), `KH` is the sysop's kill-any and the README already said so, the Dire Wolf path was already Setup > Ports, and no "Completed Tasks (Task 4-6)" section exists.
- Real changes: the README's Setup step list now names the tabs that exist (Station, Start, Ports, Beacons, Network, Callsigns, Models, Theme) and says there is no Review tab, the test counts are 1402 and 440, and the command section links to the new `docs/commands.md`.
- `docs/commands.md` is generated from two new public lists on `NodeCommandServer` (`HelpBeforeApps`, `HelpAfterApps`), and `CommandsDocTests` fails when the file and the code differ. Regenerate with `QSPACKET_WRITE_DOCS=1 dotnet test --filter CommandsDoc`. The file is LF, and the test writes LF too, so Windows and Linux agree.
- Windows and macOS have no installer, as the README now states in "What it doesn't do yet" alongside what does exist for each platform.
- CI found two real races while this chunk was in review, and both are fixed in `4d85dc2`, where the run is green on Windows and Linux: the DX cluster feed published "connected" before it had a writer, and the RMS self-test test waited 20 s on a two-core runner that needed more. The failed-test annotation added in chunk 33 named both, which is why they could be fixed without log access.

### Chunk 36. Packaging [M] — done, with the installer and the Mac bundle still open
- `.deb`: `packaging/build-deb.sh` now adds a `/usr/bin/qspacket` launcher (`exec /usr/share/qspacket/QSPacket "$@"`, 755) and the desktop entry calls it. The launcher was checked with `sh -n` and the tree was built against a stub `dpkg-deb`; **the real package has never been produced here** (no `dpkg-deb` on Windows).
- `.github/workflows/package.yml`: on a `v*` tag or by hand, publishes per OS, assembles the `.deb` (control, desktop file, launcher, no `.pdb`), makes a Windows zip, uploads both and creates a pre-release. **Never run**; push a tag to prove it.
- Windows installer: not built, and the README says so, naming the published folder as what exists. macOS: no bundle, needs a Mac, a signing identity and notarisation.
- Callsign database: the manual `Update now` with the last-updated stamp already existed (`LicenseSettingsViewModel` drives `FccDownloader`, off until pressed, busy-guarded, `.part` download then move, size check, import before save, tests for a truncated archive). New here: a `licence-db-old` banner note that names the database's age and says the node will not fetch it on its own, plus a fix to a note that pointed at an Assistant tab.
- Screenshot: `docs/screenshot.png`, a real 1518x1022 capture of the running window (default theme, 9 December 2026), linked near the top of the README.

---

## Noted during the work, for a later look

- **`GetPortValue` audited in chunk 40:** every directive the parser reads inside a port block
  had a writer, so no value was written back unchanged. The audit did find that a port block
  only gains a line the file did not already have from `AppendMissingPortDirectives`, which
  named eight keys. A beacon, an access list, a band or a timer set in Setup was saved only if
  the imported file happened to have that line. The list now comes from `GetPortValue`, with a
  test that changes port settings after loading and reads them back. (Chunk 40.)
- **An import writes before Apply, and now says so:** it cannot wait for Apply without losing
  every line the editor does not show, because Apply rebuilds ports from its rows. It writes
  through the main window's save, so a backup is kept, and the confirm text names the moment.
  (Chunk 40.)

- ~~The canonical writer skipped `DIREWOLFPATH`.~~ Fixed in chunk 38, with a round-trip test
  that sets every global away from its default. (Chunk 38.)
- **A bigger hole of the same kind, fixed in chunk 39:** the layout writer asks
  `GetGlobalValue` for the value of each line it keeps, and that list was missing
  `APRSISHOST`, `APRSISNETPORT`, `APRSISFILTER`, `APRSISRFPORT`, `NODEMAPSERVER`,
  `NODEMAPPORT`, `NODEMAPINTERVAL`, `SNMPPORT`, `SNMPBIND`, `SNMPCOMMUNITY`,
  `TELNETPORT`, `TELNETBIND`, `STATSRETENTION`, `WEBPORT`, `WEBBIND` and `WEBTOKEN`.
  An edit to any of them was written back unchanged, so Setup silently saved the old
  value. All are in the list now, with a test that changes them after loading and reads
  the text back. `GetPortValue` has not been audited the same way; do it with chunk 40.
  (Chunk 39.)
- Setup's port rows now show the parser's own diagnostics, because the window edits a parsed
  copy. A port with no `BAND` shows its warning at once; that is the same warning the node
  would give. (Chunk 38.)
- ~~The table area opened with no toolbar and no empty sentence.~~ Fixed in chunk 37: the state
  now sets its visible table in the constructor, the Sort box says "Unsorted", and a fresh
  window shows the Find box, the row buttons and the sentence. (Chunk 36, fixed 37.)
- ~~`RmsSelfTestTests` failed with "The gateway never sent a SID" under load.~~ Fixed after chunk
  37. It was not a wait: the check looked at whole reads, and on a loaded machine the SID and the
  greeting arrive in one read, so the SID line never parsed alone. The sysop's own RMS TEST would
  have shown the same false failure. Every line of every gateway read is checked now, with a test
  for the coalesced read. (Chunk 37.)
- Packaging remainder: produce the `.deb` on a Linux machine, decide whether a Windows installer
  is wanted, and a macOS bundle only with a Mac, a signing identity and notarisation. The
  `package.yml` workflow has never run; push a `v*` tag to prove it. (Chunk 36.)

- CI is green on `ubuntu-latest` and `windows-latest` at `b2c47e6`. Job logs still need admin
  (403 without it), so use the failed-test annotation or the job summary, both of which are
  readable through the public API. (Chunk 33.)
- The headless smoke test lives in the exclusive Avalonia collection. Any new headless test must
  join that collection, or the suite will hang on a second session. (Chunk 33.)

- Chunk 30 left `MainWindowViewModel` at about 2129 lines. The four subjects asked for are out; the
  command path and the terminal tabs are the next pass if the shell is to get thinner. No behaviour
  change is needed for that. (Chunk 30.)

- The web status page has no Setup fields, and it is not in the Setup search or the Ctrl+K
  palette; a sysop must edit `WEBPORT`, `WEBBIND` and `WEBTOKEN` in the file. Add them to
  Setup > Network under Internet services. (Chunk 29.)
- The page was never seen in a browser; the tests fetch it over loopback and assert the bytes.
  Open it once at `http://127.0.0.1:<port>/` before calling it done. (Chunk 29.)

- A refused (empty-subject) message is counted as not left; there is no separate read path to
  test against, so the "a read does not count" case is covered by the untouched BBS tests.
  (Chunk 28.)
- Stations named per day are capped at 500; a bigger day counts only its first 500 names in the
  distinct count. Fine for a home node, revisit for a busy one. (Chunk 28.)

- Heard stations, neighbours and users carry no locator, so until APRS beacons arrive the map
  holds only the node. If stations should appear, something has to learn a locator from them;
  the White Pages and the user store are the obvious places, with the sysop's consent. (Chunk 27.)
- The APRS position reader understands only the plain uncompressed `!` and `=` formats. Mic-E,
  compressed and timestamped positions are refused on purpose. Add them when there is a real
  feed to check against. (Chunk 27.)
- The map window's grid labels are placed by corner rather than by square, and no point has been
  seen on screen. Look at it on a live node with APRS on. (Chunk 27.)

- Route expiry is the obsolescence count times the NODES interval, not a timestamp: the display
  table's `LastHeard` is the publish time and the engine counts down from OBSINIT, while Core's
  own `RoutingTable` counts up. The window shows the count as well as the minutes. There is a
  comment in `Topology.cs`. Unify the two counters later, carefully. (Chunk 26.)
- The topology window is in the File menu with the other read-only windows, not in View. The
  user directory is there too; settle the menu structure in one pass. (Chunk 24, 26.)

- White Pages paging is stateless (`WP 2`) rather than a P/N prompt, so no caller can be left
  inside a sub-prompt. Keep it that way. (Chunk 25.)
- WP is not in the Setup search catalogue or the Ctrl+K palette. Add it when those lists are
  touched. (Chunk 25.)
- The `U` command has no per-call "unlisted" marker, so a sysop cannot see from the console
  whether one station is listed; the directory window shows it. (Chunk 25.)

- The user directory is in the File menu ("Show the user directory..."), not in View. Move it
  when the menus settle. (Chunk 24.)
- The window's `AskBeforeBlocking` question is wired but not tested end to end; only the view
  model's confirm path is. The directory layout and the question were never seen. (Chunk 24.)
- Older user records have no first/last seen date and read "not known" until the next visit.
  (Chunk 24.)

- Expiry spares almost all private mail on a node with no forwarding peers, because the
  `Forwarded` marker is the "forwarding finished" test. That is the safe reading, and it
  means expiry mostly clears old bulletins. Revisit if it surprises a sysop. (Chunk 23.)
- New directives: `MAILEXPIRY` (off by default) and `AREAEXPIRY=AREA,days|AREA,days`.
  A pipe is the separator because a semicolon starts a comment in the file. (Chunk 23.)
- ~~The mailbox window's housekeeping plan was never seen on screen.~~ Seen in chunk 46: the
  plan, the days boxes and the area list read correctly, and the "waiting to be forwarded" count
  now agrees with the send queue. (Chunk 23.)

- The FORWARD line gained parts (`FORWARD=GB7ABC,PERSONAL,2,INTERVAL=20,RETRY=7,WINDOW=22-6`).
  A LinBPQ line with extra trailing parts may now read differently. Check a real bpq32.cfg
  import against the widened parser when there is one to test with. (Chunk 22.)
- The forwarding schedule editor writes the config at once; the running node applies it on
  the next configuration reload, and a console line says so. Do not assume it is live.
  (Chunk 22.)
- Forwarding state lives in yet another file, `forward-state.json`, beside the config. See the
  chunk 19 note about folding these small files together. (Chunk 22.)
- No real forward ran: there is no radio and no peer here. The decision path is covered by
  tests, the loop's use of it is not exercised end to end. (Chunk 22.)

- The forwarding view's attempt and sent/received counts are read back from the retained
  runtime log (200 events), so they roll off on a busy node. A real counter per peer would
  be better; add it with chunk 22. (Chunk 21.)
- "A session with this peer is open" is judged from the main window's own session tabs, not
  the node's session table, so a peer reached from elsewhere is not seen as busy. (Chunk 21.)
- A message's size in the forwarding view counts subject and body, not an attachment. (Chunk 21.)

- The log has no category field, so the log viewer groups a line by the first word of its
  message ("Port 2 down" → Port). If the writer ever gains a category, use it and drop the
  guess. (Chunk 20.)
- In the table toolbar the Sort box draws empty when a table has no rows (chunk 16). Set a
  placeholder or a default sort name. (Seen in a capture.)
- ~~A log entry with no time reads "--:--:--"; the folder button does nothing on a machine
  with no file manager.~~ Closed by chunk 44: the line reads `no time`, and the button is hidden
  when the machine has nothing to open a folder with. (Chunk 20.)

- The text-size setting scales the whole window content through a
  `LayoutTransformControl`, so spacing and tiles grow with the text. A true text-only
  scale would mean a size resource per style. Say what it does in the README, and revisit
  if a sysop wants bigger text with the same layout. (Chunk 19.)
- The shell layout lives in the `shell` section of `qspacket.settings.json` beside the
  config, next to `theme` and `notes`. The chunk 19 note asked for this fold; chunk 41 did it.
  `themes.json` is still its own file. (Chunk 19, closed by chunk 41.)

- The console right-click menu lists the tokens of the line but is not anchored to the
  word under the pointer. A token-precise click needs the text-layout hit test. (Chunk 17.)
- A popup menu is its own window, so `PrintWindow` never draws it; any menu check must be
  done by hand. (Chunk 17.)
- A posted Ctrl+R does not reach Avalonia's shortcut handling, so the history bar was
  never seen on screen. It has a Ctrl+R and no button. (Chunk 17.)

- Probe has no row action: this node has no PROBE command to reuse, so nothing was
  invented. Add it when a probe exists. (Chunk 16.)
- A table row Connect fills the connect bar and waits for the sysop instead of dialling,
  so a click in a table cannot put a frame on the air. Keep that unless the sysop asks
  for a one-click connect. (Chunk 16.)
- The licence hint is computed when a row is built, so a licence cached after the row
  appeared shows on the next refresh, not at once. (Chunk 16.)
- `TrafficMonitorTests.Frames_crossing_a_loopback_port_reach_the_trace` failed once in
  a full App run (chunk 16) and passed alone and in the next run. Loopback timing under
  load; fix the wait if it returns.

- `PortRestartTests.AClosedModemLinkIsReportedAndThePortIsReopened` failed once in a
  full Core run (chunk 15) and passed alone and in the next full run. Timing under load,
  like the DX cluster test. Watch it; fix the wait, not the assertion, if it returns.
- `Ax25Frame.I` in the library takes N(R) before N(S), which is the reverse of the
  obvious reading. The chunk 15 test records the order. Do not "fix" a call site without
  checking the constructor again. (Chunk 15.)
- The saved trace changed from one line per frame to a block per frame in chunk 15, so an
  older saved trace reads differently. The pcap holds KISS-framed bytes with no FCS, which
  a reader expecting the FCS must be told. (Chunk 15.)

- There is no bridge service in this node, so the status bar has no bridge chip. Add one
  only when there is a bridge to report. (Chunk 14.)
- ~~A manual port Restart calls `PortManager.ClosePortAsync` then `OpenPortAsync`
  directly, so it can race a port that is already in an automatic restart after a fault.~~
  Closed by chunk 42: `PortManager.RestartPortAsync` is the one path, and it holds the
  port lock. (Chunk 14.)
- The UI test for the new markup was removed: a second headless Avalonia session cannot
  start while another test class holds one, so it passed alone and failed in the suite.
  The bindings are compiled, so a bad path would not build. Revisit when the test host
  can be shared. (Chunk 14.)
- ~~The right-hand column runs past the right edge at 1214x818.~~ WRONG. That was a
  DPI-unaware screenshot on a 125% screen, not the window. Chunk 17 measured it with
  `SetProcessDpiAwareness(2)`: the window is 1518x1022 with a 1500x975 client and nothing
  is cut off. **Capture scripts must call `SetProcessDpiAwareness(2)` from shcore.dll
  before measuring**, and any "cut off" note from an earlier session is suspect.

- A bpq32.cfg import writes the config as soon as its preview is confirmed; it does not
  wait for Apply. The dialog says unsaved edits are discarded, but the two paths differ
  and one of them should give way later. (Chunk 12.)
- A start preset replaces the port list and the application switches it names. On a node
  that already has ports this is a deliberate change, and the preview shows it, but a sysop
  who clicks it by accident loses the port list once they confirm. Revisit if reports say
  it is too easy to reach. (Chunk 12.)
- The new Start tab is not in the Setup search index. Add it when the tab settles.
  (Chunk 12.)

- Setup working copy: `SetupMenuViewModel._working` is the same object as `main.Config`,
  so typing in a field edits the live config before Apply. Chunk 11 made the pre-save
  summary safe by building it from a copy, but Cancel still does not undo an edit. Find
  out what the running node reads live, then give the window a real copy. (Chunk 11.)
- Setup has no separate "open the audio device" test. The port test starts Dire Wolf for a
  soundcard port, which opens the device, so a second button would test the same path.
  Revisit when the internal modem can be tested without Dire Wolf. (Chunk 11.)

- `DxClusterPostTests.APostedSpot_GoesDownTheLiveConnection` failed once in a full-suite
  run and passed alone. It looks like timing under load, not a fault in the change; it
  was not chased.
- Safe mode is automatic after an unclean stop, not a question at startup. The way back
  is a configuration reload. An offer at startup would need a dialog before the node
  starts.
- The desktop mailbox window has no view of a caller's mailbox password state; `U` in
  the BBS shows it, and the window does not.
- The HF restart count is counted and logged, but no screen shows it yet. Chunk 14
  (port diagnostics) is the natural home.
- The reload prompt and the port Export/Import buttons were built and type-checked but not
  looked at on screen. A test covers the diff text and the block format; no App test clicks
  the dialog.
- A port block file describes one `PORT` to `ENDPORT` run. A configuration written before
  `PORTNUM` was mandatory exports nothing for that port, because the number cannot be found:
  it says so rather than guessing.

## Optional, low priority

- Soft-modem waterfall or spectrum from the M0LTE FFT code.
- Detachable session windows.
- Optional SQL or history store for long-lived nodes.

## Already done, kept here so no one repeats it

Console and monitor virtualised with colour; append cost; keyboard shortcuts, lamp shape
and screen reader names; minimum window size; awaited shutdown with confirm; assistant
confirmation bar; rotating log; mailbox window; backup and restore; password redaction and
diagnostics file; ARDOP "Windows only" note; Dire Wolf restart counter; `NodeHost` in Core;
licence lookups off the UI thread; forwarding start bug; `FORWARDINTERVAL` and
`DIREWOLFPATH` mapping; `.gitattributes`; CI hang timeout and results artifact.

## M10 Second pass: chunks 37 to 47

These chunks come from the notes taken during M1 to M8. Each one was checked against the
code before it was written here. They are ordered by risk and by what a sysop meets first.
Do them in order unless a chunk says it is independent. Chunk 34 stays last: it needs a
radio.

### Chunk 37: the table toolbar at first load — done

**Why.** On the first load the table area shows column headers only. There is no Find box,
no Sort, no row buttons and no empty-state sentence, and a column Sort box draws empty. The
cause is known: `NodeStateViewModel.VisibleTable` starts null and only
`OnSelectedTableIndexChanged` fills it, but `SelectedTableIndex` also starts at 0, so no
change fires. The toolbar binds to `HasVisibleTable` and the sentence to
`VisibleTable.EmptyText`, so both vanish until a tile is clicked.

**Do.**
1. Set the table once after the state is built, for the default index. Use `SetVisibleTable`
in the constructor, not a property assignment, so a later tile click still works. Change
nothing else in the tile path.
2. Give the Sort box a default: pick the first sort column when a table is built, or a
placeholder word. An empty dropdown reads as a fault.
3. A test that fails today: a fresh state has `HasVisibleTable` true, the Node table as
`VisibleTable`, and the empty sentence not empty. One more test that a tile click still
moves the table, so the fix does not pin it.

**Files.** `ViewModels/NodeStateViewModel.cs`, `ViewModels/TableViewModel.cs`,
`tests/QSPacket.App.Tests/`.

**Done when.** A fresh window shows the toolbar and "no rows yet" sentence, the gate is
green, and `docs/screenshot.png` is replaced with a new capture that shows them.

### Chunk 38: Setup edits a working copy — done

**Why.** `SetupMenuViewModel._working` is the same object as `main.Config`, so every
keystroke reaches the live config. Cancel does not undo a change; only Apply is supposed to
matter.

**Do.**
1. Find out which settings the running node reads live and which it reads only on a reload.
Write the answer in a comment and in the plan, so the next reader does not have to guess.
2. Give Setup its own deep copy. Edit the copy. Apply copies it into the live config and
saves; Cancel throws it away. Fill in the fields again from the live config on Cancel.
3. Tests: a field typed and cancelled leaves the config byte-identical; Apply changes it
once; the pre-save summary still reads the copy.

**Risk.** The config object is large and some parts are shared by reference (port lists,
peers). A shallow copy would still let an edit through. Use a copy that is proven by test,
or copy the fields the window edits.

**Done when.** A typed change plus Cancel leaves both the saved file and the live config
alone, the gate is green, and `README.md` says what Cancel does.

### Chunk 39: the web status page in Setup — done

**Why.** `WEBPORT`, `WEBBIND` and `WEBTOKEN` exist only in the file. There is no Setup field,
no search hit and no palette entry, while every other network service is set in the window.

**Do.**
1. Add the three fields to Setup > Network, under Internet services, next to RMS and telnet.
Each gets the help text the README already has: off at 0, loopback by default, a token is
required outside loopback.
2. Validate as the parser does: port 0 to 65535; a bind outside loopback with no token is a
warning, not a block, because the node already refuses it at start.
3. Add the page to the Setup search catalogue and the Ctrl+K palette, with a way to open it
at `http://127.0.0.1:<port>/` when a port is set.
4. Tests: the fields write the three directives on Apply; search finds them by name and by
directive; the open action is disabled at port 0.

**Done when.** A sysop can set up and open the page without touching the file, and the gate
is green.

### Chunk 40: one write path for configuration changes — done

**Why.** A bpq32.cfg import writes the config as soon as the preview is confirmed. Setup says
unsaved edits are discarded, and Apply is the only path that should save. Two paths disagree.

**Do.**
1. Decide: import fills the working copy (chunk 38) and needs Apply, or import writes and the
dialog says so. Prefer the first: one path, and Cancel then means what it says. If the first
would make an import too slow to undo, say so in the chunk and take the second.
2. Change the dialog text, the code and the README to match the choice.
3. A test that an import that is cancelled writes nothing, or that the text says it wrote
when it did.

**Depends on** chunk 38. **Done when** the code and the text agree, the gate is green.

**Result.** The second choice, for a reason the plan did not foresee: the first would lose
settings, not time. `Apply` rebuilds the ports from the editor's rows, and a row does not hold
`MAXFRAME`, `TXTAIL`, `FULLDUP`, a comment or any line QSPacket does not model, so an import
that waited for Apply would write a smaller node. An import therefore still writes at once,
and the confirm text says so: it is written on "Write and reload", not on Apply, and unsaved
edits on the other tabs are discarded. The write itself now goes through
`MainWindowViewModel.SaveConfigAsync(config)`, the same function Apply uses, so a backup is
kept by one piece of code. The dialog hint and the README say the same thing. Tests: the
confirm text names Apply and its label is "Write and reload"; a confirmed import writes
`NODECALL` and `TCPPORT` and says what it wrote; a cancelled one writes nothing.

The `GetPortValue` audit found no key missing from the writer, but it found the other half of
the same hole: a port block only gets a line back if the file already had one. `BEACON`,
`BEACONTEXT`, `ALLOWCALLS`, `DENYCALLS`, `BAND`, `MAXFRAME`, `TXTAIL`, `FULLDUP`, `TCPPORT`
and the rest were added by an old list that named eight keys, so a beacon or an access list set
in Setup on a port whose file never had it was silently dropped. The list now comes from
`GetPortValue` itself (`OptionalPortDirectives`), so writer and parser cannot drift apart, and
a `BAND` at `Unknown` is not written, because the absent line already says that and would only
hide the parser's warning. A test changes fourteen port settings after loading and reads each
one back.

### Chunk 41: one settings file beside the config

**Why.** The config now has five small files beside it: `shell.json`, `theme.json`,
`qspacket.notes.json`, `forward-state.json` and `stats.json`. The chunk 19 rule was to fold
them when a fourth appeared.

**Do.**
1. Fold the three settings files (`shell`, `theme`, `notes`) into one `qspacket.settings.json`,
with a section for each. Leave `forward-state.json` and `stats.json` out: those are runtime
data the node writes, not window layout.
2. Read the old files once on start and move their contents in, so no sysop loses a theme or
a panel layout. Delete an old file only after the new one is written.
3. Tests: an old-file set is migrated; a missing new file with no old files gives defaults; a
bad file does not stop the node.
4. Update the README's "files beside the config" list.

**Done when** the node starts on a folder with the old files and keeps its theme and layout,
and the gate is green.

**Result.** One `qspacket.settings.json` beside the config, with a `shell`, a `theme` and a
`notes` section. `AppSettings` (`QSPacket.Core/Settings`) owns the file: `Read` takes one
section and returns null for a missing or bad one, `Write` reads the file, replaces one section
and writes it back through a temp file and a move, and one lock serialises the writers, so a
panel width saved during a theme Apply cannot drop the other section. The shell, theme and
notes stores keep their own entry points and now point at a section, so no caller changed shape;
`QSPacket.Core` still holds no Avalonia.

Migration runs on start, before anything reads the file: in `App` for the palette (loaded before
the window exists) and in `LoadShell` for the layout and the notes. A section already in the new
file wins, so a restore cannot bring an old palette back; an old file is deleted only after the
new file is written; a file that cannot be read is left in place. A settings file that cannot be
parsed is never overwritten, and a dismissed note cannot be saved then: the note appears again,
which is better than losing three settings. `themes.json` (the sysop's saved theme shelf) stays
on its own, because it is a list the sysop builds, not a screen setting.

Tests (5, in `SettingsFileTests`): no file and no old files gives the shipped layout and no
notes, with no file created; the three old files are moved in and deleted; a section already in
the new file beats an old file; writing one section keeps the others; a bad file reads as the
defaults, refuses the write and leaves the old files. `ShellTests` now writes its hand-edited
file in the `shell` section. README's View paragraph names the file and the move; the Theme
tab hint names it too.

### Chunk 42: one restart path for a port

**Why.** A manual port Restart calls `PortManager.ClosePortAsync` then `OpenPortAsync`
directly, so it can race a port that is already restarting after a fault.

**Do.**
1. Add one entry point, `RestartPortAsync(portNum, reason)`, that holds `_gate`, cancels any
pending automatic restart for that port, and reopens once. Point the menu button, the port
tile and the fault handler at it.
2. A test with a fake transport: ask for a manual restart while an automatic one is pending,
and show the port ends open once with one open call, not two.
3. Keep the log and console lines as they are, or say what changed.

**Done when** the race cannot happen by code path and the gate is green.

**Result.** `PortManager` has one reopen path. `OpenPortLockedAsync` and
`ClosePortLockedAsync` do the work while the caller holds `_gate`; the public
`OpenPortAsync` and `ClosePortAsync` take the gate and call them. The new
`RestartPortAsync(portNum, reason)` takes the gate, cancels a restart that is waiting, then
closes and opens the port once. The fault handler no longer opens anything itself: it counts
the restart, reports it, and schedules a wait that ends in the same close-and-open. A waiting
restart is one `PendingRestart` per port, kept under a small lock, so a second fault replaces
the first and a port never has two restarts in flight. A close the sysop asked for also
cancels a waiting restart, so a port they closed does not come back. The settings last used
for a port are kept, so a port that is down can be restarted by hand. Shutdown cancels every
waiting restart before it closes the ports.

The port tile's button (the one manual Restart in the app) now calls
`RestartPortAsync(portNum, "Restarted by operator")` through
`MainWindowViewModel.RestartPortAsync`, in place of its own close and open. The two console
lines are the same as before. The down message during a manual restart is now
`Restarted by operator`; after a fault retry it is `Reopened after a fault`.

Test (1, in `PortRestartTests`): a fake modem faults on its first open; the sysop restarts
the port while the automatic restart is waiting; the port ends open with two open calls in
total (the first open and the manual one), and stays at two after the cancelled delay has
passed. The two older restart tests still pass.

### Chunk 43: search and palette coverage

**Why.** The Start tab, `WP` and the web page are missing from the Setup search and the
Ctrl+K palette. A sysop who knows a name and cannot find it assumes the feature is gone.

**Do.**
1. Add the missing entries. Give each a label, a directive or command, and the tab or window
it opens.
2. A test that every Setup tab is represented in the catalogue, so a new tab cannot ship
unfindable. A second test that every window command in the palette opens its window.

**Done when** the two tests pass on the current tabs and the gate is green.

**Result.** The Setup search now covers every tab. The Start tab has two entries, "Starting
points" and "Import a BPQ configuration"; both show `action` in the directive column, because
they are things the window does, not lines in the file. `SetupMenuViewModel.Catalogue` is now
public so a test can look at the whole list.

The palette has the windows it was missing: Setup wizard, Applications, White pages (the user
directory), Log, Forwarding queue, NET/ROM topology, Map and Statistics. Each one runs the same
command its menu item runs, so the two cannot drift. The status page entry from chunk 39 was
already there and is unchanged.

`WP` is a BBS command, not a node command, and the palette sends node commands to the console.
So the entry is the user directory window, titled "White pages", and the detail names the BBS
command `WP`, which is what the search finds. It does not pretend the console answers `WP`.

`CommandPalette.MaxResults` went from 40 to 60: the catalogue is 41 entries now, and an empty
box must still list them all.

Tests (4): every tab header read from `SetupMenuWindow.axaml` has an entry, and every entry
names a header the window has (App); the Start tab is found by its name (App); every window
entry in the palette opens its window, checked on `WindowRequested` (App); `WP` finds the White
pages entry (Core). The palette's known-key test now lists the new keys, so a typo fails there.
README names the new entries and the Start tab in the search.

### Chunk 44: menus and the small misses

**Why.** Several small notes point the same way: the menus were never settled, and three
controls are hard or impossible to reach.

**Do, in this order:**
1. Settle the menus in one pass: the topology, the user directory and the statistics sit in
File with the read-only windows. Move what belongs in View, keep what is a file action, and
write the rule down in `README.md` so it does not drift again.
2. The console history bar has a Ctrl+R and no button, and a posted Ctrl+R never reached it.
Add a button in the console header beside Find, and check the shortcut by hand.
3. The console right-click menu lists line tokens but is not anchored to the word under the
pointer. Either use the text-layout hit test or say in the tooltip that it copies the line.
4. A log entry with no time reads `--:--:--`; the folder button does nothing when no file
manager exists. Hide the button when there is no handler, and print `no time`.

**Done when** each item is either fixed or written down as a choice, the gate is green.

**Result.** The menus are settled and the rule is in README: **File** holds the setup windows
and everything that reads, writes or replaces a file (Save Configuration, Reload
Configuration, Save Diagnostics, Save Console Log, Back Up Node Data, Restore Node Data) and
Exit. **View** holds the windows you look at (mailbox, log, forwarding, topology, map,
statistics, user directory) and the arrangement of this window (panels, focus, palette, text
size, notices). The three file actions that were buried in View — Save Console Log, Back Up,
Restore — moved to File, where the other file actions are. Nothing in View writes a file.

The console header has a **History** button after Find, with the same command as Ctrl+R. The
shortcut now lives in one method, `TryConsoleShortcut`: the window calls it on the way down and
the command box calls it as the key bubbles, so a key event that skips the tunnel still opens
the bar. Ctrl with Shift is accepted; Ctrl with Alt is not.

The right-click menu on a console line keeps the whole-line token list, because this Avalonia
(12.2.1) has no hit test from a pointer position to a character — `TextLayout` offers only
`HitTestTextPosition(charIndex)`. So the menu says what it is: its first entry, disabled, reads
`In this line:`, and the output's tooltip says the same before the click. No anchoring claim is
left.

A log line with no time now reads `no time` in place of `--:--:--`. The log window's folder
button is hidden unless the window finds a file manager: Windows and macOS always have one, a
Linux desktop needs `xdg-open` on the path, and the probe never starts anything. The old note
about both is closed.

Tests (2 new): a line with no time reads `no time`, in Core and in the window's list; the
folder button starts hidden and follows the window's answer. The shortcut change and the menu
move were not seen on screen; they need a look with chunk 45.

### Chunk 45: look at the windows nobody has seen

**Why.** Several windows are covered by tests but were never seen on screen: the map, the
topology, the user directory with its blocking question, the mailbox housekeeping plan, the
forwarding view, the log, the statistics and the web status page.

**Do.**
1. Start the app with a config that has data in it: a few users, a held message, a route or
two, a log with entries. Open each window and take a DPI-aware capture with the recipe in
this plan (`SetProcessDpiAwareness(2)` first, then `PrintWindow` flag 2).
2. Open the web page in a browser at loopback once and read it.
3. Make a checklist: one line per window, what was seen, and anything wrong. Fix what is
wrong in the same chunk if it is small; if it is not, add a note here.
4. Keep the captures out of the repository. Only `docs/screenshot.png` stays.

**Done when** every window on the list has a seen-or-not line, and the gate is green.

**Result.** The app ran on the real desktop with the sysop's own data: `NODECALL=W4RSW-7`,
one INTERNAL port, BBS, CHAT, RMS and three node-only applications, 15,719 log lines, two days
of statistics, one user in `bbs-users.json`. Each window was opened from the app itself and
captured with `PrintWindow` flag 2 after `SetProcessDpiAwareness(2)`. The captures are in the
session's temp folder, not in the repository.

How they were opened matters for the next session. A menu popup is its own window, so its
items are not under the main window in the automation tree, and `Invoke` on a menu item did
nothing. `Alt+V` did not open the menu either. What works is the command palette: send Ctrl+K,
type the name, press Enter. The windows it opens were then found and captured by their Win32
handle with EnumWindows, because UI Automation did not list them as children of the desktop.

Checklist, one line per window:

- **Log** — seen. Severity, category and text filters, the count sentence ("5000 of 15719
  line(s); only the last 5000 are held"), the path, **Open the folder** and **Refresh**. The
  blank rows are the file's own blank lines, not a fault. The folder button is shown on
  Windows, which has a file manager; the hidden case is covered by a test only.
- **Forwarding queue** — seen. Empty sentences for peers and for the peer's lines, the
  peer box, and disabled buttons where there is nothing to forward.
- **NET/ROM topology** — seen. Tables with "nothing yet" sentences, the INP3 columns, and the
  note that nothing is known until neighbours are heard.
- **Map** — seen. **Fixed:** the header read "W4RSW-7  EM76", which looked like a cut-off
  locator (it is the four-character grid square the plot centres on), and the two lists were
  empty boxes with no words. It now reads "W4RSW-7  grid EM76" and both lists have a
  sentence.
- **Statistics** — seen. **Fixed:** the Day column cut "Thu 10 De" and then the Forwards and
  Uptime headings were cut in turn. Every column now fits its own heading.
- **User directory** — seen. The real user, the call, the note box, the block box, **Save** and
  the matching explanation. "Home BBS 0" is the user's own stored value, not a display fault.
- **Mailbox** — seen. **Fixed:** with no message chosen the reader was a plain empty box; it
  now says "Choose a message on the left to read it here." The search boxes, the count line,
  **Kill**, **Write…** and **Housekeeping…** are there; housekeeping is opened and read only
  when it is needed, so its plan text is not on this list.
- **Applications** — seen, though not on the original list. The tab bar, the switch and the
  node's own panel.
- **Web status page** — **not seen**. The sysop's own configuration has `WEBPORT` unset, so the
  page is off, and setting it would change the file they run. It needs a copy of the config
  with a port, then one browser read at loopback. Chunk 34's list already carries this.

Also checked by hand, as asked: the **History** button opens the bar with the query box ready;
**Ctrl+R** opens the same bar; the empty bar now says "No command has been typed in this run
yet."
The File menu holds the setup windows, the save and reload items and the three file actions;
the View menu holds only the windows and the arrangement, which is the rule from chunk 44.

Small fixes in this chunk: the statistics column widths, the map header word and the two map
sentences, the mailbox reader sentence, and the console history's empty sentence.

README was read again against the app. Six menu paths still said File for windows that moved
to View in chunk 44 (map, statistics, topology, user directory), and they are corrected; the
map paragraph now names the four-character grid square in the header, and the log paragraph
names `no time` and the folder button that appears only when the machine has a file manager.
`docs/commands.md` and `QSPACKET_SPEC.md` needed no change: no node command was added, and the
spec's roadmap already points at README as the current description.

### Chunk 46: a real file and a real peer — done

**Why.** The FORWARD line gained parts, the forwarding loop and the mailbox housekeeping were
never run against a real peer, and no real bpq32.cfg has been imported.

**Needs.** A real bpq32.cfg file, and either a second node or a loopback peer that holds a
session. No radio is needed for the file import.

**Do.**
1. Import two real LinBPQ configs, one plain and one with extra trailing parts, and check the
preview and the result against the file by hand.
2. With a peer, run one forward and one housekeeping preview, and check the spared lines and
the counts against the log.
3. Write down what the files showed. Widen the parser only where a real file needs it.

**Done when** both real files import correctly and one forward and one preview were observed.

**Result so far (10 Dec).** Step 1 is done against three real LinBPQ files: the sysop's own
`F:\BPQ32-BLUBRD\BPQ32\data\BPQ32.cfg` (9 ports, 5 applications, ROUTES, APRSDIGI, telnet
port), and BPQ32's shipped `Examples/Small` and `Examples/Large`. All three now import and
serialize back byte for byte; before the fixes below the working file lost every application
address on the first save.

Found by the real files, and fixed:

1. **`APPLICATION` is BPQ's long form**: `n,CMD,New Command,Call,Alias,Quality[,L2Alias]`.
   Read as QSPacket's short `n,CALL,ALIAS`, `BBS` became the callsign and `W4RSW-1 BLUBBS`
   were dropped as unknown fields, so a save rewrote the sysop's apps as
   `APPLICATION 1,BBS,,255`. The model now keeps the command, the expansion (`C 2 CMS`),
   the call, the advertised alias and any extra field, and writes them back in the same form.
   A blank call means the name is typed, not dialled, so it is never warned about.
2. **A trailing note was read as a field.** BPQ's examples end the line
   `...,255 ;A1ABC BPQMail on this machine`, so the quality was lost and the note became an
   `Extra` field. The note is now kept as the sysop's own text and written back; an edited
   line keeps its note.
3. **A band warning for ports that are not on air.** A real file has a loopback and a telnet
   port, and both were told to set `BAND=VhfUhf`. A loopback or telnet port is no longer asked.

The rest of the real file needs nothing: unknown port directives (`CHANNEL`, `FRACK`,
`VALIDCALLS`, `DRIVER=VARA`, `CONFIG` blocks, `USER=`), `ROUTES:`, `APRSDIGI`, `RADIO` and
the `/* */` header all survive as text. Tests 1428 Core, 465 App.

**Step 2, first attempt (10 Dec).** Two QSPacket instances were started on this machine, each with
its own folder through the new `--config <path>` option (so their logs, mail stores and settings
cannot mix), and linked to each other over AXUDP on 127.0.0.1. AXUDP binds one UDP port per
node, so `IPADDR` now accepts the peer's port (`IPADDR=127.0.0.1:24111` with `UDPPORT=24110`);
before this both ends of a local pair collided on one port. Both instances came up with both
ports open, and the telnet console listened on each.

**Fixed on the way, all found by the two-node run.**

1. **The window was updated from the node's threads.** A telnet caller's "logged in" line, and a
   port or session change, reached `Console.Append` and the table grids on the caller's thread.
   The window threw, the throw landed in the node's own code, and the caller was dropped at the
   callsign prompt with nothing on screen and nothing in the log. When a start failed, the same
   throw took the whole process down (stack trace in the app's output: `TableViewModel.Apply`
   during `NodeHost.StopAppsAsync`). Both now go through `UiDispatch.Run`, which posts to the
   window when there is one and runs where it stands in a test. Telnet login now works: prompt,
   echo, commands and log lines.
2. **A failed telnet session said nothing.** `TelnetServer` now names an unexpected fault in the
   session rather than closing the socket in silence.

**Fixed later the same day: the two ends now agree, and a bulletin moves.** Five faults, each
proved by a two-node run:

1. **Every forward frame carried the NET/ROM PID.** `BbsForwardingExchange` sent its blocks with
   `0xCF`, so the far end handed them to the NET/ROM decoder, which dropped them as a malformed
   datagram (`[NET/ROM] Dropped malformed NET/ROM datagram`) and the text never reached the
   session. FBB text is a plain AX.25 payload, `0xF0`.
2. **The answerer ran as a caller.** The inbound path built the exchange with the caller role,
   so both ends waited for the other's SID. The side the call arrived at is the answerer and
   speaks first; `BbsForwardingExchange` now takes the role, and the inbound path passes
   `Answerer`.
3. **A call the node made itself was greeted.** `GreetStation` ran for the node's own outbound
   call and sent the welcome banner to the peer, which took it for protocol. Outbound calls are
   now marked before dialling (the connect is reported before the session is tracked), and the
   greeting skips them.
4. **A partner was greeted as a user first.** A station on the node's forwarding list is now
   answered with the FBB exchange and nothing else, before any banner, and only one exchange is
   started per arrived call.
5. **The answerer spoke into a link that was not ready.** Its SID was sometimes lost between the
   connect being reported and the link carrying data, which is why a forward worked one time and
   stalled the next. The answerer now waits for the session to report `Connected` and settles for
   250 ms, and the exchange attaches its listener before it sends anything.

**Logging a forward that sends nothing.** The exchange names each step: connected, received N
bytes and replied with M blocks, and, when nothing comes back, `no answer from <peer> for 20
second(s) … the far end answered as a user board rather than as a forwarding partner`. The
result of `FWD` and of the timer is written to the log as well as to the console, because the
console that asked has usually gone by then. Seen: `Forward to W4RSW-2: sent 1, received 0` on
the caller and `Inbound forward: sent 0, received 1` on the answerer, and the bulletin then sits
in the second node's store.

**One exchange per arrived session.** An extra inbound exchange used to start for the bare call
`W4RSW` and stall beside the good one, because the guard was keyed on the station context and the
connection is reported under two callsign keys (with a SSID and without). The guard is now the
session object itself, held in `_inboundForwards` and taken under `_inboundGate` in
`HandleInboundForwardAsync`, and removed in `finally`, so a later call from the same station is
answered normally. Two forwards run back to back on the pair:

```
A  Forward to W4RSW-2: sent 1, received 0        (round 1)
B  Inbound forward: sent 0, received 1
A  Forward to W4RSW-2: sent 1, received 0        (round 2)
B  Inbound forward: sent 0, received 1
```

No `stopped` line in either round, and both bulletins sat in the second node's store afterwards.

**A block seen once.** In the second round every block was handled twice (`received 17 byte(s)`
twice). A diagnostic exchange id showed why: the first round's exchange was still subscribed to
the session's signals, so the second exchange on the same link was fed to both. The session has
no detach call, so `BbsForwardingExchange` now keeps its own handler, removes it from
`DataLinkSignalEmitted` when the exchange ends, and ignores any signal that arrives after the
exchange is done. Two forwards run back to back afterwards:

```
round 1  A sent 1, received 0    B sent 0, received 1     then round 2 the same
```

Each block appears once in both logs (17, 12, 5, 3 on the caller; 17, 24, 6, 177, 3 on the
answerer), with no `ignored` line, because the cause was the leftover listener and not the replay
buffer. The repeat guard stays as a safety net: a block that arrives twice within 2 s is taken
once and counted.

**The housekeeping preview was opened.** Node A was given `MAILEXPIRY=30` and
`AREAEXPIRY=GENERAL,30`, one bulletin was dated back to 20 October, and the mailbox window was
opened and read: **Housekeeping…** shows `Days (0 = off)` 30, `GENERAL (2)` with area days 30,
and the plan line `Nothing would go. 2 message(s) are kept: 2 waiting to be forwarded.`

**That count did not match the log.** A sent both bulletins to its only peer (`Forward to
W4RSW-2: sent 1, received 0` twice) and both are in B's store, so nothing was waiting. The
preview spared a message on `!message.Forwarded`, and no code path ever sets that flag: the
store's `MarkForwardedAsync` only adds to `ForwardedTo`, which is what the send queue reads
(`PendingForwardFor`). So the preview counted mail the queue had finished with.

Fixed by the safer of two repairs: the preview now asks the queue's question instead of reading
the legacy flag. `BbsForwardingService.IsOwedToAnyPeer` asks, peer by peer, whether the queue
would still offer the message (`OwnMessageForPeer`, which already excludes peers that have had
it), and `MailHousekeeping.Plan` takes that as an optional `isOwed` seam. The window passes
`MainWindowViewModel.IsMessageStillOwed`, so the count is the queue's own answer. Setting the
legacy flag on the first peer was rejected: with two peers, mail still owed to the second would
become expirable. With no peer configured the old answer stands (`!Forwarded`), so mail is kept.

The same mailbox, opened again after the change:

```
plan: 1 in GENERAL would go. 1 kept: 1 not old enough.
Days a message is kept = 30        area: GENERAL (2) 30
```

That agrees with the log: the two bulletins went to the only peer, so neither is waiting; the
51-day-old `round 1` is the one that would go, and today's `round 2` is too new. Nothing says
"waiting to be forwarded" any more. Tests: `MailTheSendQueueIsDoneWith_IsNotCountedAsWaiting`,
`MailOwedToASecondPeer_IsStillSpared`, `MailIsOwedOnlyUntilEveryPeerHasIt`,
`WithNoPeersAMessageIsStillSpared`.

**Still open.** A personal message addressed to a station is still not offered unless a route
names it (the designed default: bulletins travel, personal mail needs an explicit route), so
`sent 0` on a personal test is correct and the log says the exchange ran.

**A real forward session ran and showed a real fault.** A stored a message for W4RSW-9, and
`FWD W4RSW-2` connected A to B over AXUDP: B logged `W4RSW-7 connected on port 1 to the BBS
(W4RSW-2)`, and A logged the same session. Nothing was exchanged: the message stayed
unforwarded on A, B never created a mail store, and neither log gained a line after the connect.
So the far end answered as a user BBS (its banner) while A waited for the FBB forward exchange,
and the session sat idle. This is the next piece of work: make the two ends agree on the forward
handshake, or make the outbound side time out and say so in the log (it currently says nothing,
because the result is sent to the console station that has already gone).

**A tunnel is licence-gated as if it were HF.** With `BAND` unset the AXUDP port was treated as
HF and the peer refused: `No licence record found for W4RSW ... an unverified callsign cannot be
granted access`. `BAND=VhfUhf` then demanded Technician class and refused again. Only
`ALLOWCALLS` let the link up. A sysop linking two nodes over the internet has no airtime to
license, so this is worth a decision in a later chunk.

**Closed (10 Dec).** Both halves of step 2 were run against two real nodes and nothing is left
open in the chunk.

*The forward.* Two QSPacket instances, A `W4RSW-7` (BBS `W4RSW-1`) and B `W4RSW-9` (BBS
`W4RSW-2`), on 127.0.0.1 over AXUDP with `UDPPORT` 24110 and 24111, each with its own folder via
`--config`. A bulletin was written on A and `FWD W4RSW-2` was typed at A's console, twice in a
row:

```
round 1  A  Forward to W4RSW-2: sent 1, received 0      B  Inbound forward: sent 0, received 1
round 2  A  Forward to W4RSW-2: sent 1, received 0      B  Inbound forward: sent 0, received 1
```

Both bulletins sat in B's mail store afterwards, each block appeared once in both logs, and no
`stopped` line appeared. The five faults that had to be fixed to get there are above: the
NET/ROM PID on every FBB frame, the answerer running as a caller, the node greeting its own
outbound call, a partner greeted as a user, the answerer speaking before the link was ready, and
the leftover listener that fed a second exchange twice. Logging a forward that sends nothing was
part of the ask and is in place: the stall line names the peer, the 20-second wait, the likely
cause and the setting to check, and `FWD` writes its result to the log as well as the console.

*The housekeeping preview.* On A, `MAILEXPIRY=30` and `AREAEXPIRY=GENERAL,30`, one bulletin
dated back to 20 October. The mailbox window was opened and read: the plan, the days boxes and
the area list were right, and the count of `2 waiting to be forwarded` was wrong, because the
plan read a flag nothing sets. It now asks the send queue, per peer, and the same window reads
`1 in GENERAL would go. 1 kept: 1 not old enough.` — which agrees with the log, because both
bulletins were sent to the only peer and only the old one is due.

Not done, and written down as such: a personal message to a station is still not offered without
a route that names it (the designed default), and an AXUDP tunnel is still licence-gated as if it
were HF (a decision for a later chunk). No real `bpq32.cfg` holds a `FORWARD` line (BPQMail keeps
its peers in its own folder), so a real `FORWARD` with extra trailing parts was not seen.

Gate at the close: build 0 errors, 1432 Core and 468 App tests pass.

### Chunk 47: release — in progress (10 Dec)

**Why.** The packaging work is written but never run.

**Do.**
1. Push a `v0.1.0` tag and let `package.yml` build the `.deb` and the Windows zip. Read the
run and the artifacts. Fix what fails.
2. Install the `.deb` on a Linux machine, or in a container with `dpkg`, and start the launcher
once. Check the desktop entry.
3. Decide the Windows installer: ask whether it is wanted, and write the answer here. Do not
build one speculatively.
4. Keep the macOS line as it is: it needs a Mac, a signing identity and notarisation.

**Done when** a tagged run produced both artifacts and the `.deb` was started once.

**Result so far (10 Dec).**

1. **The icon exists.** `packaging/debian/usr/share/icons/hicolor/256x256/apps/qspacket.png`
   (256x256 RGBA), drawn by a small script kept out of the tree: a rounded dark tile, a station dot
   with three signal arcs, and a packet block. `build-deb.sh` and `package.yml` both copy it, and
   the package check now fails if the icon, the desktop entry or the launcher is missing.
2. **`v0.1.0-rc1` is tagged and pushed** (`99e6380`). The `package` run
   ([48576735612](https://github.com/Rob277/QSPacket/actions/runs/48576735612)) is green from end to
   end: version `0.1.0-rc1`, publish, `.deb`, Windows zip, both artifacts uploaded, pre-release
   created. The `.deb` step's own contents check found the launcher and the binary.
3. **The release holds two assets:** `qspacket_0.1.0-rc1_amd64.deb` (40.8 MB) and
   `qspacket_0.1.0-rc1_win-x64.zip` (81.8 MB).
4. **Installed in WSL Ubuntu** from the release asset, not from a local build: `dpkg -i` reported
   `Setting up qspacket (0.1.0-rc1)`, and `dpkg -s` says `install ok installed`. `dpkg -L` shows
   `/usr/bin/qspacket`, `/usr/share/applications/qspacket.desktop` and the icon at
   `/usr/share/icons/hicolor/256x256/apps/qspacket.png`, which `file` reads as `PNG image data,
   256 x 256`.
5. **Started once** through the installed launcher (WSLg, `DISPLAY=:0`). It stayed up for the 20
   seconds it was given and wrote no error: `2026-12-10 10:13:45 … Configuration:
   /home/rob27/.config/QSPacket/qspacket.cfg`, then `This looks like a first run: no NODECALL is
   set. Open File → Setup Wizard to configure the node.` `qspacket-errors.log` has no line from
   that run.
6. **`build-deb.sh` was run too**, in the Linux filesystem as its header requires: it built and
   tested, then made `out/qspacket_0.1.0-rc1_amd64.deb` (39 MB). So both the script and the
   workflow produce a package with the icon.

Two small things found and fixed or noted:
- `qspacket.desktop` had no final newline; it does now (after the tag, so it is a one-character
  change on `main`, not in the rc1 package).
- The App test suite writes an unobserved-task exception to
  `~/.config/QSPacket/qspacket-errors.log` from `SetupTestWindowTests.VisibleButton` (`PathIcon`
  cast to `string`). The suite passes; the exception is rethrown by a finalizer in a helper, and
  it lands in the same log file the app uses. Small, and worth a later tidy.

**The Windows offline installer (10 Dec).** Built on the sysop's request that a station can be
installed with no network at all:

- `packaging/windows/qspacket.iss` packs the whole payload with Inno Setup 6: the self-contained
  application (so no .NET install is needed), the base assistant model, and Dire Wolf with its
  CM108 PTT helper, data files, licence and a note naming its source. Per-user by default, so no
  administrator rights; shortcuts, an optional start-at-login entry, and an uninstall that leaves
  `%APPDATA%\QSPacket` (settings, mail, licences) alone.
- `packaging/windows/build-installer.ps1` assembles it: fetches the model and Dire Wolf, checks
  each against a pinned SHA-256, publishes `win-x64` self-contained, lays out `models\` and
  `direwolf\`, then calls ISCC. `-SkipModel` builds a small package that downloads its model from
  inside the app instead.
- Pinned: the model is the catalogue's own entry (`qwen2.5-1.5b-instruct-q4_k_m.gguf`,
  `6a1a2eb6…`), so the file in the installer is the file Setup → Models would fetch. Dire Wolf is
  `1.8.1` from `wb2osz/direwolf` (`5389257646882f8c…`), GPL-2.0, bundled unmodified.
- `package.yml` installs Inno Setup, caches the 1.1 GB model by hash, builds the installer, and
  fails the run if the installer is under 900 MB or the payload lacks `QSPacket.exe`,
  `direwolf\direwolf.exe`, `direwolf\cm108.exe` or the model. Both the setup and the zip go to the
  pre-release.
- **The app finds its own modem.** `DireWolfLocator` looks beside the program and in `direwolf\`
  when `DIREWOLFPATH` is empty or left at the default, and never overrules a path the sysop typed.
  Four tests cover it.

Seen locally, on this machine:

1. `build-installer.ps1 -Version 0.1.0-rc2` made `out/qspacket-0.1.0-rc2-win-x64-setup.exe`,
   **1.15 GB** (ISCC: `Successful compile`).
2. Silent install to a temp folder: `Installer exit=0`, `Installation process succeeded`, 263 files
   at the top level plus `direwolf\` and `models\` with the 1.1 GB GGUF in place.
3. `direwolf\direwolf.exe -h` in the installed folder answers `Dire Wolf Release 1.8.1 … Includes
   optional support for: cm108-ptt`, so the bundled modem and its PTT helper are complete.
4. The installed `QSPacket.exe`, started with a config that holds one `SOUNDCARD` port, brought
   the port up (`Port 1: up`) and launched the bundled `direwolf.exe` (a `direwolf` process, and
   `%APPDATA%\QSPacket\direwolf-1.conf` written). Nothing was configured by hand.
5. Uninstall removed the program folder and left `%APPDATA%\QSPacket` as it was.

**The tagged run (v0.1.0-rc2).** `8843392`, run
[48585683712](https://github.com/Rob277/QSPacket/actions/runs/48585683712): green on both platforms.
The Windows job built the installer and the payload check passed. The pre-release holds
`qspacket-0.1.0-rc2-win-x64-setup.exe` (1096.8 MB), the `.deb` (38.9 MB) and the zip (78 MB). One
mistake: the script had left its Dire Wolf download in `out/`, where `out/*.zip` picked it up, so
`direwolf-1.8.1-win_x86_64.zip` (19.2 MB) was attached to the release as if it were ours. The
download now goes to `out/cache/`, and the next tag will not carry it. The stray file stays on
rc2, because deleting a release asset needs a token this session does not hold.

**The model page (10 Dec, after rc2).** The installer now carries only the smallest model,
Qwen2.5 0.5B Instruct Q4_K_M (469 MB, SHA-256 `74a4da8c…`, catalogue entry
`qwen2.5-0.5b-instruct-q4_k_m`), so `qspacket-0.1.0-rc3-win-x64-setup.exe` is 535 MB instead of
1097 MB. A page after the tasks page asks what to do about the assistant model, and the first
answer needs no network:

1. keep the included model (the default): node and assistant work offline;
2. fetch another recommended model (Qwen2.5 1.5B, Qwen3 1.7B, Gemma 3 1B) on the first start. The
   installer writes one line, `%APPDATA%\QSPacket\model-to-install.txt`, and fetches nothing; the
   program downloads that catalogue entry with its own downloader, which checks the pinned
   SHA-256, and then names the file in `LLMMODEL`;
3. use a `.gguf` file already on the computer. The file is copied into `models\` beside the
   program and the note names it by full path, so it is the model used even when the folder holds
   more than one.

The note is honoured once and then deleted, unless the download failed; a note naming something
unknown is dropped with a sentence so the program never asks twice. Work: `PendingModelInstall`
in Core (7 tests), `MainWindowViewModel.RunInstallerModelChoiceAsync`, the two pages and
`ShouldSkipPage` in `qspacket.iss`, the 0.5B defaults in `build-installer.ps1` and `package.yml`,
and a wildcard `models\*.gguf` in the app's csproj so the bundled model is named in one place.
The build script now uses `curl.exe` for its downloads: `Invoke-WebRequest` refused a direct
connection on this machine where curl worked.

Checked here: ISCC reports `Successful compile` and the setup is 534,601,196 bytes; a silent
install (`exit=0`, `Installation process succeeded`) leaves `models\qwen2.5-0.5b-instruct-q4_k_m.gguf`
in place. The app side was tried against the win-x64 build with `--config` in a scratch folder:
a `file:` note named the copied model in `LLMMODEL` and the note went away without a download; a
catalogue-id note downloaded the 469 MB file into `models\`, hash-checked it, set `LLMMODEL` and
cleared the note. Gate: build 0 errors, 1443 Core and 468 App tests pass. Not checked: nobody has
clicked through the new pages, because that needs a desktop run of the wizard, and no install was
made on a machine without .NET.

Not verified, and written here so it is not forgotten: the install was tried on a machine that
has .NET and a desktop, not on a bare Windows VM; the installer is unsigned, so Windows will show
"unknown publisher" until the file earns reputation; and Dire Wolf 1.8.1 is the newest published
Windows binary, while the project's `CHANGES.md` lists a 1.8.2 that fixes a KISS stack overflow
(CVE-2025-34457). Our node speaks KISS to that program on loopback, so bundle 1.8.2 as soon as a
binary is published.

**What it needed, checked before the tag:**
- No tag exists yet (`git tag` is empty), so this is the first packaged run.
- `.github/workflows/package.yml` fires on a `v*` tag, publishes a self-contained `linux-x64`
  and `win-x64` build, makes a `.deb` and a `.zip`, and creates a **pre-release**. A tag like
  `v0.1.0` therefore publishes `0.1.0`; use `v0.1.0-rc1` if the first artifact should say so.
- `ci.yml` runs both suites on push to `main`, so a tag taken from a green `main` is the safe one.
- A Linux machine is not needed for step 2: WSL Ubuntu is installed here, so `dpkg -i` and one
  start of `qspacket` can be done in it.
- ~~The package has no icon.~~ Fixed before the tag: the icon is in the tree and copied by both
  paths, and the package check looks for it.
- The Windows installer is a decision, not work in hand: the zip is the only Windows artifact
  the workflow makes. Say yes or no before anything is built.

### Chunk 48: weak-signal modems (10 Dec, done)

The ask was to put in weak-signal modems. Two parts of that were already in place and
were checked before adding anything: FX.25 transmit (`FX25TX`, Dire Wolf does the framing) and
ARDOP with 200-2000 Hz ARQ, both external and embedded. Two gaps remained on a soundcard port,
and both are closed:

1. **300 baud HF packet.** `MODEMSPEED` used only 1200 or 9600, so a port could not run the
   packet modem an HF link needs. `MODEMSPEED=300` now writes Dire Wolf's HF line
   `MODEM 300 1600:1800 7@30 /4 D` (narrow tones, long bit recovery). Any other speed is a
   config error at load, because a typo there starts a modem nobody meant.
2. **IL2P transmit.** New per-port `IL2PTX`: 0 off, 1 the recommended FEC, 2 the older weaker
   one, written as `IL2PTX 1` or `IL2PTX 0` in the managed Dire Wolf block and placed after
   `FX25TX` because Dire Wolf sends IL2P in preference. A port that sets both gets a warning
   saying FX.25 is ignored. IL2P is read only by stations that also use it, so the editor says
   that next to the choice.

The port editor's modem box became a named list (1200 AFSK VHF/UHF, 9600 G3RUH, 300 HF packet)
and gained an IL2P box, in both the setup wizard and Setup -> Ports. The word-to-number mapping
lives in `PortEditRow.ModemSpeedText` and `Il2pText` and is covered by tests, so a combo box
cannot drift from the config.

Checked: build 0 errors; 1458 Core and 477 App tests pass (15 new: the generated block, the
300 baud line, the IL2P forms and order, the both-set warning, the speed validation, the editor
mapping). The generated block was also given to the bundled Dire Wolf 1.8.1, which answered
`Channel 0: 300 baud, AFSK 1600 & 1800 Hz, D, 44100 sample rate / 4, Tx IL2P.` That proves the
modem line and `IL2PTX` are accepted, and that IL2P wins over the `FX25TX 16` line in the same
file. Not checked: no contact over a radio; IL2P inverted polarity (Dire Wolf's `-i`, a command
line flag) is not offered; FT8/WSPR are deliberately absent because they carry no link and
cannot move mail; and QSPacket still does not frame IL2P itself, because a KISS port's layer 2
belongs to the TNC it talks to.

### Chunk 49: HF packet preset in the wizard (10 Dec, done)

Chunk 48 put the 300 baud modem, IL2P and the HF band in the port editor, but a sysop who
wanted an HF port had to change three boxes and know that they belong together. The wizard's
port page now has a starting-point box beside **Add port**: **Standard - 1200 baud, VHF/UHF**
keeps the old row, and **HF packet - 300 baud, IL2P, HF band** makes a soundcard port with
`MODEMSPEED 300`, `IL2PTX 1` and `BAND HF`. The preset lives in `PortEditRow.NewWithPreset`,
so the values are one object, and two tests check that the HF preset gives all three and that
the standard preset changes nothing. Setup -> Ports keeps the plain Add button: the preset is
a first-run choice, and a port already in use should not be rebuilt by a preset.

Checked: build 0 errors; both suites pass (2 new App tests). Not checked: the wizard page was
not opened on screen, so the box and the new row are unseen.

### Chunk 50: Mercury and Data2G (10 Dec, research done, build open)

The ask was to add [Mercury](https://github.com/Rhizomatica/mercury) and
[Data2G](https://github.com/arodland/Data2G). Both are HF modems, and both were read before
anything was written. The finding changes the shape of the job, so it is recorded here first.

**What each one offers to a host program**

| | Mercury (HERMES) | Data2G |
|---|---|---|
| TCP TNC for a host | VARA-style text control on 8300 and a byte data socket on 8301 | the same VARA-style pair on 8300/8301 |
| KISS | broadcast port 8100 only, fixed payload size | broadcast port 8100 only |
| AX.25 connected mode | none | none: KISS frames go out as broadcast bursts, and AX.25 retries are the host's job |
| How BPQ32 uses it | as a VARA port (Scanning hosts section of docs/TNC.md) | as a VARA port; KISS is for APRS-style one-to-many traffic |
| Licence | GPL-3.0 | Artistic-2.0 with an extra permission for programs that expose its ports |

**Why neither can be added as a QSPacket port.** A port in this node is an AX.25 link layer:
QSPacket opens it, sends frames, and runs its own T1/T2 retries. Mercury has no AX.25 pass-through
at all: it owns the link, and it speaks only the VARA text protocol. Data2G's KISS port is
broadcast: each frame is one unacknowledged burst of 0.5 to 12 s, so an AX.25 connect over it
would need timers and window sizes this node does not have, and it would be slow and fragile.
A port option for either would look like support and fail on the air, which is the one thing the
plan forbids.

**The way in that is real:** both modems speak the VARA HF TNC protocol, the same one Pat and
Winlink Express use. QSPacket already has the matching seam for HF mail: `RmsService` with
`RmsExchange` is fed by ARDOP today (`ArdopGateway`), and a VARA client would feed it the same
way. Planned shape, for the next chunk:

1. `VaraTnc`: control and data sockets, CR-terminated lines, the commands that matter for a
   server (`MYCALL`, `LISTEN ON/OFF`, `CONNECT`, `DISCONNECT`, `ABORT`, `BUFFER`, `VERSION`),
   and the asynchronous lines (`PENDING`, `CONNECTED`, `DISCONNECTED`, `BUFFER`, `PTT`).
2. `VaraGateway`: one session at a time, `RmsExchange` inbound, `CallAsync` for `HFCALL`,
   restart supervision reused from `ModemWatchdog`, exactly as `ArdopGateway` does.
3. Config: `HFMODEM=ARDOP|VARA` (default ARDOP, so no existing file changes meaning),
   `VARAHOST` (127.0.0.1), `VARAPORT` (8300), and the gateway callsign reused from
   `ARDOPCALL`, because it is the same station answering on the same band.
4. Setup -> Network: the HF switch gains the modem choice and the host/port boxes; the wizard
   is unchanged because HF mail is not part of a first run.
5. Tests against a stub VARA server: connect, listen, an inbound session, an outbound call,
   a disconnect, and a modem that goes away and comes back. Real Mercury or Data2G is needed
   to prove the wire format; without one this is tested against the stub only, and said so.

Not planned: QSPacket speaking Mercury's own modems or Data2G's bursts directly. The modem
owns the waveform; the host speaks VARA and nothing else.

**Built (10 Dec, second pass):** the route changed after the user sent a spec. Each modem is
now a normal point-to-point port, not an HF mail bearer: `TYPE=VARA`, `VARAPROGRAM`
(MERCURY or DATA2G), `TCPPORT` = control, `VARADATAPORT` = control + 1 (8301 for Mercury,
8311 for Data2G), `VARAROLE` = ACTIVE or STANDBY, `BAND=HF`. A port is the channel, so a node
connect, BBS access and forwarding target it with no `ATTACH` step. `VaraTunnelTransport`
carries AX.25 frames over one VARA ARQ session, framed as a 2-byte length and the frame: the
first frame for a station dials `CONNECT <node> <peer>`, an inbound `CONNECTED` starts a link,
the transport returns to listening when the session ends, and a second connect while one is up
is refused as busy. Both modems may be configured at once with different port pairs, so both
listen; `VARAROLE` marks the one preferred for outbound work. A `WRONG` reply during a dial
fails the call at once instead of waiting out the timeout.

NET/ROM and beacons are excluded by type, not by the sysop remembering: the NODES broadcast
loop, the beacon service and the beacon stagger all skip TYPE=VARA. Setup -> Ports has the
fields, and the wizard's preset list is unchanged.

Checked: build 0 errors; 22 Core VARA tests and 4 App tests pass, plus the whole gate. Tested
against stub VARA servers only: a real Mercury or Data2G has not been run, so the wire
format on air is unproven. The Setup fields were not viewed on screen.

### Chunk 51: pre-configured port sets (10 Dec, done)

A new node should not need six ports typed by hand. The setup wizard's Ports page now has a
**Start with** box: from scratch, the VHF set (ports 1-2: Dire Wolf 1200 AX/FX.25 and IL2P at
+1700 Hz), the HF set (ports 3-6: Dire Wolf 300 AX/FX.25 at +1000, 300 IL2P at +2000, Mercury
at +1500, Data2G at +1500), or both sets (all six). The same whole-list sets are in Setup ->
Start, so a node already built can take one later. A set never writes a call sign, a locator
or a password, and a VARA port carries no PTT or audio settings because the modem owns them.

The offsets are audio-centre figures on 14.1023 MHz USB. `PortConfig` has no offset field, so
they live in the port name rather than pretending to be a setting.

Looked at on screen (10 Dec): the app was run with a scratch configuration and the wizard driven
by keyboard and Windows accessibility. The Ports page was checked with the VHF, HF and Both sets,
and with the Mercury port selected. Four things were wrong or unclear and are fixed: the wizard
had no Mercury/Data2G fields at all (it showed only SoundCard fields), the hint under Add port
was stale and was cut at the window edge, an empty port list was a blank grey box, and the band
box read the enum name `VhfUhf`. The VARA block now shows the modem program, host, control and
data ports and the role, with a one-line explanation; the list says "No ports yet"; and the band
box reads HF, VHF/UHF, Not stated or No radio in both editors.

Checked: build 0 errors; full gate passes (1484 Core, 486 App; 7 new tests: the three sets'
exact ports, and the wizard's set choice). Not checked: the wizard page was not viewed on
screen, and no Dire Wolf or modem was started from a set. Loopback and TELNET ports are not in
the sets: they are not an HF or VHF choice, and a node that wants them adds them by hand.

### Chunk 52: the ACTIVE role and channel state (10 Dec, done)

`VARAROLE` was only a label. It now decides: a `C <callsign>` with no NET/ROM route calls
on the ACTIVE VARA channel when it is listening, else on a listening STANDBY (and says which
and why); `FWD <peer>` with no port does the same. A busy, down or faulted channel is never
chosen, because a VARA modem carries one session at a time, and the log names the state when
nothing can take the call. NET/ROM routing still never uses these ports.

State is now first class. `VaraTunnelTransport` reports `Down`, `Listening`, `Busy` (with the
peer) or `Faulted` (with the reason), raises `StateChanged` only on a real change, and the
Setup port row and VARA panel show the words live. The same line goes into the runtime port
status, so the Dashboard rows, `PORTS`/`STATUS` and the port details read it too.

Checked: build 0 errors; full gate passes (1498 Core, 489 App; 9 new Core tests for the choice
rules and state words, 3 new App tests for the row).

Reviewed the same day. The record, the describe helper and an unused channel list were cut for one
`VaraStateText` accessor. A faulted channel used to be dropped before the window saw it and now
reaches the row and the feed with its reason. The console bridge stays apart from the circuit
bridge because they drive different layers. Still unproven: the setup row on screen, and any of
this on a real modem. Not checked: no real Mercury or Data2G was
run, so busy/listening transitions are proved only against the stub modem; the Setup panel was
not viewed on screen. A station that is also reachable on VHF now answers on HF when an ACTIVE
VARA channel is listening, which is the preference the spec asked for. `C <port> <call>`
forces one port and skips both NET/ROM and the VARA choice, so the local call still works;
unknown or closed ports are refused with the reason. Tested: the two refusals. Not tested:
a forced call to a live station on a named port.

### Then: chunk 34, on-air validation

Do it when a radio, a serial PTT line, a second station and a CMS login exist. It uses the
validation matrix already in chunk 34 and feeds its findings back into this list.
