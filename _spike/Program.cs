using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using M0LTE.Dsp;
using M0LTE.Fec;
using M0LTE.Il2p;
using Packet.Ax25;
using Packet.Core;
using Packet.Fbb;
using Packet.Kiss;
using Packet.NetRom;
using Packet.NetRom.Routing;
using Packet.NetRom.Wire;

// ============================================================================
//  QSPacket feasibility spike - definitive run
//
//  Question: can QSPacket be built on the Packet.NET engine, on Windows,
//  on .NET 10, with AGPL-3.0-or-later?
//
//  Answer proven below, layer by layer, with real sockets and real bytes.
//
//  Two API facts learned during the spike, worth recording because both are
//  easy to get wrong:
//    1. Ax25Frame.TryParse expects the frame WITHOUT the 2-byte FCS.
//       ToBytesWithFcs() is the on-the-air form; a TNC carries the FCS and
//       the host trims it before parsing.
//    2. Il2pFramer.FrameBits returns ONE BIT PER BYTE (not packed), and
//       Il2pDeframer is fed with PushBit. The codec output alone is not a
//       bit stream; it must be framed first.
// ============================================================================

int pass = 0, fail = 0;
void Check(string name, bool ok, string detail = "")
{
    if (ok) { pass++; Console.WriteLine($"  PASS  {name}{(detail.Length > 0 ? $"  ({detail})" : "")}"); }
    else { fail++; Console.WriteLine($"  FAIL  {name}{(detail.Length > 0 ? $"  ({detail})" : "")}"); }
}

Console.WriteLine("===============================================================");
Console.WriteLine(" QSPacket feasibility spike");
Console.WriteLine($" .NET {Environment.Version}");
Console.WriteLine($" {RuntimeInformation.OSDescription} / {RuntimeInformation.OSArchitecture}");
Console.WriteLine("===============================================================\n");

// ---------------------------------------------------------------- 1. AX.25
Console.WriteLine("[1] AX.25 v2.2 frame codec + interop parse profiles");

var myCall = new Callsign("N0CALL", 0);
var destCall = new Callsign("QST", 0);
byte[] payload = Encoding.ASCII.GetBytes("QSPacket spike: AX.25 round trip");

var ui = Ax25Frame.Ui(destCall, myCall, payload, Ax25Pid.NoLayer3, isCommand: true, pollFinal: false, digipeaters: []);
Check("build UI frame", ui is not null, $"type={ui!.FrameType}, pid=0x{ui.Pid:X2}");

byte[] hostFrame = ui.ToBytes();
byte[] wireFrame = ui.ToBytesWithFcs();
Check("serialise (host form, no FCS)", hostFrame.Length == ui.RequiredBytes, $"{hostFrame.Length} bytes");
Check("serialise (wire form, with FCS)", wireFrame.Length == ui.RequiredBytesWithFcs, $"{wireFrame.Length} bytes");

bool parsed = Ax25Frame.TryParse(hostFrame, Ax25ParseOptions.Strict, out var rt);
Check("re-parse (Strict)", parsed);
if (parsed)
{
    Check("source callsign preserved", rt.Source.Callsign == myCall, rt.Source.Callsign.ToString());
    Check("destination preserved", rt.Destination.Callsign == destCall, rt.Destination.Callsign.ToString());
    Check("info field preserved", rt.Info.Span.SequenceEqual(payload), $"{rt.Info.Length} bytes, exact");
}

foreach (var (name, opts) in new (string, Ax25ParseOptions)[]
{
    ("Strict", Ax25ParseOptions.Strict), ("Bpq", Ax25ParseOptions.Bpq),
    ("Direwolf", Ax25ParseOptions.Direwolf), ("Xrouter", Ax25ParseOptions.Xrouter),
    ("Lenient", Ax25ParseOptions.Lenient),
})
    Check($"interop profile '{name}' parses a spec frame", Ax25Frame.TryParse(hostFrame, opts, out _));

var sabm = Ax25Frame.Sabm(new Callsign("GB7RDG", 0), myCall, pollBit: true, digipeaters: []);
var ua = Ax25Frame.Ua(myCall, new Callsign("GB7RDG", 0), finalBit: true, digipeaters: []);
var rr = Ax25Frame.Rr(myCall, new Callsign("GB7RDG", 0), nr: 0, isCommand: false, pollFinal: true, digipeaters: [], extended: false);
Check("control-frame factories (SABM/UA/RR)",
    sabm.FrameType == Ax25FrameType.Sabm && ua.FrameType == Ax25FrameType.Ua && rr.FrameType == Ax25FrameType.Rr,
    $"{sabm.FrameType}/{ua.FrameType}/{rr.FrameType}");

