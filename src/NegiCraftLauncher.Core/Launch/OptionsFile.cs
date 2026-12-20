using System.Text;

namespace NegiCraftLauncher.Core.Launch;

/// <summary>
/// 游戏目录里 <c>options.txt</c> 的最小读写。这个文件归游戏管：一行一个 <c>key:value</c>，退出时整份重写。
/// 启动器只动 <c>lang</c> 这一项 —— 其余字节一个不动，包括游戏写进去的顺序、换行符，和按 UTF-8 解不出来
/// 的字节（重新编码会把它们换成乱码）。所以全程按字节找、按字节拼，只对读出来的那一小段值解码。
/// </summary>
public static class OptionsFile
{
    private static readonly UTF8Encoding LenientUtf8 = new(false, false);

    public static string PathIn(string gameDirectory) => Path.Combine(gameDirectory, "options.txt");

    /// <summary>文件里现在写的这一项；文件不存在、或者没写过这一项，都是 <c>null</c>。</summary>
    public static string? Read(string path, string key)
    {
        var raw = ReadBytes(path);
        if (FindLine(raw, key) is not { } line) return null;
        return LenientUtf8.GetString(raw, line.ValueStart, line.End - line.ValueStart);
    }

    /// <summary>有这一项就只改它的值，没有就补一行。返回 <c>false</c> ＝ 已经是这个值，没动。</summary>
    public static bool SetKey(string path, string key, string value)
    {
        var raw = ReadBytes(path);
        var valueBytes = LenientUtf8.GetBytes(value);

        if (FindLine(raw, key) is not { } line)
        {
            // 跟着文件原有的换行走；新文件按这台机器的约定 —— 游戏在 Windows 上写出来的 options.txt 就是 CRLF。
            var newline = raw.Length == 0 ? Environment.NewLine : raw.AsSpan().IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n";
            var needsLeading = raw.Length > 0 && raw[^1] != (byte)'\n';
            var text = (needsLeading ? newline : "") + key + ":" + value + newline;

            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(LenientUtf8.GetBytes(text));
            return true;
        }

        var length = line.End - line.ValueStart;
        if (LenientUtf8.GetString(raw, line.ValueStart, length) == value) return false;

        // 只换掉值那几个字节，前后原样接回去。先写临时文件再顶替，不会留下一份写了一半的文件。
        var updated = new byte[raw.Length - length + valueBytes.Length];
        raw.AsSpan(0, line.ValueStart).CopyTo(updated);
        valueBytes.CopyTo(updated.AsSpan(line.ValueStart));
        raw.AsSpan(line.End).CopyTo(updated.AsSpan(line.ValueStart + valueBytes.Length));

        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, updated);
        File.Move(temporary, path, overwrite: true);
        return true;
    }

    /// <summary>
    /// UTF-8 BOM 的三个字节。<b>不能写成 <c>"\xEF\xBB\xBF"u8</c></b> —— 那是三个字符 U+00EF / U+00BB / U+00BF，
    /// 按 UTF-8 编码出来是六个字节。
    /// </summary>
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>这一行从值的第一个字节到行尾（不含换行符）的范围。</summary>
    private readonly record struct LineRange(int ValueStart, int End);

    private static LineRange? FindLine(ReadOnlySpan<byte> raw, string key)
    {
        var prefix = Encoding.UTF8.GetBytes(key + ":");

        var position = 0;
        while (position <= raw.Length)
        {
            var newline = raw[position..].IndexOf((byte)'\n');
            var end = newline < 0 ? raw.Length : position + newline;

            // 带 BOM 的文件第一行前面挂着三个字节的 BOM，不算这一行的内容。
            var start = position == 0 && raw.StartsWith(Utf8Bom) ? Utf8Bom.Length : position;
            var contentEnd = end > start && raw[end - 1] == (byte)'\r' ? end - 1 : end;

            if (raw[start..contentEnd].StartsWith(prefix))
            {
                return new LineRange(start + prefix.Length, contentEnd);
            }

            if (newline < 0) break;
            position = end + 1;
        }

        return null;
    }

    private static byte[] ReadBytes(string path)
    {
        try
        {
            // 游戏开着的时候它可能也在读写这个文件；只读、不锁，读不到就当空文件。
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }
}
