# Plan 4 — The new sysop experience

**Status:** started — N1 to N8, N10, N11 and N13 done; N9 dropped and N12 not built. The extra steps after the chunks are in "After the chunks". **Owner:** Rob. **Last updated:** 11 December 2026.

**Where this came from:** an outside review of the program as a first-time sysop sees it.
Its main point is right: QSPacket already does most of what a node needs, but it says
too little about what it is doing. The gap is feedback and guidance, not features.
This plan takes the useful parts of that review, checks each against the code, and
puts them in order. The parts that are not worth the work are in the last section,
with the reason.

**Goal:** a sysop who has never run a packet node can get to a working node, and can
tell what is wrong when it is not working, without reading hex or a manual.

## Chunk checklist

N1 to N8, N11 and N13 are done. The "size" column is the order of work, smallest first. The "have" column
says what the program already does today, so no chunk builds a second copy of
something that exists.

| Chunk | What | Size | Have today | Status |
|---|---|---|---|---|
| N1 | **Test PTT in the wizard** | small | Setup has the button and the honest refusals; the wizard had neither | **done** — see the note under N1 |
| N2 | **Licence class beside the callsign** | small | The station panel and every table tooltip show it; the sessions strip and console line did not | **done** — see the note under N2 |
| N3 | **Setup settings in the Ctrl+K palette** | small | Setup has its own search by label and directive; the palette covered screens and commands only | **done** — see the note under N3 |
| N4 | **A "Paper" light theme** | small–medium | Six themes shipped, including the high-contrast Shack; none was light-on-white | **done** — see the note under N4 |
| N5 | **Plain-English notes on port timing** | medium | Config notes explain some directives; TXDelay, TXTail, Persist and Slot had none | **done** — see the note under N5 |
| N6 | **Hardware picker** | medium | Four start presets by radio set, and a per-port kind list; no picker by hardware | **done** — see the note under N6 |
| N7 | **Traffic sparkline on each port card** | medium | The dashboard has minute rates, tiles and a fault list; no per-port history | **done** — see the note under N7 |
| N8 | **Port fault chain** | medium–large | A down port showed one sentence of reason | **done** — see the note under N8 |
| N9 | **Forwarding board** | — | The Forwarding window has per-peer cards, why each item waits, retry and transcript | **dropped** — the list stays |
| N10 | **VU meter and RX audio monitor** | large, needs research | No audio level is measured anywhere in the program | **done** — a relative meter read from Dire Wolf's own output; see N10 |
| N11 | **Assistant that suggests, not just answers** | large, needs care | `ASK` answered questions and `CONFIRM` applied a proposal; nothing watched the log | **done** — see the note under N11 |
| N13 | **"Check this node"** | medium | Ports, licences, warnings and notices each held one part of "is it working" | **done** — see the note under N13 |
| N12 | **Web page as a node manager** | large, security decision | The status page is read-only, off by default, loopback only, token beyond it | **decided** — not built; see N12 |

## Rules for this plan

- The rules of plans 1 to 3 apply unchanged: no saved value, directive or default may
  change; build and both test suites green at the end of every chunk; check at the
  minimum window size and at 125% scaling; update `README.md` when a setting, a menu
  or a window changes.
- Every chunk that shows a fact must show it in **one** place. If the fact exists
  already, move it or join it; do not copy it.
- Nothing in this plan may send a transmission, key a radio or change the node's
  identity without the sysop pressing the button that says so.
- The assistant chunks use fixed rules in code, not the model's opinion. A model that
  guesses at a fault is worse than no suggestion.

---

## N1 — Test PTT in the wizard (small)

**Why.** The most common first-run question is "is my radio actually being keyed?".
Setup can answer it; the wizard cannot, and the wizard is where a new sysop is.

**What exists.** `SetupMenuViewModel.TestPttCommand` keys a port for one second and
reports the result. It already refuses with a sentence when the PTT belongs to Dire
Wolf, when no method is set, and when a serial port is missing.

**Steps**
1. Move the key-up and its three refusals into one helper both view models call. Do not
   copy the logic.
2. Add the button and its result line to the wizard's port page, under the PTT method.
3. Ask the sysop one thing after the test: "Did the radio's TX light come on?" Two
   buttons, Yes and No. A No adds a line naming the usual causes in the sysop's terms:
   wrong COM port, wrong PTT line, radio in the wrong mode.
4. Test: a Dire Wolf port refuses and says why; a serial port with no port name asks for
   one; a No answer writes the causes line.

**Done when:** the wizard keys a radio from its own page, and no test path keys anything.

**Done, 11 December 2026.** The key-up and its three refusals moved to
`PortEditRow.TestPttAsync`, so Setup and the wizard run one copy; Setup's command is now
three lines. The wizard got the PTT method and PTT serial port fields, which it did not
have, plus the **Key PTT 1 s** button and its result line. A successful key asks "Did
the radio's TX light come on?" and Yes or No closes the question: Yes confirms the line
and names audio as the next check; No lists the port, the line, the radio mode and the
cable, in that order. Both windows show the two buttons. Four tests in
`SetupTestButtonsTests`. Not verified: the two windows were not looked at on a screen,
and no test keys a real transmitter.

---

## N2 — Licence class beside the callsign (small)

**Why.** The class explains why one station may use an HF port and another may not.

**What exists.** The station panel shows class and status. Tables show it in a tooltip.
`LOOKUP` and `LICCHECK` answer in the console.

