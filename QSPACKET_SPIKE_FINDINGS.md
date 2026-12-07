# QSPacket — Spike Findings

**Date:** 5 December 2026
**Result:** 69/69 checks passed. The Packet.NET stack is viable for QSPacket.

---

## What was proven

A throwaway console app (`_spike/`) referencing the candidate libraries, run on
Windows 10.0.26200 / win-x64, .NET 10.0.15. Every check below executed for real —
real sockets, real bytes, no mocks.

### 1. AX.25 v2.2 frame codec — `Packet.Ax25` 0.54.0
- UI frame construction, serialisation with and without FCS, exact round trip
- Callsigns, PID and info field all preserved bit-for-bit
- Five named interop profiles parse spec frames: `Strict`, `Bpq`, `Direwolf`,
  `Xrouter`, `Lenient`
- Control-frame factories for the connected-mode handshake (SABM/UA/RR)
- **12 named AX.25 spec-issue quirks**, each tied to a spec section, with
  `Default` and `StrictlyFaithful` profiles — this is the BPQ / TheNet-X
  interop surface, and it is documented rather than silent

### 2. IL2P v0.6 codec — `M0LTE.Il2p` 0.3.0
- AX.25 → IL2P → AX.25 round trip is bit-exact
- **FEC genuinely repairs damage**: 4 bytes deliberately corrupted, 4 symbols
  corrected, original frame recovered exactly
- Streaming bit-level deframer recovers a frame from the transmitted bit stream
- Wire-format compatible with Dire Wolf and NinoTNC

### 3. KISS framing — `Packet.Kiss` 0.54.0
- Encode/decode, FEND delimiters, port nibble, command byte
- Byte-at-a-time streaming decode (what a real serial read loop does)
- Multiple frames in one buffer on distinct ports
- FEND/FESC/transpose escape sequences round trip through a hostile payload

### 4. KISS over TCP — full stack, real loopback socket
- `KissTcpClient` connected, sent an AX.25 frame, received it back, and the
  **AX.25 layer parsed it correctly on the far side**:
  `N0CALL>QST "QSPacket spike: AX.25 round trip"`
- Modem parameter commands accepted (TXDELAY / PERSIST / SLOTTIME / TXTAIL) —
  the sysop tuning knobs

### 5. NET/ROM — `Packet.NetRom` 0.54.0
- Quality model, route/destination/neighbour types, best-route selection
- Four interop profiles: `Strict`, `Bpq`, `Xrouter`, `Lenient`
- L4 circuit state machine (`Disconnected` → `Connecting` → `Connected` →
  `Disconnecting`)
- INP3 time-routing metric and NODES-broadcast models present

### 6. FBB BBS forwarding — `Packet.Fbb` 0.1.0
A real forwarding run, driven step by step:
1. Session starts in `AwaitingPeerSid` (correct — it waits for the peer)
2. Peer sends a genuine LinBPQ SID `[BPQMail-6.0.25.28-B1FHM$]` → parsed,
   phase advances to `AwaitingPrompt`
3. Peer prompts → session emits **real forwarding lines**:
   ```
   [PDN-0.1.0-B1FHM$]
   FA P N0CALL GB7XYZ GB7XYZ 12345_N0CALL 20
   F> D2
   ```
4. Phase reaches `AwaitingFs` (ready to send the message body)

LZHUF compression and B2 message/object models are present.

### 7. FEC + DSP — `M0LTE.Fec` 0.3.0, `M0LTE.Dsp` 0.2.2
- Reed-Solomon: encode, clean decode, and repair of corrupted symbols
- CRC-16/X.25 (the AX.25 FCS variant)
- FIR low-pass and band-pass design (the AFSK mark/space filter pair)
- Streaming FIR filter
- FFT resolves a 1200 Hz tone to within 19 Hz — the waterfall/tuning display
- Rational resampler for arbitrary sound-card rates

### 8. Packaging
- `dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true`
  → **71 MB single executable, runs clean, exit code 0**
- All assemblies fully managed — no per-architecture native binaries to ship
- .NET 10 is LTS, supported to November 2028

---

## Two API details worth recording

Both cost real debugging time and both are easy to get wrong.

