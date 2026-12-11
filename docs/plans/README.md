# QSPacket UI plans

Three plans, split into chunks that fit one working session each. Every chunk
lists the files it touches, the steps, and a "done when" line.

| Plan | File | What it covers | Status |
|---|---|---|---|
| 1 | [Bug fixes](01-bug-fixes.md) | Wrong state, lost values, actions that need a warning. | **Done** — B1 to B7; B4 did not reproduce |
| 2 | [Menu system and Setup navigation](02-menu-system.md) | Menus that reach every setting, Setup search that opens the field, and the modem checklist. | **Done** — M1 to M6; no modem row run on hardware |
| 3 | [General UI and GUI](03-ui-gui.md) | Text styles, the main window, and each window's layout and reading order. | **Done** — G1 to G11; G2c stopped by its rule |
| 4 | [The new sysop experience](04-sysop-experience.md) | Feedback for a first-time sysop: PTT test in the wizard, hardware picker, sparkline, fault chain, and the items not worth doing. | **Started** — N1 to N8, N11 and N13 done; N10 decided but unbuilt, N12 awaits a decision; N9 dropped |

Each plan file opens with a chunk checklist: the status of every chunk, the commit
that landed it, and what was not verified. Each also ends with the issues it could
not close, so the open work is in one place per plan.

**Plan 4 is a proposal:** its three review questions are answered, and N9 is dropped.
It now waits on the N6 wording, on the two decisions recorded at its end, and on a
machine with a screen and real traffic for its largest chunks. Nothing in it is built yet.

**What is still open, in one line each:** the eight modem rows need hardware; the
changed windows were not looked at on a screen at 125% scaling; the README screenshot
still shows an idle node; the last Setup search step (scroll and focus) has no test.
Details are in each plan's own list.

**Related:** [UI review](../UI-REVIEW.md) records what is already fixed and what is
still open. `PLAN.md` in the repository root is the release plan and is a separate
track: these three plans do not renumber its chunks.

**Gate for every chunk** (run from the repository root):

```bash
dotnet build QSPacket.sln -c Release --nologo
dotnet test tests/QSPacket.Core.Tests/QSPacket.Core.Tests.csproj -c Release --no-build
dotnet test tests/QSPacket.App.Tests/QSPacket.App.Tests.csproj -c Release --no-build
```
