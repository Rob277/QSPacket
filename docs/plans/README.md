# QSPacket UI plans

Three plans, split into chunks that fit one working session each. Every chunk
lists the files it touches, the steps, and a "done when" line.

| Plan | File | What it covers |
|---|---|---|
| 1 | [Bug fixes](01-bug-fixes.md) | Wrong state, lost values, actions that need a warning. Do this first. |
| 2 | [Menu system and Setup navigation](02-menu-system.md) | Menus that reach every setting, Setup search that opens the field, and the modem checklist. |
| 3 | [General UI and GUI](03-ui-gui.md) | Text styles, the main window, and each window's layout and reading order. |

**Start here:** plan 1, chunk B1. It is the smallest, and plans 2 and 3 touch the
same files.

**Related:** [UI review](../UI-REVIEW.md) records what is already fixed and what is
still open. `PLAN.md` in the repository root is the release plan and is a separate
track: these three plans do not renumber its chunks.

**Gate for every chunk** (run from the repository root):

```bash
dotnet build QSPacket.sln -c Release --nologo
dotnet test tests/QSPacket.Core.Tests/QSPacket.Core.Tests.csproj -c Release --no-build
dotnet test tests/QSPacket.App.Tests/QSPacket.App.Tests.csproj -c Release --no-build
```