**Steps**
1. Add the cached class to the sessions strip: one short word after the call, or
   nothing when the database has no record. Do not look up on the network from the
   strip; use the cache only, as the tables do.
2. Add the same word to the console's "connected" line.
3. Keep the full sentence in the station panel. The strip gets the word, not the
   sentence.

**Done when:** a session shows its class without a new lookup, and a call with no record
shows nothing rather than "unknown".

**Done, 11 December 2026.** `SessionLine` carries a `Licence` word, and `Text` writes it
in brackets after the call only when it is not empty: `N0AAA (General) · BBS · VHF ·
4m 00s`. `NodeStateViewModel.TickSessions` fills it from one new hook,
`LicenceWordFor`, which the main window wires to the same cache the table tooltips use,
so the once-a-second refresh looks nothing up. The console's connected line gained the
same word: `Connected to W1ABC (General) on 3 VHF (tab 2).` A call with no cached record
gets no word and no "Unknown". The word itself is one function,
`LicenseTooltip.Word`. Three tests: the strip line with and without a word, the word
function, and the strip taking the word from its hook. Not verified: the strip and the
console line were not looked at on a screen.

---

## N3 — Setup settings in the Ctrl+K palette (small)

**Why.** Two searches is one too many. A sysop who types `PTT` in Ctrl+K should land on
the setting, not be told to open Setup and search again.

**What exists.** `CommandPalette.Catalogue` holds screens and node commands.
`SetupMenuViewModel` holds the setting catalogue with label and directive, and its own
filter.

**Steps**
1. Build palette entries from the Setup catalogue at start, one per setting, with the
   key `setup:<tab>:<directive>`.
2. Teach the palette's screen handler to open Setup on that tab and put the cursor in
   that field. Setup search already does the second half.
3. Cap the list as the palette already does; settings must not push screens off it.
4. Test: typing a directive finds its setting, and choosing it opens the right tab.

**Done when:** one box finds screens, commands and settings, and the Setup search box
still works as before.

**Done, 11 December 2026.** `PaletteItem.Setting` makes an entry whose key is
`setup:<tab>:<directive>`, and `SetupMenuViewModel.PaletteEntries()` builds one per
setting from the same catalogue the window's search uses, leaving out the two Start
actions that are buttons, not fields. The palette searches screens, commands and those
settings in one list. An empty box still lists only the screens and commands, so the
settings cannot bury them; typing joins them in. Choosing a setting asks for
`setup:<tab>:<directive>`, which the main window splits: the tab opens, then
`SetupMenuWindow.ShowSetting` finds the catalogue hit and reuses the window's own
`Reveal`, so the field is shown, scrolled to, focused and flashed exactly as a Setup
search hit is. A directive that moved still opens its tab. Four tests: one entry per
setting, a directive found through the palette, the chosen entry asking for the right
tab and field, and the empty box listing only screens and commands. Not verified: the
field was not focused on a screen.

---

## N4 — A "Paper" light theme (small–medium)

**Why.** A dark theme suits a shack at night. Many operators read better on light
paper, and the Shack preset is high contrast but still black.

**What exists.** `ThemePresets.All` has six entries. Every colour comes from the
palette, and the derived shades follow it, so a light palette is possible without
touching a window.

**Steps**
1. Add a "Paper" preset: near-white surface, white panel, dark text, one strong accent.
2. Run the contrast test over it, as the other presets are run. Fix the palette, not the
   test, if it fails.
3. Look at the four windows with the most colour: main, Setup, Applications, Dashboard.
   Any hard-coded colour that does not follow the palette is a bug to fix in this chunk.
4. Add the preset to the theme list in the Setup menu and to `README.md`.

**Done when:** the contrast test covers seven presets and passes, and no window keeps a
dark shade when Paper is selected.

**Done, 11 December 2026.** "Paper" is the seventh preset: warm-white surface, white
panel, dark ink, a blue accent and dark green, red and amber lamps. Adding it found one
real bug: the derived quiet shades were lifted toward **white** until they could be seen,
which on a light surface fades them instead. `AtLeast` now moves a shade away from its
background, toward black on a light surface and white on a dark one, so the five dark
presets keep exactly the shades they had and Paper gets dark grey quiet text. No window
had a hard-coded colour: a search of the views finds none, and every colour in
`NodeTheme.axaml` is a palette default that `AppTheme.Apply` overwrites. The theme picker
lists presets from `ThemePresets.All`, so Paper appears with no list to edit. Five tests:
the four contrast checks now run over Paper, plus a test that Paper is the light one and
its ghost shade is dark ink. Not verified: no window was looked at with Paper selected,
so the four busiest windows still need an eye.

---

## N5 — Plain-English notes on port timing (medium)

**Why.** TXDelay, TXTail, Persist and Slot are the four numbers a new sysop is most
likely to get wrong, and the program explains none of them.

**What exists.** `ConfigNotes` explains some directives in a banner. Setup has inline
checks and a pre-save summary.

**Steps**
1. Write one sentence per directive, in the sysop's terms, in `ConfigNotes`. Example:
   TXDelay is how long the radio takes to go from listening to talking; too low and the
   start of the packet is cut off.
2. Show the sentence as a tooltip on the field label, and in the notes banner when the
   directive is in the file.
3. Add a starting value beside each: the one Dire Wolf and BPQ both use.
4. Do not add a "fix it" button here. N11 is where a suggestion earns one.

