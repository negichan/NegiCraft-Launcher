using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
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

        // Some external tools or backups gzip-compress servers.dat; handle it transparently.
        if (data[0] == 0x1F && data[1] == 0x8B)
        {
            try
            {
                using var input = new MemoryStream(data);
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                gzip.CopyTo(output);
                data = output.ToArray();
            }
            catch
            {
                return result;
            }
        }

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

    public static bool HasExplicitPort(string address)
    {
        var trimmed = (address ?? "").Trim();
        if (trimmed.StartsWith('[') && trimmed.IndexOf(']') is > 1 and var closeIdx)
        {
            var rest = trimmed[(closeIdx + 1)..];
            return rest.StartsWith(':') && int.TryParse(rest[1..], out var p) && p is > 0 and <= 65535;
        }
        var colon = trimmed.LastIndexOf(':');
        return colon > 0 && colon == trimmed.IndexOf(':') &&
               int.TryParse(trimmed[(colon + 1)..], out var port) && port is > 0 and <= 65535;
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

    /// <summary>
    /// Appends a server entry to <c>servers.dat</c> (preserving existing entries and icons).
    /// Returns <c>false</c> when an entry with the exact same address already exists.
    /// </summary>
    public static bool Add(string gameDirectory, SavedServerEntry entry)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            throw new ArgumentException("Game directory is required.", nameof(gameDirectory));
        var address = (entry.Address ?? "").Trim();
        if (string.IsNullOrWhiteSpace(address))
            throw new ArgumentException("Server address is required.", nameof(entry));

        var existing = new List<SavedServerEntry>(Read(gameDirectory));
        foreach (var item in existing)
        {
            if (string.Equals(item.Address, address, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        var name = string.IsNullOrWhiteSpace(entry.Name) ? address : entry.Name.Trim();
        existing.Add(new SavedServerEntry(name, address, entry.IconPngBytes));
        Write(gameDirectory, existing);
        return true;
    }

    /// <summary>
    /// Updates an existing server entry (preserving its icon and order).
    /// Returns <c>false</c> if the target address wasn't found or the new address collides with another entry.
    /// </summary>
    public static bool Update(string gameDirectory, string originalAddress, string newName, string newAddress)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) ||
            string.IsNullOrWhiteSpace(originalAddress) ||
            string.IsNullOrWhiteSpace(newAddress))
            return false;

        var oldAddr = originalAddress.Trim();
        var addr = newAddress.Trim();
        var existing = new List<SavedServerEntry>(Read(gameDirectory));
        var index = existing.FindIndex(item =>
            string.Equals(item.Address.Trim(), oldAddr, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return false;

        var duplicate = existing.FindIndex(item =>
            string.Equals(item.Address.Trim(), addr, StringComparison.OrdinalIgnoreCase));
        if (duplicate >= 0 && duplicate != index) return false;

        var name = string.IsNullOrWhiteSpace(newName) ? addr : newName.Trim();
        existing[index] = existing[index] with { Name = name, Address = addr };
        Write(gameDirectory, existing);
        return true;
    }

    /// <summary>
    /// Removes the server entry matching <paramref name="address"/> (case-insensitive) from <c>servers.dat</c>.
    /// </summary>
    public static bool Remove(string gameDirectory, string address)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || string.IsNullOrWhiteSpace(address))
            return false;

        var existing = new List<SavedServerEntry>(Read(gameDirectory));
        var removed = existing.RemoveAll(item =>
            string.Equals(item.Address.Trim(), address.Trim(), StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return false;

        Write(gameDirectory, existing);
        return true;
    }

    /// <summary>
    /// Writes Minecraft's uncompressed NBT <c>servers.dat</c> atomically.
    /// </summary>
    public static void Write(string gameDirectory, IReadOnlyList<SavedServerEntry> entries)
    {
        Directory.CreateDirectory(gameDirectory);
        var path = ServersFilePath(gameDirectory);
        var data = Serialize(entries);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }

    public static byte[] Serialize(IReadOnlyList<SavedServerEntry> entries)
    {
        using var ms = new MemoryStream();
        // Root TAG_Compound with empty name
        ms.WriteByte(10);
        WriteString(ms, "");

        // TAG_List "servers" of TAG_Compound
        ms.WriteByte(9);
        WriteString(ms, "servers");
        ms.WriteByte(10);
        WriteInt32(ms, entries.Count);

        foreach (var srv in entries)
        {
            ms.WriteByte(8);
            WriteString(ms, "name");
            WriteString(ms, string.IsNullOrWhiteSpace(srv.Name) ? srv.Address : srv.Name);

            ms.WriteByte(8);
            WriteString(ms, "ip");
            WriteString(ms, srv.Address);

            if (srv.IconPngBytes is { Length: > 0 })
            {
                ms.WriteByte(8);
                WriteString(ms, "icon");
                WriteString(ms, Convert.ToBase64String(srv.IconPngBytes));
            }

            ms.WriteByte(1);
            WriteString(ms, "hideAddress");
            ms.WriteByte(0);

            ms.WriteByte(0); // End server compound
        }

        ms.WriteByte(0); // End root compound
        return ms.ToArray();
    }

    private static void WriteInt16BE(Stream s, int value)
    {
        s.WriteByte((byte)((value >> 8) & 0xFF));
        s.WriteByte((byte)(value & 0xFF));
    }

    private static void WriteInt32(Stream s, int value)
    {
        s.WriteByte((byte)((value >> 24) & 0xFF));
        s.WriteByte((byte)((value >> 16) & 0xFF));
        s.WriteByte((byte)((value >> 8) & 0xFF));
        s.WriteByte((byte)(value & 0xFF));
    }

    private static void WriteString(Stream s, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? "");
        if (bytes.Length > ushort.MaxValue)
            throw new InvalidDataException("NBT string exceeds maximum length.");
        WriteInt16BE(s, bytes.Length);
        s.Write(bytes, 0, bytes.Length);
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

    private static void SkipString(byte[] data, ref int pos)
    {
        var len = ReadInt16BE(data, ref pos);
        pos += len;
    }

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
            case 7:
                var byteLen = ReadInt32(data, ref pos);
                pos += byteLen;
                break;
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
            case 11:
                var intCount = ReadInt32(data, ref pos);
                pos += intCount * 4;
                break;
            case 12:
                var longCount = ReadInt32(data, ref pos);
                pos += longCount * 8;
                break;
            default: throw new InvalidDataException($"Unknown NBT tag {tagType}");
        }
    }
}
