using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NegiCraftLauncher.Core.Multiplayer;

public sealed record SavedServerEntry(
    string Name,
    string Address,
    byte[]? IconPngBytes = null);

/// <summary>
/// Reads Minecraft's uncompressed NBT <c>servers.dat</c> file from an instance directory.
/// </summary>
public static class ServerListReader
{
    private const int MaxFileBytes = 8 * 1024 * 1024;

    public static string ServersFilePath(string gameDirectory) =>
        Path.Combine(gameDirectory, "servers.dat");

    public static IReadOnlyList<SavedServerEntry> Read(string gameDirectory)
    {
        var path = ServersFilePath(gameDirectory);
        return ReadFile(path);
    }

    public static IReadOnlyList<SavedServerEntry> ReadFile(string serversDatPath)
    {
        if (string.IsNullOrWhiteSpace(serversDatPath) || !File.Exists(serversDatPath))
            return Array.Empty<SavedServerEntry>();

        try
        {
            var fi = new FileInfo(serversDatPath);
            if (fi.Length <= 0 || fi.Length > MaxFileBytes) return Array.Empty<SavedServerEntry>();

            var data = File.ReadAllBytes(serversDatPath);
            return Parse(data);
        }
        catch
        {
            return Array.Empty<SavedServerEntry>();
        }
    }

    public static IReadOnlyList<SavedServerEntry> Parse(byte[] data)
    {
        var result = new List<SavedServerEntry>();
        if (data.Length < 4) return result;

        try
        {
            var pos = 0;
            if (ReadByte(data, ref pos) != 10) return result; // Root TAG_Compound
            SkipString(data, ref pos);

            while (pos < data.Length)
            {
                var tagType = ReadByte(data, ref pos);
                if (tagType == 0) break;
                var name = ReadString(data, ref pos);

                if (tagType == 9 && name == "servers")
                {
                    var elemType = ReadByte(data, ref pos);
                    var count = ReadInt32(data, ref pos);
                    if (elemType != 10 || count <= 0 || count > 2048) break;

                    for (var i = 0; i < count; i++)
                    {
                        string? srvName = null;
                        string? srvIp = null;
                        string? iconBase64 = null;

                        while (pos < data.Length)
                        {
                            var childType = ReadByte(data, ref pos);
                            if (childType == 0) break;
                            var childName = ReadString(data, ref pos);

                            if (childType == 8 && childName == "name") srvName = ReadString(data, ref pos);
                            else if (childType == 8 && childName == "ip") srvIp = ReadString(data, ref pos);
                            else if (childType == 8 && childName == "icon") iconBase64 = ReadString(data, ref pos);
                            else SkipPayload(data, ref pos, childType);
                        }

                        if (!string.IsNullOrWhiteSpace(srvIp))
                        {
                            byte[]? iconBytes = null;
                            if (!string.IsNullOrWhiteSpace(iconBase64))
                            {
                                try { iconBytes = Convert.FromBase64String(iconBase64); } catch { }
                            }
                            result.Add(new SavedServerEntry(
                                string.IsNullOrWhiteSpace(srvName) ? srvIp.Trim() : srvName.Trim(),
                                srvIp.Trim(),
                                iconBytes));
                        }
                    }
                    break;
                }

                SkipPayload(data, ref pos, tagType);
            }
        }
        catch
        {
            // Return whatever valid entries were parsed before corruption.
        }

        return result;
    }

    public static (string Host, int Port) ParseAddress(string address)
    {
        var trimmed = (address ?? "").Trim();
        if (trimmed.StartsWith('[') && trimmed.IndexOf(']') is > 1 and var closeIdx)
        {
            var host = trimmed[1..closeIdx];
            var rest = trimmed[(closeIdx + 1)..];
            if (rest.StartsWith(':') && int.TryParse(rest[1..], out var p) && p is > 0 and <= 65535)
                return (host, p);
            return (host, 25565);
        }

        var colon = trimmed.LastIndexOf(':');
        if (colon > 0 && colon == trimmed.IndexOf(':') &&
            int.TryParse(trimmed[(colon + 1)..], out var port) && port is > 0 and <= 65535)
        {
            return (trimmed[..colon], port);
        }

        return (trimmed, 25565);
    }

    private static byte ReadByte(byte[] data, ref int pos) => data[pos++];

    private static int ReadInt16BE(byte[] data, ref int pos)
    {
        var value = (data[pos] << 8) | data[pos + 1];
        pos += 2;
        return value;
    }

    private static int ReadInt32(byte[] data, ref int pos)
    {
        var value = (data[pos] << 24) | (data[pos + 1] << 16) | (data[pos + 2] << 8) | data[pos + 3];
        pos += 4;
        return value;
    }

    private static string ReadString(byte[] data, ref int pos)
    {
        var len = ReadInt16BE(data, ref pos);
        var text = Encoding.UTF8.GetString(data, pos, len);
        pos += len;
        return text;
    }

    private static void SkipString(byte[] data, ref int pos) => pos += ReadInt16BE(data, ref pos);

    private static void SkipPayload(byte[] data, ref int pos, byte tagType)
    {
        switch (tagType)
        {
            case 1: pos += 1; break;
            case 2: pos += 2; break;
            case 3: pos += 4; break;
            case 4: pos += 8; break;
            case 5: pos += 4; break;
            case 6: pos += 8; break;
            case 7: pos += ReadInt32(data, ref pos); break;
            case 8: SkipString(data, ref pos); break;
            case 9:
                var elemType = ReadByte(data, ref pos);
                var count = ReadInt32(data, ref pos);
                for (var i = 0; i < count; i++) SkipPayload(data, ref pos, elemType);
                break;
            case 10:
                while (true)
                {
                    var ct = ReadByte(data, ref pos);
                    if (ct == 0) break;
                    SkipString(data, ref pos);
                    SkipPayload(data, ref pos, ct);
                }
                break;
            case 11: pos += ReadInt32(data, ref pos) * 4; break;
            case 12: pos += ReadInt32(data, ref pos) * 8; break;
            default: throw new InvalidDataException($"Unknown NBT tag {tagType}");
        }
    }
}
