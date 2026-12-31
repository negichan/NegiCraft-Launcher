using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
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
    byte[]? FaviconPngBytes = null);

/// <summary>
/// Implements the standard Minecraft Java Edition Server List Ping (SLP 1.7+) protocol
/// over TCP with VarInt framing and a strict timeout.
/// </summary>
public static class ServerStatusPinger
{
    public static async Task<ServerStatusResult> PingAsync(
        string address,
        int timeoutMs = 3000,
        CancellationToken ct = default)
    {
        var (host, port) = ServerListReader.ParseAddress(address);
        if (string.IsNullOrWhiteSpace(host))
            return new ServerStatusResult(false, null, 0, 0, null, -1);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);

        try
        {
            using var client = new TcpClient();
            var sw = Stopwatch.StartNew();
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            var latency = (int)sw.ElapsedMilliseconds;

            using var stream = client.GetStream();

            // 1. Handshake packet (ID = 0x00, next state = 1 [status])
            using (var payload = new MemoryStream())
            {
                WriteVarInt(payload, 0x00);
                WriteVarInt(payload, 767); // 1.21 protocol placeholder (accepted by modern & legacy servers for status)
                WriteString(payload, host);
                payload.WriteByte((byte)((port >> 8) & 0xFF));
                payload.WriteByte((byte)(port & 0xFF));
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

            return ParseStatusJson(jsonBytes, latency);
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
        if (root.TryGetProperty("description", out var desc))
        {
            var sb = new StringBuilder();
            FlattenTextComponent(desc, sb);
            motd = ModMetaReader.StripFormattingCodes(sb.ToString()).Trim();
            motd = string.Join(" ", motd.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        }

        int online = 0, max = 0;
        if (root.TryGetProperty("players", out var players) && players.ValueKind == JsonValueKind.Object)
        {
            if (players.TryGetProperty("online", out var op) && op.TryGetInt32(out var ov)) online = ov;
            if (players.TryGetProperty("max", out var mp) && mp.TryGetInt32(out var mv)) max = mv;
        }

        string? version = null;
        if (root.TryGetProperty("version", out var ver) &&
            ver.ValueKind == JsonValueKind.Object &&
            ver.TryGetProperty("name", out var vn) &&
            vn.ValueKind == JsonValueKind.String)
        {
            version = ModMetaReader.StripFormattingCodes(vn.GetString()).Trim();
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

        return new ServerStatusResult(true, string.IsNullOrWhiteSpace(motd) ? null : motd, online, max, version, latencyMs, favicon);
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
