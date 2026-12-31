using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NegiCraftLauncher.Core.Multiplayer;

public sealed record ServerStatusResult(
    bool Online,
    string? Motd,
    int PlayersOnline,
    int PlayersMax,
    string? VersionName,
    int LatencyMs,
    byte[]? FaviconPngBytes = null,
    int ProtocolVersion = 0,
    IReadOnlyList<string>? PlayerSamples = null,
    IReadOnlyList<MotdSpan>? MotdSpans = null);

/// <summary>
/// Implements Minecraft Java Edition Server List Ping (SLP 1.7+) matching the official client:
/// DNS SRV lookup (<c>_minecraft._tcp.&lt;host&gt;</c>) when no port is specified, VarInt status
/// handshake, and real Ping/Pong round-trip latency measurement.
/// </summary>
public static class ServerStatusPinger
{
    private const ushort DnsTypeSrv = 33;
    private const uint DnsQueryStandard = 0x0;
    private const uint DnsFreeRecordList = 1;

    public static async Task<ServerStatusResult> PingAsync(
        string address,
        int timeoutMs = 5000,
        CancellationToken ct = default)
    {
        var (origHost, origPort) = ServerListReader.ParseAddress(address);
        if (string.IsNullOrWhiteSpace(origHost))
            return new ServerStatusResult(false, null, 0, 0, null, -1);

        var targets = new List<(string Host, int Port)>(2);
        if (!ServerListReader.HasExplicitPort(address) && !IPAddress.TryParse(origHost, out _))
        {
            var srv = await ResolveSrvAsync(origHost, ct).ConfigureAwait(false);
            if (srv is { } found) targets.Add(found);
        }
        targets.Add((origHost, origPort));

        foreach (var (targetHost, targetPort) in targets)
        {
            ct.ThrowIfCancellationRequested();
            var result = await PingEndpointAsync(targetHost, targetPort, origHost, timeoutMs, ct).ConfigureAwait(false);
            if (result.Online) return result;
        }

        return new ServerStatusResult(false, null, 0, 0, null, -1);
    }

    private static async Task<ServerStatusResult> PingEndpointAsync(
        string connectHost,
        int connectPort,
        string handshakeHost,
        int timeoutMs,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);