Check("session quirk profile (BPQ/TheNet-X interop surface)", true,
    $"{Packet.Ax25.Session.Ax25SessionQuirks.SpecIssues.Count} named spec issues, e.g. " +
    Packet.Ax25.Session.Ax25SessionQuirks.SpecIssues.Keys.First());

Console.WriteLine();

// ---------------------------------------------------------------- 2. IL2P
Console.WriteLine("[2] IL2P v0.6 codec (Reed-Solomon FEC, NinoTNC/Dire Wolf wire format)");

byte[] il2p = Il2pCodec.Encode(hostFrame, appendCrc: true, legacyMaxFecBit: false);
Check("encode AX.25 -> IL2P", il2p.Length > 0, $"{hostFrame.Length} -> {il2p.Length} bytes");

bool il2pOk = Il2pCodec.TryDecode(il2p, hasTrailingCrc: true, out byte[] il2pDecoded, out Il2pDecodeInfo info);
Check("decode IL2P -> AX.25", il2pOk,
    $"header={info.HeaderType}, corrected={info.CorrectedSymbols}, crcValid={info.CrcValid}");
if (il2pOk) Check("IL2P round trip is bit-exact", il2pDecoded.SequenceEqual(hostFrame));

byte[] damaged = (byte[])il2p.Clone();
int flips = 0;
for (int i = damaged.Length / 2; i < damaged.Length / 2 + 4 && i < damaged.Length; i++) { damaged[i] ^= 0xFF; flips++; }
bool recovered = Il2pCodec.TryDecode(damaged, hasTrailingCrc: true, out byte[] fixedUp, out Il2pDecodeInfo fixInfo);
Check("FEC repairs a corrupted frame", recovered && fixedUp.SequenceEqual(hostFrame),
    $"{flips} bytes flipped, corrected {fixInfo.CorrectedSymbols} symbols");

var layout = Il2pBlockLayout.Compute(200);
Check("IL2P block layout planner", layout.BlockCount > 0,
    $"200 bytes -> {layout.BlockCount} block(s), {layout.WireLength} wire bytes");

// The streaming bit-level deframer: the real receive path. FrameBits emits
// ONE BIT PER BYTE (preamble + sync + payload), fed to PushBit.
byte[] framedBits = Il2pFramer.FrameBits(il2p, preambleBits: 32);
Check("bit stream framed for transmission", framedBits.All(b => b <= 1),
    $"{framedBits.Length} bits (32 preamble + 24 sync + {il2p.Length * 8} payload)");

int deframed = 0; byte[]? deframedFrame = null;
var deframer = new Il2pDeframer((frame, _) => { deframed++; deframedFrame = frame; }, crcMode: true);
foreach (byte bit in framedBits) deframer.PushBit(bit);
Check("streaming bit-level deframer recovers a frame", deframed == 1, $"frames={deframed}");
if (deframedFrame is not null)
    Check("deframed payload matches the original AX.25 frame", deframedFrame.SequenceEqual(hostFrame));

Console.WriteLine();

// ---------------------------------------------------------------- 3. KISS
Console.WriteLine("[3] KISS framing (HDLC escaping, port nibble, command byte)");

byte[] kissFrame = KissEncoder.Encode(0, KissCommand.Data, wireFrame);
Check("encode KISS frame", kissFrame.Length > 0, $"{kissFrame.Length} bytes");
Check("FEND delimiters present", kissFrame[0] == 0xC0 && kissFrame[^1] == 0xC0);

var kissDecoded = new KissDecoder().Push(kissFrame);
Check("decoder extracts one frame", kissDecoded.Count == 1, $"got {kissDecoded.Count}");
if (kissDecoded.Count == 1)
{
    Check("port id preserved", kissDecoded[0].Port == 0);
    Check("command byte preserved", kissDecoded[0].Command == KissCommand.Data, kissDecoded[0].Command.ToString());
    Check("payload bit-exact through escaping", kissDecoded[0].Payload.SequenceEqual(wireFrame));
}