**Done when:** each of the four fields explains itself on hover, and the wording is
tested as a plain string.

**Done, 11 December 2026.** The four sentences live once, in `PortTimings`: what each
value does and the usual starting value (300 ms, 10 ms, 100 ms, 63). Setup's four field
labels take their tooltips from `PortEditRow.TxDelayHint` and its three neighbours, so
the window and the wizard show the same words. `ConfigNotes` adds one Info note per port
that sets any of the four, naming the values and explaining each: `Port 1 (VHF) sets
TXDELAY=200 ms, SLOTTIME=100 ms.` A port with no timing lines gets no note, and Info
keeps the note behind every warning and error in the banner. Writing it found a real bug:
the Persistence tooltip said "How long a heard route stays valid before it ages out",
which is a NET/ROM idea, not PERSIST. It now explains backoff. The wizard gained the
same three tooltips it was missing. No fix-it button. Four tests: one note per port,
a note never outranking a fault, every directive having a sentence and a usual value.
Not verified: no tooltip was seen on a screen, and the banner text was checked as a
string only.

---

## N6 — Hardware picker (medium)

**Why.** A new sysop knows the box on the desk, not the word "KISS". The wizard asks
for the word first and the box second, which is backwards.

**What exists.** `StartPreset.All` gives four starting points by radio set. The wizard's
port page has a kind list (soundcard, TCP modem, serial TNC, loopback).

**Answer, 11 December 2026:** the question itself needs new words before the page order
can be decided. An early title, "What did you buy?", assumed the sysop bought a box,
which is wrong for someone running a modem program on the same computer. The wording
was written first, with the five choices named in the sysop's words; the page order
followed.

### The wording, agreed 11 December 2026

Heading, in one line: **How is the radio connected?**

Under it, one sentence: **Pick the closest one. QSPacket sets the port for you, and you
can change every value later.**

The heading was "How does this computer reach the radio?" at first. Rob asked for
different words on 11 December 2026. The new heading asks about the connection, so it
fits a cable, a modem program and a club node, and it is shorter.

The five choices, in the order a new sysop is most likely to meet them. Each label is
what the button says; the line under it is what the wizard shows once it is chosen.

| Label the sysop reads | What it sets | Line shown after the choice |
|---|---|---|
| **A soundcard interface** | Soundcard port, Dire Wolf started by QSPacket, 1200 baud, band VHF/UHF | "A box such as a DigiRig or a SignaLink, plugged into the radio and this computer's USB. QSPacket runs Dire Wolf to do the modem work. Set the PTT method on the next page." |
| **A TNC with a serial cable** | Serial port, 9600 baud, band VHF/UHF | "A box such as a Kantronics, TNC-X or MFJ with the modem inside. QSPacket talks to it over a COM port. Choose the COM port and the speed the TNC uses on the next page." |
| **A modem program on this computer or another one** | TCP port, address 127.0.0.1, port 8001, band VHF/UHF | "Programs such as Dire Wolf or QtSoundModem. QSPacket connects to the KISS port the program listens on. 8001 is the usual one." |
| **A Mercury or Data2G modem** | VARA port, address 127.0.0.1, control 8300, data 8301, role STANDBY, band HF | "The modem program holds the radio. QSPacket connects to its control and data ports. Start the modem before the node." |
| **No radio yet** | Internal loopback port | "A loopback port carries frames between two ends on this computer, so you can test the node with no radio. You can add a radio port later." |

Two rules for the wording:

- No choice says "buy", "purchase" or "own". Many sysops run a club node, a borrowed
  radio or a test setup, and none of those is a purchase.
- A brand appears only as an example after the plain name, so a sysop who does not know
  the brand is not stopped. "Soundcard interface" comes first; "DigiRig, SignaLink"
  follows.

The "No radio yet" choice is not a refusal: it makes a loopback port, which the wizard
already offers, so the new page never leaves a sysop stuck.

### Page order — recommendation

**Put the question on its own page, before the Ports page.** Reasons:

1. The answer sets four things at once: the kind, the address or device, the speed and
   the band. Meeting it above the kind list would give the sysop two controls that set
   the same value, and the second one could undo the first without saying so.
2. The Ports page currently starts with the port set and the Add port row. A new sysop
   has to read both before reaching anything they can answer. One question with five
   buttons is shorter than that.
3. A page of its own can say "you can change every value later" once, at the top, and
   not repeat it beside each field.

The cost, stated plainly: the wizard's six pages become seven, so `PageTitles`, the
stepper and the README's list of steps change in the same commit. The stepper test
compares the titles to the steps rather than counting to six, so it follows the change
with no rewrite. That is a real cost and it is why this waits for Rob's yes.

**Steps, once the page is approved**
1. Add the page between Station and Ports, with the heading and five labels above. The
   choice writes the port on the following Ports page; it never replaces a port list a
   sysop already made.
2. Show the "Line shown after the choice" under the buttons, and show the values it set
   on the Ports page in one line, so the sysop can see what was chosen for them.
3. The choice sets the port only. It does not set a callsign, a locator or the internet
   switch. A preset that invented an identity is the one thing this must not do.
4. Test: each choice produces the expected kind and defaults; the last choice makes a
   loopback port; a second visit does not duplicate a port.

**Done when:** a sysop with a DigiRig on the desk can reach a configured soundcard port
without knowing the word KISS, and a sysop with no radio can still finish the wizard.

