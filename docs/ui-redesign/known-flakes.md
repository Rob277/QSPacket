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

## Reported but not reproduced

Two more tests failed once each earlier in the redesign work:

- `VaraLinkTests.AnInboundSessionRaisesTheFramesItCarries`
  ("The data socket is not connected.")
- `KissTcpTransportTests.TcpTransport_ReportsACorruptFrameRatherThanDeliveringIt`
- `PortRestartTests.AManualRestartDuringAPendingFaultRestartOpensThePortOnce`
  (3 opens against the expected 2)

They did not fail in six clean sequential runs (three on `main`, three on this
branch), so they are noted rather than listed as confirmed flakes. If one of
them fails again on `main`, add it above with the message and the line.

## How this was measured

`dotnet test tests/QSPacket.Core.Tests -c Release --no-build`, three times in a
row, once in a worktree of `main` and once in a worktree of `ui/visual-appeal`,
with nothing else running on the machine.

| Suite | Run 1 | Run 2 | Run 3 |
|---|---|---|---|
| `main` (`bb71d69`) | pass (1552) | **fail** (1551/1552) | pass (1552) |
| `ui/visual-appeal` (`612c767`) | pass | pass | pass |