**1. `Ax25Frame.TryParse` expects the frame WITHOUT the 2-byte FCS.**
`ToBytesWithFcs()` is the on-the-air form. A KISS TNC carries the FCS and the
host trims it before parsing. Parsing `ToBytesWithFcs()` directly appears to
succeed but leaks 2 bytes into the info field — a silent corruption, not an
error. The receive path must trim:
```csharp
var hostBytes = kissFrame.Payload.AsSpan(0, kissFrame.Payload.Length - 2);
Ax25Frame.TryParse(hostBytes, Ax25ParseOptions.Strict, out var frame);
```

**2. `Il2pFramer.FrameBits` returns ONE BIT PER BYTE, not packed bits.**
The codec output is not a bit stream. It must be framed (preamble + sync word)
and then fed to `Il2pDeframer.PushBit` one bit at a time:
```csharp
byte[] bits = Il2pFramer.FrameBits(il2pWire, preambleBits: 32);  // 0/1 per byte
foreach (byte bit in bits) deframer.PushBit(bit);
```

---

## License audit

Everything below is compatible with an **AGPL-3.0-or-later** QSPacket.

| Component | License | Notes |
|---|---|---|
| `Packet.Core`, `Packet.Ax25`, `Packet.Kiss`, `Packet.NetRom`, `Packet.Fbb` | AGPL-3.0-or-later | Same license as QSPacket |
| `Packet.Ax25.Sdl` | BSD-2-Clause | Permissive; generated from the AX.25 spec |
| `M0LTE.Il2p` | GPL-3.0-or-later | Combines with AGPL via §13 |
| `M0LTE.Dsp`, `M0LTE.Fec` | AGPL-3.0-or-later | Same license |
| `System.IO.Ports` + runtime natives | MIT | Microsoft |
| `Microsoft.Extensions.*.Abstractions` | MIT | Microsoft |
| Avalonia 12.2.1 | MIT | Targets net10.0 |
| CommunityToolkit.Mvvm 8.4.2 | MIT | |
| Dire Wolf (optional integration) | GPL-2.0-or-later | Combines with AGPL via §13 |

No proprietary or incompatible dependency anywhere in the tree.

### Why AGPL works where GPL-2.0-or-later would not
GPLv3 §13 and AGPLv3 §13 each explicitly permit combining a GPLv3 work with an
AGPLv3 work into one program. Dire Wolf is `GPL-2.0-or-later`, so it may be
taken under GPLv3 and combined. Meanwhile every `Packet.*` library is
AGPL-3.0-or-later, so GPL-2.0-or-later would have blocked all of them.

---

## Consequences for the plan

**Confirmed feasible.** The protocol layer — AX.25, KISS, NET/ROM, FBB, IL2P —
does not need to be written. It exists, is interop-tested against LinBPQ,
XRouter, rax25, Dire Wolf and NinoTNC hardware, and works on Windows/.NET 10.

**QSPacket's value is the experience layer**, which is where the spec always
aimed:
- Avalonia desktop UI (the libraries are headless; pdn is Linux/web-panel only)
- Setup wizard + first-run configuration writing to `qspacket.cfg`
- LLM assistant (`LlmCommandService`) — nothing like it exists in this space
- Callsign/license database with HF gating — not in the libraries
- Built-in modem UI, level/clipping indicators, tuning waterfall
- Windows and macOS packaging (pdn ships a Debian `.deb` only)

**Revised build order** — the original plan had protocols first, which is now
the *shortest* part:
1. Solution skeleton, config system (`qspacket.cfg`), diagnostics, traditional commands
2. Port management on `Packet.Kiss` / `.Serial` / `.NetRom` — mostly wiring
3. Callsign/license database + access policy (HF gating)
4. Avalonia UI: setup wizard, status/ports/apps/nodes/routes tables
5. LLM assistant
6. Built-in modem using `M0LTE.Dsp` / `M0LTE.Fec` / `M0LTE.Il2p`

**New dependency to watch:** the libraries target `net10.0` exclusively, so
QSPacket cannot multi-target down to .NET 8. That is acceptable — .NET 8 is
end-of-life as of 10 November 2026.

---

## Spike artifacts

`_spike/Program.cs` — 69 assertions covering all eight areas above.
`_spike/QspacketSpike.csproj` — the package set and pinned versions.

Both are kept for reference; neither is part of the product.