**Done, 11 December 2026.** The Radio page sits between Station and Ports, so the
wizard now has seven pages and `PageTitles`, the stepper and every `Is*Page` index moved
with it. The five answers are `WizardHardware` records in one list, `HardwareChoices`,
and each carries the line it shows; they set the port through one `ChooseHardware`
command. The answer makes a new port only when the page has not made one yet, and then
updates that same row, so a second visit cannot duplicate a port. A port the sysop made
by hand is never replaced: the answer adds a row below it. The chosen line appears under
the buttons, and the Ports page opens on the row that was set. No callsign, locator or
internet switch is touched. Eight tests: the page order and five answers, each answer's
kind and values, a second answer changing the same row, and a hand-made port left alone.
Not verified: the page was not looked at on a screen.

---

## N7 — Traffic sparkline on each port card (medium)

**Why.** A rate number says how busy the port is now. A small graph says whether the
traffic is steady or bursty, which is the question a sysop actually asks.

**What exists.** The dashboard keeps rolling-minute rates, and the tile column has a
bar. There is no per-port history.

**Steps**
1. Keep 60 one-second buckets per port in `DashboardFeed`: frames in, frames out.
2. Draw a 60 px bar strip on the port card from those buckets. Two shades, in and out,
   from the palette. No axis, no labels, no legend; the card already shows the totals.
3. A port that is down shows a flat line, not an empty box, so the card does not jump.
4. Test the bucket roll: a known sequence of counts gives the expected series.

**Done when:** each open port has a sparkline that moves with traffic and stops when
the port stops.

**Done, 11 December 2026.** `PortSparkline` keeps 60 one-second buckets of frames in and
out and draws 30 marks of two seconds each, in block glyphs, under the station line.
Since the compact card was tightened the line lives inside Details, so the card stays
three lines tall. Two differences from this plan, both deliberate: two seconds share one
mark because thirty fit a card where sixty would not, and the line is drawn with
monospace glyphs rather than a custom control, which keeps it readable at the 12 px
floor and costs no new drawing code. Heights scale to the busiest mark in the minute,
because the card already shows the totals; a port with no traffic is a flat line of the
lowest mark, never an empty box. The counters are sampled once a second in
`DashboardFeed`, and the row is passed the rendered line through one
`SparklineProvider` hook; the port row signature includes the line, so a change
redraws the card and an idle port does not. A counter that goes backwards, as it does
when a port restarts, counts as no traffic. Five tests: a flat line before traffic,
frames landing in the newest mark, traffic ageing out after a minute, counters going
backwards, and one line per port. Not verified: the line was not looked at on a screen,
so its width on a narrow card still needs an eye.

---

## N8 — Port fault chain (medium–large)

**Why.** "Port 3 is down: cannot open COM3" names the fault but not where it sits. A new
sysop cannot tell whether to check the cable, the modem program or the configuration.

**What exists.** Each port reports one reason.

**Steps**
1. Model the chain in Core: node, port, transport (Dire Wolf, TCP, serial), device. Each
   link has a state and, when it fails, the reason it failed.
2. Fill it from what the port already knows. Do not invent a link that was not tried.
3. Show it on the port card as a short row of named links with a state word, and the
   failing link's reason under it. Words, not only colour.
4. Test: a closed TCP port fails at the transport link; a missing serial port fails at
   the device link.

**Done when:** a down port names the link that failed, and no state is shown that the
node did not observe.

**Done, 11 December 2026.** The failure stage is recorded where it happens, not guessed
from the message afterwards: `PortManager` marks the link as failed when the transport
could not be made, and the device when a serial open fails, so the recorded stage is a
fact of the attempt. `PortStatus.FailedStage` carries it and is cleared when the port
comes up. `PortFaultChain` then builds the chain for the port card: **Node**, the
**port**, the **link** named in the config (Dire Wolf, the modem at `host:port`, the
serial link or the peer) and the **device** when there is one (the COM port or the audio
device). A down port shows one line, for example `Node up · Port vhf down · Serial link
not checked · COM3 failed`, with the failed link's reason under it in the warning
colour. A port that is down for a reason outside the chain, such as an AXUDP link
switched off in Setup, shows the port as down and every later link as "not checked":
nothing is called failed unless the open attempt said so. Seven tests: serial failure at
the device, a closed TCP port failing at the link, a soundcard failure naming Dire Wolf
and its audio device, an up port with no failure, a down port with no recorded stage,
and two through `PortManager` that check the recorded stage. Not verified: the line was
not looked at on a screen. The App suite failed once during this chunk and then passed
583 of 583 three runs in a row; the failure was not named in the output, and it is the same headless flake seen before.

**Follow-up, same day.** The failed link now also says what to check, in the sysop's
words, on a muted line under its reason: the cable and the TNC for a COM port, starting
Dire Wolf for the soundcard, the modem program and its port number for TCP and VARA, the
peer address for AXUDP, stop and start for a loopback. The hints live beside the links in
`PortFaultChain`, so there is one copy, and a link that did not fail gets none: an up
port, or a down port with no recorded stage, shows no advice. Five tests, including one
that holds every hint to 90 characters.

---

## N9 — Forwarding board (dropped on 11 December 2026)

**Answer:** no board. The list stays as the only view. Rob's reason: the window already
says why each item waits, so a second view of the same facts is extra work with no new
answer. The steps below are kept as a record of what was considered; none of them is to
be built.