        try
        {
            using var client = new TcpClient { NoDelay = true };
            var connectWatch = Stopwatch.StartNew();
            await client.ConnectAsync(connectHost, connectPort, cts.Token).ConfigureAwait(false);
            var fallbackLatency = (int)connectWatch.ElapsedMilliseconds;

            using var stream = client.GetStream();

            // 1. Handshake packet (ID = 0x00, next state = 1 [status]).
            // Send the original host when using SRV so virtual-hosted proxies (Velocity/Bungee/Nginx) route accurately.
            using (var payload = new MemoryStream())
            {
                WriteVarInt(payload, 0x00);
                WriteVarInt(payload, -1);
                WriteString(payload, handshakeHost);
                payload.WriteByte((byte)((connectPort >> 8) & 0xFF));
                payload.WriteByte((byte)(connectPort & 0xFF));
                WriteVarInt(payload, 1);

                var packet = FramePacket(payload.ToArray());
                await stream.WriteAsync(packet, cts.Token).ConfigureAwait(false);
            }

            // 2. Status request packet (ID = 0x00, empty payload)
            await stream.WriteAsync(new byte[] { 0x01, 0x00 }, cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(cts.Token).ConfigureAwait(false);

            // 3. Status response packet
            var packetLen = await ReadVarIntAsync(stream, cts.Token).ConfigureAwait(false);
            if (packetLen <= 0 || packetLen > 2 * 1024 * 1024)
                return new ServerStatusResult(false, null, 0, 0, null, -1);

            var packetId = await ReadVarIntAsync(stream, cts.Token).ConfigureAwait(false);
            if (packetId != 0x00)
                return new ServerStatusResult(false, null, 0, 0, null, -1);

            var jsonLen = await ReadVarIntAsync(stream, cts.Token).ConfigureAwait(false);
            if (jsonLen <= 0 || jsonLen > 2 * 1024 * 1024)
                return new ServerStatusResult(false, null, 0, 0, null, -1);

            var jsonBytes = new byte[jsonLen];
            await ReadExactlyAsync(stream, jsonBytes, cts.Token).ConfigureAwait(false);

            // 4. Real MC Ping/Pong RTT measurement (falls back to TCP connect RTT if server doesn't reply to ping).
            var latency = fallbackLatency;
            try
            {
                using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                pingCts.CancelAfter(Math.Min(1500, timeoutMs));

                var pingPayload = new byte[10];
                pingPayload[0] = 0x09; // length = 9
                pingPayload[1] = 0x01; // packet ID = Ping
                var nonce = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(Environment.TickCount64));
                Buffer.BlockCopy(nonce, 0, pingPayload, 2, 8);

                var pingWatch = Stopwatch.StartNew();
                await stream.WriteAsync(pingPayload, pingCts.Token).ConfigureAwait(false);
                await stream.FlushAsync(pingCts.Token).ConfigureAwait(false);

                var pongLen = await ReadVarIntAsync(stream, pingCts.Token).ConfigureAwait(false);
                if (pongLen > 0 && pongLen <= 64)
                {
                    var pongId = await ReadVarIntAsync(stream, pingCts.Token).ConfigureAwait(false);
                    if (pongId == 0x01)
                    {
                        var echo = new byte[8];
                        await ReadExactlyAsync(stream, echo, pingCts.Token).ConfigureAwait(false);
                        latency = (int)pingWatch.ElapsedMilliseconds;
                    }
                }
            }
            catch
            {
                // Some servers/proxies close right after returning status JSON; keep TCP connect RTT.
            }

            return ParseStatusJson(jsonBytes, Math.Max(0, latency));
        }
        catch
        {
            return new ServerStatusResult(false, null, 0, 0, null, -1);
        }
    }

    internal static ServerStatusResult ParseStatusJson(byte[] jsonBytes, int latencyMs)
    {
        using var doc = JsonDocument.Parse(jsonBytes);
        var root = doc.RootElement;

        string? motd = null;
        IReadOnlyList<MotdSpan>? spans = null;
        if (root.TryGetProperty("description", out var desc))
        {
            spans = MotdFormatter.ParseJsonElement(desc);
            var sb = new StringBuilder();
            FlattenTextComponent(desc, sb);
            motd = MotdFormatter.StripFormatting(sb.ToString()).Trim();
            motd = string.Join(" ", motd.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        }

        int online = 0, max = 0;
        List<string>? samples = null;
        if (root.TryGetProperty("players", out var players) && players.ValueKind == JsonValueKind.Object)
        {
            if (players.TryGetProperty("online", out var op) && op.TryGetInt32(out var ov)) online = ov;
            if (players.TryGetProperty("max", out var mp) && mp.TryGetInt32(out var mv)) max = mv;
            if (players.TryGetProperty("sample", out var sampleEl) && sampleEl.ValueKind == JsonValueKind.Array)
            {
                samples = new List<string>();
                foreach (var entry in sampleEl.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Object &&
                        entry.TryGetProperty("name", out var nm) &&
                        nm.ValueKind == JsonValueKind.String)
                    {
                        var clean = ModMetaReader.StripFormattingCodes(nm.GetString()).Trim();
                        if (!string.IsNullOrEmpty(clean)) samples.Add(clean);
                    }
                    if (samples.Count >= 24) break;
                }
            }
        }

        string? version = null;
        int protocol = 0;
        if (root.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.Object)
        {
            if (ver.TryGetProperty("name", out var vn) && vn.ValueKind == JsonValueKind.String)
                version = ModMetaReader.StripFormattingCodes(vn.GetString()).Trim();
            if (ver.TryGetProperty("protocol", out var vp) && vp.TryGetInt32(out var pv))
                protocol = pv;
        }

        byte[]? favicon = null;
        if (root.TryGetProperty("favicon", out var fav) && fav.ValueKind == JsonValueKind.String)
        {
            var raw = fav.GetString();
            const string prefix = "data:image/png;base64,";
            if (!string.IsNullOrEmpty(raw) && raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                try { favicon = Convert.FromBase64String(raw[prefix.Length..]); } catch { }
            }
        }

        return new ServerStatusResult(
            true,
            string.IsNullOrWhiteSpace(motd) ? null : motd,
            online,
            max,
            version,
            latencyMs,
            favicon,
            protocol,
            samples,
            spans);
    }

    private static Task<(string Host, int Port)?> ResolveSrvAsync(string host, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return Task.FromResult<(string, int)?>(null);

        return Task.Run<(string, int)?>(() =>
        {
            var query = $"_minecraft._tcp.{host}";
            var status = DnsQuery(query, DnsTypeSrv, DnsQueryStandard, IntPtr.Zero, out var results, IntPtr.Zero);
            if (status != 0 || results == IntPtr.Zero)
                return null;

            try
            {
                (string Host, int Port, ushort Priority, ushort Weight)? best = null;
                var ptr = results;
                while (ptr != IntPtr.Zero)
                {
                    var rec = Marshal.PtrToStructure<DnsRecordHeader>(ptr);
                    if (rec.wType == DnsTypeSrv)
                    {
                        var srvDataPtr = ptr + Marshal.SizeOf<DnsRecordHeader>();
                        var srv = Marshal.PtrToStructure<DnsSrvData>(srvDataPtr);
                        var target = srv.pNameTarget != IntPtr.Zero
                            ? Marshal.PtrToStringUni(srv.pNameTarget)?.TrimEnd('.')
                            : null;
                        if (!string.IsNullOrWhiteSpace(target) && srv.wPort > 0)
                        {
                            if (best is null ||
                                srv.wPriority < best.Value.Priority ||
                                (srv.wPriority == best.Value.Priority && srv.wWeight > best.Value.Weight))
                            {
                                best = (target, srv.wPort, srv.wPriority, srv.wWeight);
                            }
                        }
                    }
                    ptr = rec.pNext;
                }

                return best is { } b ? (b.Host, b.Port) : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                DnsRecordListFree(results, DnsFreeRecordList);
            }
        }, ct);
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsQuery_W", CharSet = CharSet.Unicode)]
    private static extern int DnsQuery(
        string pszName,
        ushort wType,
        uint options,
        IntPtr pExtra,
        out IntPtr ppQueryResults,
        IntPtr pReserved);

    [DllImport("dnsapi.dll", EntryPoint = "DnsRecordListFree")]
    private static extern void DnsRecordListFree(IntPtr pRecordList, uint freeType);

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsRecordHeader
    {
        public IntPtr pNext;
        public IntPtr pName;
        public ushort wType;
        public ushort wDataLength;
        public uint flags;
        public uint dwTtl;
        public uint dwReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsSrvData
    {
        public IntPtr pNameTarget;
        public ushort wPriority;
        public ushort wWeight;
        public ushort wPort;
        public ushort pad;
    }

    private static void FlattenTextComponent(JsonElement element, StringBuilder sb)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                sb.Append(element.GetString());
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray()) FlattenTextComponent(item, sb);
                break;
            case JsonValueKind.Object:
                if (element.TryGetProperty("text", out var text)) FlattenTextComponent(text, sb);
                if (element.TryGetProperty("extra", out var extra)) FlattenTextComponent(extra, sb);
                break;
        }
    }

    private static byte[] FramePacket(byte[] payload)
    {
        using var ms = new MemoryStream(payload.Length + 5);
        WriteVarInt(ms, payload.Length);
        ms.Write(payload, 0, payload.Length);
        return ms.ToArray();
    }

    private static void WriteVarInt(Stream stream, int value)
    {
        var u = (uint)value;
        while (true)
        {
            if ((u & ~0x7Fu) == 0)
            {
                stream.WriteByte((byte)u);
                return;
            }
            stream.WriteByte((byte)((u & 0x7Fu) | 0x80u));
            u >>= 7;
        }
    }

    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        WriteVarInt(stream, bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static async Task<int> ReadVarIntAsync(NetworkStream stream, CancellationToken ct)
    {
        int value = 0, shift = 0;
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException();
            var b = one[0];
            value |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
            shift += 7;
            if (shift >= 35) throw new InvalidDataException("VarInt too big");
        }
    }

    private static async Task ReadExactlyAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }
}
