# Known flaky tests

These tests have failed on `main` with nothing else running, and they are not
caused by this branch. They are recorded here so a red run is not blamed on the
redesign, and they are **not** fixed on `ui/visual-appeal`.

## `NetRomInp3ExchangeTests.TwoNodes_MeasureEachOtherAndExchangeRifMetrics`

- **Seen:** 1 of 3 sequential Core runs on `main` (commit `bb71d69`), 0 of 3 on
  the branch.
- **Message:** `Assert.NotNull() Failure: Value is null`, at
  `NetRomInp3ExchangeTests.cs:134`.
- **Shape:** the test starts two nodes on loopback and waits for them to learn
  each other. Under load the wait can finish before the exchange arrives, and
  the assertion reads a null where the RIF metrics should be.
- **Effect:** timing. It passes when run alone, and it passed in the other two
  runs of the same suite.

## `VaraLinkTests` — one flaky class

Two tests in this class have failed once each, with the same message:

- `AFaultyLengthIsReportedRatherThanDelivered` (1 failure, 6f+1 gate, commit
  `592ee6f`), at `VaraLinkTests.cs:489`.
- `AnInboundSessionRaisesTheFramesItCarries` (1 failure, earlier in the
  redesign work).

- **Message:** `System.InvalidOperationException : The data socket is not connected.`
- **Shape:** a stub VARA link is still connecting when the test acts. They are
  grouped as one class because the message and the stub are the same.
- **Isolated runs (December 2026):** the class run alone ten times on `main` and
  ten times on `ui/visual-appeal`, with a `.trx` per run: **0 failures in 20
  runs** (14 tests each, 140 results a side). So it only failed under a full
  suite, not on its own.
- **Status:** not fixed; noted, not proven to be a timing fault.

## Reported but not reproduced

Four more tests failed once each earlier in the redesign work:

- `KissTcpTransportTests.TcpTransport_ReportsACorruptFrameRatherThanDeliveringIt`
- `PortRestartTests.AManualRestartDuringAPendingFaultRestartOpensThePortOnce`
  (3 opens against the expected 2)
- `CaptureTests.CaptureTheShell` (`network-1200x780` rendered 1 colour once,
  the blank-frame guard working; passed on its own the same minute)
- `TrafficMonitorTests.Frames_crossing_a_loopback_port_reach_the_trace`
  (`NullReferenceException` at `TrafficMonitorViewModel.cs:117`, seen once
  while the two suites ran back to back; it passed alone)

They did not fail in six clean sequential runs (three on `main`, three on this
branch), so they are noted rather than listed as confirmed flakes. The
`VaraLinkTests` pair is above, with its 20 isolated runs. If one of
them fails again on `main`, add it above with the message and the line.

## `MainWindowSmokeTests.The_preset_mode_buttons_are_one_choice`

- **Seen:** 1 of 4 App runs on this branch, 0 of 3 on `main`.
- **Message:** `Assert.True() Failure` at `MainWindowSmokeTests.cs:92`, on
  `replace.IsChecked` right after the Setup window is shown.
- **On main:** three sequential runs of
  `dotnet test tests/QSPacket.App.Tests/QSPacket.App.Tests.csproj -c Release --no-build --filter "Category!=Captures"`
  all passed (610/610). So the failure is not on `main`.
- **Leak check:** nothing in the test suite stores a preset or a setting
  between tests. `ThemeWindowTests` applies a palette to the running
  application but resets it to Default in a `finally`, and the only static
  switch in the app is `MainWindowViewModel.ConfigPathOverride`, which no test
  in this collection sets. The assertion reads a radio button's bound
  `IsChecked` before it has been set, so the shape is a binding/template
  timing issue, not saved state.
- **Status:** observed once, not reproduced. Not fixed.

## Unidentified Core failure on `ui/visual-appeal` (Phase 6a gate)

- **Seen:** once, on one Core run after commit `2eb7acb` on this branch. The
  test name was **not recorded**, so it cannot be named here. Two reruns of the
  same suite passed 1562/1562 the same hour.
- **Reproduction attempt:** five sequential Core runs on `ui/visual-appeal`
  (`954ec8e`) and five on `main`, each with a `.trx` logger and a console logger
  at normal verbosity, nothing else running: **0 failures in 10 runs**
  (branch 1562/1562 each time, `main` 1552/1552 each time).
- **Status:** cannot be reproduced and cannot be attributed. Not fixed. It is
  not shown to involve `ReviewWarnings` or `ConfigNotes`: neither test class
  failed in the ten runs, and the gate run that failed did not record a name.
- **Rule from here:** a gate failure is never closed without the test name. The
  next Core run that fails must be read from its `.trx` before anything else.

## Gate rule since 6f (December 2026)

- Every gate run writes a `.trx` into `TestResults/`, which is git-ignored:
  `--logger "trx;LogFileName=TestResults/core.trx"` for Core and
  `TestResults/app.trx` for App. A red run is read from that file first.
- A named failure is added here with its count. If a **third** unnamed Core
  failure happens, stop the gate and run Core ten times with `--blame`, so the
  blame file names the test.

## How this was measured

`dotnet test tests/QSPacket.Core.Tests -c Release --no-build`, three times in a
row, once in a worktree of `main` and once in a worktree of `ui/visual-appeal`,
with nothing else running on the machine.

| Suite | Run 1 | Run 2 | Run 3 |
|---|---|---|---|
| `main` (`bb71d69`) | pass (1552) | **fail** (1551/1552) | pass (1552) |
| `ui/visual-appeal` (`612c767`) | pass | pass | pass |

### Second measurement (Phase 6a gate flake, December 2026)

Same suite, five sequential runs per branch, each with
`--logger "trx"` and `--logger "console;verbosity=normal"`, in a worktree of
`main` and in the branch checkout, nothing else running.

| Suite | Run 1 | Run 2 | Run 3 | Run 4 | Run 5 |
|---|---|---|---|---|---|
| `ui/visual-appeal` (`954ec8e`) | pass (1562) | pass | pass | pass | pass |
| `main` | pass (1552) | pass | pass | pass | pass |

## Second unidentified Core failure (Phase 6f gate, December 2026)

- **Seen:** once, on one Core run after commit `a715647` on this branch
  (1561/1562). The run did not write a `.trx`, so the test name was **not
  recorded**.
- **Reruns:** seven sequential Core runs the same hour, three of them with a
  `.trx` logger: **0 failures** (1562/1562 each time).
- **Status:** cannot be reproduced and cannot be attributed. Not fixed. It is
  the second unnamed failure of this suite, so every gate run from here writes
  a `.trx` before it is read.