**Why it was proposed.** The queue is the most cryptic screen in the program. A board of
three columns answers "what is waiting, for whom, and what just went" without a
sentence of jargon.

**What exists.** The Forwarding window already has per-peer cards, next attempt, why it
waits, retry state and a transcript. Most of the data for a board is there.

**Steps**
1. Add a board view beside the existing list: local mail, outbound by peer, done in the
   last 24 hours. The list stays; the board is a second way to see the same facts.
2. Move a message between columns on the existing state changes, not on a new one.
3. Keep the per-peer actions on the card. A board that cannot act is a picture.
4. Test the column a held, waiting and forwarded message lands in.

**Done when:** (not to be built) the board and the list never disagree, and the board
adds no new state.

**Decision:** dropped. No board is to be built, and this chunk does not wait for
anything.

---

## N10 — VU meter and RX audio monitor (large, needs research)

**Why.** Soundcard calibration is the most common failure, and the program gives no
level at all.

**What exists.** Nothing. `ArdopAudio` plays and records for ARDOP; it does not measure.
For Dire Wolf ports, Dire Wolf owns the audio device, so the program cannot open it a
second time on Windows.

**Research first, before any code**
1. Does Dire Wolf report a level, in its log or on a control port? If yes, read that.
2. If not, can the wizard offer a one-off calibration that stops Dire Wolf for ten
   seconds, opens the device itself, measures and closes it? Say plainly on screen that
   the port is paused.
3. If neither works, the honest answer is a setup instruction with a named free tool,
   not a meter that only works on some ports.

**Done when:** a decision is written down with its evidence. Do not start the meter
until that decision exists.

**Research answer, 11 December 2026.** Yes, Dire Wolf reports a level, but it is relative
and not calibrated. Two forms: every heard line carries `audio level = 52(13/8)` (overall
level, then mark and space strengths for AFSK), and `-a n` prints device statistics every
n seconds, including `receive audio level CH0 90`. The User Guide says plainly that the
level is not calibrated and is for comparing stations (typical stations around 50) and
for troubleshooting. Another program can read either form from Dire Wolf's stdout or its
log; the AGW and KISS interfaces do not carry it, and there is no documented calibration
interface.

**Decision:** build it, but as a *relative* meter read from Dire Wolf's own output, not
by opening the audio device. Reasons: the device belongs to Dire Wolf on Windows, a
second open is not possible, and the program must not stop the port to measure it. The
form: parse the heard-line level and the `-a` statistics the process already writes, and
show the number with its source, as `52 (relative, from Dire Wolf)` — the same words on
the port card and in the details panel. It is relative, not dBm, and no word such as
"good" is invented, because the level is not calibrated. A port whose modem reports
nothing shows no level line rather than a fake meter.
Steps and tests to be written before code; the wizard's calibration page is the place it
helps most.

**Done, 11 December 2026.** `DireWolfProcess` reads its error stream line by line instead
of to the end, because reading to the end keeps the number behind a pipe nobody drains.
It keeps the level from `audio level = N` and exposes it; `PortManager.AudioLevel` reads
it by port; `PortDiagnostics` puts `42 (relative, from Dire Wolf)` on the details panel and
the port card shows the same line under the last-frame age. A port whose Dire Wolf has not
reported shows nothing, and no other kind of port has a level. Four tests: the heard line,
case and spacing, other lines, and a level that was never reported. Not verified: a real
Dire Wolf, which is not on this machine; the parser is checked against the documented
line shape.

---

## N11 — Assistant that suggests, not just answers (large, needs care)

**Why.** The assistant can answer "why is my port down?" but only when asked. A new
sysop does not know what to ask.

**What exists.** `ASK` answers questions. `CONFIRM` applies a proposed change. Notices
cover new mail, an inbound connect and a port going down.

**Steps**
1. Write fixed rules, in code, over facts the node already has: a port down for more
   than a minute, five failed outbound connects in ten minutes, an assistant model file
   missing, a licence database with no records when a check was asked for. No model
   call in the rule.
2. Each rule produces one notice with a sentence and, at most, one button: "Show the
   port", "Show the log", or "Suggest a change".
3. A suggested change goes through the existing proposal and `CONFIRM` path. The
   assistant may propose one value and must name the directive and the old and new
   value. It never writes on its own.
4. A rule that fires more than once an hour is capped and says so.

**Done when:** each rule has a test with the facts that should fire it and the facts that
should not, and no path from a rule to a write skips `CONFIRM`.

**Done, 11 December 2026.** Six rules live in Core `AssistantRules`, all over facts the
node already has and with no model call: a port down for a minute (the sentence repeats
the reason and names the link N8 recorded), a port that went down three times in ten
minutes (flapping), a node that has sent no frame for an hour while a port is up, a port
whose `TXDELAY` is 0, which proposes the usual 300 ms for 1200 baud, five failed
outbound connects in ten minutes, and a licence check asked for while the database had
no records. Each suggestion
arrives as a notice of its own kind, on by default and switched in View → Notices, with a
sentence and at most one button: **Show port** opens the dashboard and that port's
details, **Show log** opens the log, **Propose change** puts the change in the bar. A
suggestion that only explains has no button at all.