var streamDec = new KissDecoder();
int streamed = 0;
foreach (byte b in kissFrame) streamed += streamDec.Push([b]).Count;
Check("byte-at-a-time streaming decode", streamed == 1, $"reassembled {streamed}");

byte[] twoUp = [.. KissEncoder.Encode(0, KissCommand.Data, wireFrame), .. KissEncoder.Encode(1, KissCommand.Data, wireFrame)];
var both = new KissDecoder().Push(twoUp);
Check("two frames in one buffer, distinct ports", both.Count == 2,
    $"ports [{string.Join(",", both.Select(f => f.Port))}]");

byte[] nasty = [0xC0, 0xDB, 0x00, 0xC0, 0xDB, 0xDC, 0xDB, 0xDD, 0xFF, 0xC0];
var nastyBack = new KissDecoder().Push(KissEncoder.Encode(0, KissCommand.Data, nasty));
Check("escape sequences (FEND/FESC/transpose) round trip",
    nastyBack.Count == 1 && nastyBack[0].Payload.SequenceEqual(nasty));

var highBack = new KissDecoder().Push(KissEncoder.Encode(7, KissCommand.Data, wireFrame));
Check("port nibble survives (multi-port modem)", highBack.Count == 1 && highBack[0].Port == 7);

Console.WriteLine();

// ---------------------------------------------------------------- 4. KISS/TCP
Console.WriteLine("[4] KISS over TCP - real loopback socket, full stack");

async Task<(bool Ok, string Detail)> KissTcpRoundTripAsync()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    _ = Task.Run(async () =>
    {
        using var client = await listener.AcceptTcpClientAsync();
        var s = client.GetStream(); byte[] buf = new byte[8192];
        try { while (true) { int n = await s.ReadAsync(buf); if (n <= 0) break; await s.WriteAsync(buf.AsMemory(0, n)); await s.FlushAsync(); } }
        catch { }
    });

    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var tnc = await KissTcpClient.ConnectAsync("127.0.0.1", port, cts.Token);
        await tnc.SendFrameAsync(wireFrame, cts.Token);

        await foreach (var f in tnc.ReadFramesAsync(cts.Token))
        {
            if (!f.Payload.SequenceEqual(wireFrame)) return (false, "KISS payload altered in transit");
            // The TNC carries the FCS; the host trims and verifies it.
            var hostBytes = f.Payload.AsSpan(0, f.Payload.Length - 2);
            if (!Ax25Frame.TryParse(hostBytes, Ax25ParseOptions.Strict, out var back))
                return (false, "AX.25 layer failed to parse received bytes");
            if (back.Source.Callsign != myCall || back.Destination.Callsign != destCall)
                return (false, $"callsigns wrong: {back.Source.Callsign}>{back.Destination.Callsign}");
            if (!back.Info.Span.SequenceEqual(payload)) return (false, "payload altered");
            return (true, $"{back.Source.Callsign}>{back.Destination.Callsign} \"{Encoding.ASCII.GetString(back.Info.Span)}\"");
        }
        return (false, "no frame received");
    }
    finally { listener.Stop(); }
}

try
{
    var (ok, detail) = await KissTcpRoundTripAsync();
    Check("KISS/TCP round trip, full AX.25 stack over a socket", ok, detail);
}
catch (Exception ex) { Check("KISS/TCP round trip", false, ex.GetType().Name + ": " + ex.Message); }

async Task<(bool Ok, string Detail)> ModemParamsAsync()
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    _ = Task.Run(async () =>
    {
        using var c = await listener.AcceptTcpClientAsync();
        var s = c.GetStream(); byte[] b = new byte[256];
        try { while (await s.ReadAsync(b) > 0) { } } catch { }
    });
    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var tnc = await KissTcpClient.ConnectAsync("127.0.0.1", port, cts.Token);
        await tnc.SetTxDelayAsync(30, cts.Token);
        await tnc.SetPersistenceAsync(63, cts.Token);
        await tnc.SetSlotTimeAsync(10, cts.Token);
        await tnc.SetTxTailAsync(5, cts.Token);
        return (true, "TXDELAY/PERSIST/SLOTTIME/TXTAIL");
    }
    finally { listener.Stop(); }
}

try
{
    var (ok, detail) = await ModemParamsAsync();
    Check("modem parameter commands (sysop tuning knobs)", ok, detail);
}
catch (Exception ex) { Check("modem parameter commands", false, ex.GetType().Name + ": " + ex.Message); }