The `TXDELAY` rule is the one that uses the existing proposal and `CONFIRM` path. Its
button fills the same bar the assistant's own proposals use, reading `TXDELAY=300 (port
1, was 0)`: the directive, the old value and the new value, so nothing is hidden. Enter
in the bar applies it exactly as Enter applies a proposed command; Escape drops it and
writes nothing. The rule itself never writes: the value is set only in the confirmed
handler, checked against the port and a sane range, saved to the configuration, and the
console says the value took effect when the port next opens. It is a single value on a
single port; there is no path from a rule to a second change or to a file.

Deviations from the steps, all deliberate:

- **The two missing facts were added the same day.** `NodeRuntime` keeps the last 20
  failed connects (a locked ring, `NoteConnectFailure`), and `CommandProcessor` counts a
  `LOOKUP` or `LICCHECK` made while no database or no records were loaded. The two rules
  read those, so no rule scrapes a log line. The failed-connect count is kept once, in
  `SessionManager.ConnectAsync`, so the desktop Connect bar, the console's `C` command, an
  RF caller's `C`, NET/ROM and forwarding all add to the same fact. A call that is
  cancelled (the operator typed BYE) or that times out is not counted: a station that
  would not answer and an operator who changed their mind are different events. A third
  test proves a live outbound call counts nothing, and a fourth types `C 2 W1ABC` at a
  real station console, on a running port with no listener, and checks both the
  "Connect failed: No AX.25 listener..." reply and the count.
- **Only one change is proposed, and only one value can be proven.** `TXDELAY` 0 is
  wrong for every mode: the modem starts data before it is on the air. The rule names the
  one value the packet standard uses at 1200 baud and nothing else. No other fact the node
  keeps comes with a value the node can prove is right, so no other rule proposes one.
- **The hourly cap is silent.** The same suggestion about the same port is held back for
  an hour, but no sentence counts down to the next one: the cap is there to keep a fault
  that stays true from talking every second, not to be content.

Twenty-six tests: fifteen on the rules (the ten below, plus five failures fires and four
does not, old failures age out of the ten-minute window, an empty database answers a
check once and only when a check was asked, and the failure ring keeps 20 oldest first),
one on the ring in `PortTests`, and ten in the App (five on the notice adapter, and five
on the bar: it names the directive and both values and writes nothing until Enter, Enter
writes the one value and says so, Escape writes nothing, a value that does not parse is
refused, and a port the config does not have is refused). The ten below are: a port down
a minute names the reason and the failed link, a port already down at the first reading is
not news, the same port speaks once an hour, three downs make a flap and it does not
repeat, a silent hour with a port up fires, a quiet node with no port up does not, a
`TXDELAY` of 0 proposes `TXDELAY=300` with both values named, a usual or absent value
proposes nothing, the proposal is held to once an hour, and the notice setting defaults
to on).
The menu test that counts computed headers now expects eight. Not verified at the time: no
suggestion or bar had been looked at on a screen, and the silent-hour rule was only tested
with a supplied quiet time, not by leaving a node alone for an hour. The screen check below
covered the bar and its button; the silent-hour rule is still only tested with a supplied
time.

---

## N13 — "Check this node" (medium, added 11 December 2026)

**Why.** The dashboard shows counters, the cards show faults and the banner shows notes,
but nothing answers the one question a new sysop asks: is this node ready? A sysop can
read every panel and still not know whether to try a connection.

**What exists.** Every fact the answer needs: the callsign, the ports and their fault
chain, the licence database, whether the assistant model is present, and each soundcard
port's audio device and PTT method.

**Steps**
1. Put a `Check this node` button in the station card.
2. Build the report in Core from plain values, so it needs no node to test: one line per
   fact, marked `ok`, `FAIL` or `--`, problems first.
3. One sentence under it that counts the problems and says what to do next.
4. Every failing line names where the fix lives, in the window's own words (Setup,
   Station tab).
5. The check runs nothing: no port opens, no radio is keyed, no frame is sent.

**Done when:** pressing the button answers "is it ready?" in the console, a problem line
names the fix, and a test proves the check opens nothing.

**Done, 11 December 2026.** `CheckReport` and `CheckFacts` live in Core
`Node/NodeCheck.cs`; the report has one item per fact and sorts problems first, then notes,
then what is right. The button sits in the station card under the uptime line, and its
command builds the facts from the running node: ports with the same fault advice the card
shows, the licence record count, whether the assistant is on and its model present, and
each soundcard port's PTT method and audio device. The console prints `Node check`, the
lines, then one sentence: all passed, or how many need the sysop. The check holds no
state and changes nothing; the tests build the report from values only. Eight Core tests
(ready node passes, no callsign, a down port with the chain's advice, an empty database, a
missing database as a note, assistant model missing versus off, a soundcard port with no
PTT or audio, and problems sorted first with a counted summary) and two App tests (a blank
node is told what to fix; a configured node still shows the licence note). The button and
the two-row console toolbar were seen in headless screenshots at 1400x900 and 960x600.

---

## N12 — Web page as a node manager (large, security decision)

**Why.** A node on a Raspberry Pi is easier to manage from a phone than from a desktop.

**What exists.** A read-only status page: off by default, loopback only, token beyond it,
counts only, GET and HEAD only.

**This is a security decision before it is a feature.** A manager that can change the
configuration is a remote write path into the node. Before any code, answer:
1. Does the program want to be reachable from outside the shack at all?
2. If yes, what proves the caller is the sysop: the existing token, a password, or
   nothing new?
3. What may a remote caller change, and what must always need the machine in front of
   the sysop?

If the answers are not clear, stop. The read-only page already covers the common case:
"is my node up, and is anyone using it".

**Recommendation, 11 December 2026:** close N12 as "no", rather than answer the three
questions. The read-only page already answers the question a phone is actually used for,
and every reply to question 3 is a new remote write path with its own proof-of-sysop
problem. Rob has not answered yet; until he does, this stays unbuilt.

**Decision:** not built. The plan records it as closed so it stops waiting as an open
item: no remote write path is added, and the read-only status page is unchanged. It
reopens only if Rob asks for a phone manager by name, and then the three questions above
come first.

---

## Screen check and where each fact is reported (11 December 2026)

A headless render with Skia (`window.CaptureRenderedFrame()`) produced real pixels of the
main window at 1400x900 and at its 960x600 minimum, and of Setup, on 11 December 2026. The
pictures found one real defect: at the minimum width the console toolbar pushed **Find**
and **History** past the panel edge, where they could not be clicked. The toolbar is now
a docked title with a wrapping button row, so those two fall to a second line at 960 px;
a new screenshot after the change shows all six buttons.

**125% scaling, checked 11 December 2026.** Headless DPI is fixed at 1.0, so the check
copied what a 125% screen leaves rather than the DPI itself: the main window at 1200x750
(the smallest area a 1366x768 laptop has at 125%), Setup at 700x560, and the wizard at
640x520. That found real clipping, and comparing 100% with 130% then found a worse fault:
**the text-size setting only changed its own number.**

The window binds the text size to a `LayoutTransformControl`, and the view model made a
new `ScaleTransform` on every notification. The control followed only the first one, so
the layout stayed at 100% while the menu said 130%: the two screenshots were identical.
The scale is now one transform object whose values change, which the control does follow.
With that fixed, two things in the same path were wrong and are gone: a second render
transform on top drew the content twice and cut the right and bottom edges, and an outer
scroll viewer changed how the content was measured and made it larger than the window.
One transform is what the window needs.

The floor is now the design size, 1200x780, grown by the text size; it was 960x600, which
never fitted the three columns. The window is fitted to the screen's work area when it
opens, so it cannot open taller than the desktop.

That leaves the case where the screen is smaller than the scaled floor: a 1366x768 laptop
at 125% gives about 1093x614, and at 130% text the floor is 1560x1014. The window is
clamped to 1093x614, and the layout would then be arranged at 841x472, far below the
1200x780 it was designed for, so panels clipped. The scaled root now sits in a scroll
viewer and keeps its base layout as a minimum, so that case scrolls instead of squeezing:
the content is exactly the base size times the text size (1560x1014 at 130%) and both
scroll bars are automatic. A capture at 1093x614 at 130% showed the top-left of a complete
window with a horizontal bar, and a second capture scrolled to the far corner showed the
command bar, the status bar and the whole right panel, so nothing is unreachable.

Getting that minimum to hold took one more correction. The first attempt put it on the
transform control, and the measured extent came out at 1454x838, not 1560x1014: the
control reports its child's size through the transform and the minimum on it did not
survive that. The minimum now sits on the content panel itself, in layout units. Its
1200x780 value lives once, in `ShellLimits`, and the window's floor multiplies it, so the
XAML no longer carries a second copy. The window's own start size is bound too: it opens
at 1200x780 at 100% and at the design size times the text size after a zoom, instead of
the literals `Width="1200" Height="780"` that were left in the window markup. `SmallWindowScrollTests` holds both ends: the small
window's extent is exactly 1560x1014 at 130% with both bars automatic, and a 1600x950
window at 100% stretches to fill it, with no scroll bars. The console toolbar also left a stray
separator tick at the start of its wrapped second line; it is gone. Setup and the wizard
were looked at at their smallest sizes and needed no change: their body scrolls, and the
footer buttons stay whole. A 130% frame at 1560x1014 first showed the right panel drawn
outside the window: the transform measured its child with the window's own width and then
scaled it, so at 130% the content took 1560 layout units and drew 2028. The content now
has a maximum width of the viewport divided by the text size, so the start window holds
the whole layout at any size and a larger window still stretches to fill. A second frame
shows the right panel whole. `SmallWindowScrollTests` holds this end too: at 130% the
start window has no sideways extent.

The wizard's Ports page was captured with a soundcard port selected. **Listen 10 s** and
its whole answer — `Heard nothing on hf in 10 seconds. Check the antenna, the squelch and
the audio level, then listen again.` — are visible, wrapped and above the footer. The
port list sat in the middle of the tall form, because a fixed-height list stretches and
is then centred in its row; it now sits at the top, beside the fields it selects.

The port card has now been captured with real ports. A harness writes a config with two
ports and calls `StartAsync`, so the node opens them for real: a serial TNC on COM254,
which is not on this machine and fails at the device, and a loopback port, which opens.
The card then shows what a sysop sees: vhf down with the chain on three wrapped lines
(`Node up · Port vhf down · Serial link not checked · COM254 failed`), the reason on the
failing hop, the advice `Check that the cable is seated and the TNC is switched on.` on two
lines, and the sparkline under the header with real counters behind it. The `Check this
node` button and the Details, Traffic and Restart buttons are whole at 1200 wide, the
floor, and at 130%. Nothing in the card clipped. A new frame shows the rest of the card's
lines: `no frame yet` under the loopback's sparkline, `52 (relative, from Dire Wolf)`
under it (the level is put there for the picture, because no Dire Wolf runs on this
machine), and **Try again** under the serial port's advice, enabled.

The console did clip on the same frame, which is why it changed: real log lines carry the
whole serial error, and a style set `NoWrap` while the console turns horizontal scrolling
off, so the end of a line ran past the edge. Lines now wrap, and each row is capped at the
console's width, because the list measures a row at the length of the whole line and
wrapping needs a finite width to start. The first cap named the list's own scroll viewer,
which an item template cannot see, so the cap quietly stayed infinite and the lines still
clipped; a frame at 130% showed it. The cap now comes from the list itself, with room for
its padding, and the same frame wraps both long serial lines in full.

What the pictures still do not cover: DPI is fixed at 1.0 headless, so true OS scaling is
approximated by the smaller layout area; window chrome, dialogs and popups are not
captured.

Where each fact is reported, after N8, N11 and N13, so nothing is said twice by accident:

| Fact | The one place it is worked out | Where it is read |
|---|---|---|
| Port state, reason, failed link, advice | `PortStatus` + `PortFaultChain` | Port card; the port-down notice; the node check |
| What a compact port card offers | `PortRow` (`IsFault`, `CanRestart`) | Details and Traffic always; Try again only when the port has failed; Restart and the sparkline inside Details |
| A fault worth a sentence | `AssistantRules` (fixed rules, no model) | Notices |
| A condition of the configuration | `ConfigNotes` | The banner |
| Is the node ready | `CheckReport` | The console, on the button |

The four surfaces read the same computed values; none of them computes a second answer.
The timing explanations in `ConfigNotes` and the `TXDELAY` proposal in `AssistantRules`
both name the same directive, but they do different jobs: one explains a value that is
set, the other offers a value that is missing, and the proposal fires only at 0.

---

## Not planned, and why

- **Command palette as the only way in.** The palette is a shortcut, not a menu. Keep
  the menus, and let the palette reach settings (N3).
- **A second kind of "Easy Reply".** The mailbox already has Write… with To, Subject and
  Body, and it builds the BBS command for the sysop. Nothing to add.
- **Safe mode "after three crashes".** The program already starts in safe mode after any
  unclean stop, which is stricter and simpler than counting to three.
- **A forwarding board beside the list (N9).** The list already explains why each item
  waits. A second view of the same facts adds work and no new answer.
- **A model-driven "natural language log" search.** The log viewer already filters by
  severity, category and text. A model in front of it would be slower and less exact;
  the assistant can already be asked in plain English.
- **Theme presets beyond one light theme.** Six dark presets and one light one is
  enough. A preset per taste is a maintenance cost with no new capability.

## After the chunks (11 December 2026)

With N1 to N13 closed or dropped, these eight steps came next, ranked by what a new sysop
gains. Each is one commit.

1. **A visual guard, not only a capture.** The port card is now rendered in a test with
two real ports (a loopback and a serial TNC on a missing COM port) and the test checks
that the fault chain and the advice stay inside the card, that **Try again** is there, and
that the long serial error in the console wraps. It also moves to the 130% start window:
there the same line must still wrap, and the root viewport must equal the content extent,
so the row cap and the scaled width cannot break again unseen. Most chunks ended with
"not verified: not looked at on a screen", and both bugs found that way would have failed
this test.
2. **Try again on the faulted link.** The advice named a cable or a program and then
stopped. A down port now carries the button under the advice, and a restart of a down port
skips the confirmation because nothing is dropped.
3. **Copy report.** The node check can be copied as one block, from the same builder the
console uses, so the two cannot disagree.
4. **Listen 10 s in the wizard.** Test PTT proved the radio keys; nothing proved it hears.
The wizard's port page reads the running node's counters for one port over ten seconds and
answers in one sentence. It transmits nothing and refuses honestly when the node is not
running or the port is down. Four tests on the words.
5. **Last-frame age.** An open port says how long since its last frame, because a flat
sparkline cannot tell quiet from dead. Four tests on the words and on the down-port case.
6. **The Dire Wolf path.** A soundcard fault now names the path the node will run, and
Setup can open that folder. The advice keeps its one-line length by naming the bare case
beside QSPacket or on PATH.
7. **The App suite's waits.** The unnamed failure was not reproduced in three full runs.
The two fixed sleeps in the smoke tests that waited for layout were replaced with a
condition and a generous timeout, so a slow machine cannot turn them into a flake. The
1200 ms tick test still waits for a real timer on purpose.
8. **N12 closed** as not built, and N10 built as the relative meter the research chose.

Not verified: a real screen, a real Dire Wolf and a real radio. DPI is fixed at 1.0 in the
headless tests, the audio level is checked against the documented line shape, and the
wizard's Listen button needs a running node to be seen at work.

## Answers from Rob, 11 December 2026

1. **N6 page order:** done. The page needed new words first, because an early title did
   not fit a sysop who runs a modem program on the same computer. The wording is now
   "How is the radio connected?", and the question has its own page before Ports. Rob
   asked for different words on 11 December 2026, and the heading and lead sentence
   changed to the ones under N6.
2. **N9 board:** no. The forwarding list stays as the only view, and the board is
   dropped.
3. **N10 and N12:** both stay in the plan, marked as waiting. N10 waits on a research
   decision about reading the audio level. N12 waits on the security decision about a
   remote write path. Neither starts before its answer is written down here. (Later:
   N10 was built as the relative meter the research chose, and N12 was closed as not
   built.)