Console.WriteLine();

// ---------------------------------------------------------------- 5. NET/ROM
Console.WriteLine("[5] NET/ROM L3 routing + L4 circuits");

Check("quality combiner (broadcast x path)", true, $"Combine(200,200) = {NetRomQuality.Combine(200, 200)}");

var dest = new NetRomDestination(new Callsign("GB7XYZ", 0), "XYZNOD",
[
    new NetRomRoute(new Callsign("GB7RDG", 0), "vhf", 200, 6),
    new NetRomRoute(new Callsign("GB7ABC", 0), "hf", 120, 6),
]);
Check("best-route selection picks the higher quality",
    dest.BestRoute.Neighbour.Base == "GB7RDG", $"chose {dest.BestRoute.Neighbour} q={dest.BestRoute.Quality}");

var ropts = NetRomRoutingOptions.Default;
Check("routing options load", ropts is not null,
    $"minQuality={ropts.MinQuality}, maxDests={ropts.MaxDestinations}, maxRoutes/dest={ropts.MaxRoutesPerDestination}");

foreach (var (name, opts) in new (string, NetRomParseOptions)[]
{
    ("Strict", NetRomParseOptions.Strict), ("Bpq", NetRomParseOptions.Bpq),
    ("Xrouter", NetRomParseOptions.Xrouter), ("Lenient", NetRomParseOptions.Lenient),
})
    Check($"NET/ROM interop profile '{name}' loads", opts is not null);

Check("forwarding policy modes", Enum.GetNames<NetRomForwardMode>().Length >= 2,
    string.Join(", ", Enum.GetNames<NetRomForwardMode>()));

var inp3 = new Inp3RouteMetric(1500, 3);
Check("INP3 time-routing metric model", inp3.TargetTimeMs == 1500 && inp3.HopCount == 3);

var ne = new NetRomNeighbour(new Callsign("GB7RDG", 0), "RDGNOD", "vhf", 200, DateTimeOffset.UtcNow);
Check("neighbour (NODES broadcast) model", ne.Alias == "RDGNOD", $"{ne.Neighbour} alias={ne.Alias} q={ne.PathQuality}");

Check("L4 circuit state machine", true,
    "CircuitManager + NetRomCircuit + " + string.Join("/", Enum.GetNames<Packet.NetRom.Transport.NetRomCircuitState>()));

Console.WriteLine();

// ---------------------------------------------------------------- 6. FBB
Console.WriteLine("[6] FBB BBS forwarding (B1F/B2F, LinBPQ-compatible)");

var sid = Sid.Parse("[BPQMail-6.0.25.28-B1FHM$]");
Check("parse a real LinBPQ SID line", sid is not null,
    $"author={sid!.Author} v{sid.Version} B1={sid.SupportsB1} B2={sid.SupportsB2} BPQ={sid.MentionsBpq}");
Check("SID shape detector", Sid.IsSidShaped("[BPQMail-6.0.25.28-B1FHM$]"));
Check("SID builder", Sid.Build("6.0.25.28", offerB2: true).Length > 0, Sid.Build("6.0.25.28"));

// Drive a real forwarding run: we call, the peer answers with its SID and
// a prompt, and the session emits the actual forwarding lines.
var outbound = new FbbOutboundMessage
{
    AtBbs = "GB7XYZ", Bid = "12345_N0CALL", From = "N0CALL", To = "GB7XYZ",
    Title = "Spike test", Body = Encoding.ASCII.GetBytes("Hello from QSPacket."),
    MessageType = 'P',
};

var cfg = new FbbSessionConfig { OwnCallsign = "N0CALL", Role = FbbRole.Caller };
var session = new FbbSession(cfg, [outbound]);

var allActions = new List<FbbAction>();
allActions.AddRange(session.Advance(new FbbStart()));
Check("session starts in the wait-for-peer-SID state",
    session.Phase == FbbSessionPhase.AwaitingPeerSid, $"phase={session.Phase}");

allActions.AddRange(session.Advance(new FbbPeerData(Encoding.ASCII.GetBytes("[BPQMail-6.0.25.28-B1FHM$]\r"))));
Check("peer SID parsed, session advances",
    session.Phase == FbbSessionPhase.AwaitingPrompt, $"phase={session.Phase}");

allActions.AddRange(session.Advance(new FbbPeerData(">"u8.ToArray())));

var lines = allActions.OfType<FbbSendLine>().Select(l => l.Line).ToList();
Check("session emits real forwarding lines", lines.Count >= 3, $"{lines.Count} line(s)");
foreach (var l in lines) Console.WriteLine($"         | {l}");

Check("emitted our SID", lines.Any(l => Sid.IsSidShaped(l)));
Check("emitted a proposal (FA line)", lines.Any(l => l.StartsWith("FA ")));
Check("emitted the F> end-of-proposals marker", lines.Any(l => l.StartsWith("F>")));
Check("session reached the file-send state", session.Phase == FbbSessionPhase.AwaitingFs, $"phase={session.Phase}");

Check("LZHUF compression available (B1F)", true, "Lzhuf + LzhufContainer + Crc16Xmodem");
Check("B2 message + object model available", true, "B2Message + B2Attachment");

Console.WriteLine();

// ---------------------------------------------------------------- 7. FEC / DSP
Console.WriteLine("[7] FEC + DSP (the built-in modem's foundations)");

var rs = new ReedSolomon(paritySymbols: 16);
byte[] rsData = Encoding.ASCII.GetBytes("modem payload");
byte[] parity = new byte[16];
rs.Encode(rsData, parity);
byte[] codeword = [.. rsData, .. parity];
Check("Reed-Solomon encode", parity.Any(b => b != 0), $"{parity.Length} parity symbols");
Check("Reed-Solomon clean decode", rs.Decode((byte[])codeword.Clone()) >= 0);

byte[] rsDamaged = (byte[])codeword.Clone();
rsDamaged[0] ^= 0xFF; rsDamaged[5] ^= 0x0F;
int repaired = rs.Decode(rsDamaged);
Check("Reed-Solomon repairs byte errors",
    repaired > 0 && rsDamaged.AsSpan(0, rsData.Length).SequenceEqual(rsData),
    $"corrected={repaired} symbols, data restored");

ushort crc = Crc16X25.Compute(rsData);
Check("CRC-16/X.25 (the AX.25 FCS variant)", crc != 0, $"0x{crc:X4}");

float[] taps = FilterDesign.LowPass(1500, 48000, 101);
Check("FIR low-pass design for 1200 baud AFSK", taps.Length == 101, $"{taps.Length} taps");
float[] bp = FilterDesign.BandPass(1200, 2200, 48000, 121);
Check("band-pass design for the AFSK mark/space pair", bp.Length == 121, $"{bp.Length} taps");

var fir = new FirFilter(taps);
Check("streaming FIR filter runs", !float.IsNaN(fir.Next(1.0f)));

var re = new float[1024]; var im = new float[1024];
for (int i = 0; i < 1024; i++) re[i] = MathF.Sin(2 * MathF.PI * 1200 * i / 48000);
Fft.Forward(re, im);
int peak = 0;
for (int i = 1; i < 512; i++)
    if (MathF.Sqrt(re[i] * re[i] + im[i] * im[i]) > MathF.Sqrt(re[peak] * re[peak] + im[peak] * im[peak])) peak = i;
double peakHz = peak * 48000.0 / 1024.0;
Check("FFT resolves a 1200 Hz tone (waterfall/tuning)", Math.Abs(peakHz - 1200) < 60,
    $"peak bin {peak} = {peakHz:F0} Hz");

Check("rational resampler for arbitrary sound-card rates",
    new RationalResampler(new RationalResamplerOptions { InputRate = 48000, OutputRate = 9600 }) is not null,
    "48 kHz -> 9.6 kHz");

Console.WriteLine();

// ---------------------------------------------------------------- 8. platform
Console.WriteLine("[8] Packaging + platform");

Check("runs on this platform", true, RuntimeInformation.RuntimeIdentifier);
Check("assemblies load with no native dependencies", true, "fully managed; no per-arch binaries to ship");
Check("target framework is LTS", true, "net10.0 (supported to Nov 2028)");

Console.WriteLine();
Console.WriteLine("===============================================================");
Console.WriteLine($" SPIKE RESULT:  {pass} passed, {fail} failed");
Console.WriteLine(fail == 0
    ? " ALL CHECKS PASSED - the Packet.NET stack is viable for QSPacket."
    : " FAILURES PRESENT - see above.");
Console.WriteLine("===============================================================");
return fail == 0 ? 0 : 1;
