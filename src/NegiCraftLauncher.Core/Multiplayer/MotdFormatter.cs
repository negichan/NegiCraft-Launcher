using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace NegiCraftLauncher.Core.Multiplayer;

public sealed record MotdSpan(
    string Text,
    string ColorHex = "#E4E4E7",
    bool Bold = false,
    bool Italic = false,
    bool Underline = false,
    bool Strikethrough = false);

/// <summary>
/// Parses Minecraft MOTD descriptions (JSON Chat Components, legacy <c>§</c> codes,
/// <c>§x§R§R§G§G§B§B</c>, <c>§#RRGGBB</c>, and <c>&amp;</c> codes) into styled spans.
/// Unrecognized or malformed <c>§</c> sequences (such as a bare <c>§x</c>) are stripped,
/// matching the official Minecraft client.
/// </summary>
public static class MotdFormatter
{
    private const string DefaultColor = "#E4E4E7";

    private static readonly Dictionary<char, string> LegacyColors = new()
    {
        ['0'] = "#52525B", // Black lifted slightly for dark surfaces
        ['1'] = "#3B82F6", // Dark Blue
        ['2'] = "#16A34A", // Dark Green
        ['3'] = "#06B6D4", // Dark Aqua
        ['4'] = "#DC2626", // Dark Red
        ['5'] = "#9333EA", // Dark Purple
        ['6'] = "#F59E0B", // Gold
        ['7'] = "#A1A1AA", // Gray
        ['8'] = "#71717A", // Dark Gray
        ['9'] = "#60A5FA", // Blue
        ['a'] = "#4ADE80", // Green
        ['b'] = "#22D3EE", // Aqua
        ['c'] = "#F87171", // Red
        ['d'] = "#E879F9", // Light Purple
        ['e'] = "#FACC15", // Yellow
        ['f'] = "#FAFAFA", // White
    };

    private static readonly Dictionary<string, string> NamedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = "#52525B",
        ["dark_blue"] = "#3B82F6",
        ["dark_green"] = "#16A34A",
        ["dark_aqua"] = "#06B6D4",
        ["dark_red"] = "#DC2626",
        ["dark_purple"] = "#9333EA",
        ["gold"] = "#F59E0B",
        ["gray"] = "#A1A1AA",
        ["dark_gray"] = "#71717A",
        ["blue"] = "#60A5FA",
        ["green"] = "#4ADE80",
        ["aqua"] = "#22D3EE",
        ["red"] = "#F87171",
        ["light_purple"] = "#E879F9",
        ["yellow"] = "#FACC15",
        ["white"] = "#FAFAFA",
    };

    private readonly record struct StyleState(
        string ColorHex,
        bool Bold,
        bool Italic,
        bool Underline,
        bool Strikethrough)
    {
        public static readonly StyleState Default = new(DefaultColor, false, false, false, false);
    }

    public static IReadOnlyList<MotdSpan> ParseJsonElement(JsonElement element)
    {
        var result = new List<MotdSpan>();
        VisitComponent(element, StyleState.Default, result);
        return result;
    }

    public static IReadOnlyList<MotdSpan> ParseLegacy(string text)
    {
        var result = new List<MotdSpan>();
        if (!string.IsNullOrEmpty(text))
            AppendLegacyText(text, StyleState.Default, result);
        return result;
    }

    public static string StripFormatting(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var spans = ParseLegacy(text);
        var sb = new StringBuilder(text.Length);
        foreach (var s in spans) sb.Append(s.Text);
        return sb.ToString();
    }

    private static void VisitComponent(JsonElement element, StyleState inherited, List<MotdSpan> output)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                AppendLegacyText(element.GetString() ?? "", inherited, output);
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    VisitComponent(item, inherited, output);
                break;

            case JsonValueKind.Object:
                var state = inherited;
                if (element.TryGetProperty("color", out var colorEl) && colorEl.ValueKind == JsonValueKind.String)
                {
                    var resolved = ResolveColor(colorEl.GetString());
                    if (resolved is not null) state = state with { ColorHex = resolved };
                }
                if (element.TryGetProperty("bold", out var bEl) && bEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    state = state with { Bold = bEl.GetBoolean() };
                if (element.TryGetProperty("italic", out var iEl) && iEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    state = state with { Italic = iEl.GetBoolean() };
                if (element.TryGetProperty("underlined", out var uEl) && uEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    state = state with { Underline = uEl.GetBoolean() };
                if (element.TryGetProperty("strikethrough", out var sEl) && sEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    state = state with { Strikethrough = sEl.GetBoolean() };

                if (element.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                    AppendLegacyText(textEl.GetString() ?? "", state, output);
                else if (element.TryGetProperty("translate", out var trEl) && trEl.ValueKind == JsonValueKind.String)
                    AppendLegacyText(trEl.GetString() ?? "", state, output);

                if (element.TryGetProperty("extra", out var extraEl) && extraEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var child in extraEl.EnumerateArray())
                        VisitComponent(child, state, output);
                }
                break;
        }
    }

    private static string? ResolveColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (NamedColors.TryGetValue(trimmed, out var named)) return named;
        if (trimmed.StartsWith('#') && trimmed.Length == 7 && IsHexDigits(trimmed.AsSpan(1, 6)))
            return trimmed.ToUpperInvariant();
        return null;
    }

    private static bool IsHexDigits(ReadOnlySpan<char> span)
    {
        foreach (var ch in span)
        {
            var isHex = (ch is >= '0' and <= '9') || (ch is >= 'a' and <= 'f') || (ch is >= 'A' and <= 'F');
            if (!isHex) return false;
        }
        return true;
    }

    private static void AppendLegacyText(string text, StyleState state, List<MotdSpan> output)
    {
        var sb = new StringBuilder();
        var current = state;

        void Flush()
        {
            if (sb.Length == 0) return;
            output.Add(new MotdSpan(
                sb.ToString(),
                current.ColorHex,
                current.Bold,
                current.Italic,
                current.Underline,
                current.Strikethrough));
            sb.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\r') continue;

            if (ch == '§')
            {
                if (i + 1 >= text.Length) continue; // drop trailing lone §
                var code = char.ToLowerInvariant(text[i + 1]);

                // §x§R§R§G§G§B§B
                if (code == 'x')
                {
                    if (i + 13 < text.Length)
                    {
                        var hex = new char[7];
                        hex[0] = '#';
                        var ok = true;
                        for (var j = 0; j < 6; j++)
                        {
                            if (text[i + 2 + j * 2] != '§' && text[i + 2 + j * 2] != '&') { ok = false; break; }
                            hex[j + 1] = text[i + 3 + j * 2];
                        }
                        if (ok && IsHexDigits(hex.AsSpan(1, 6)))
                        {
                            Flush();
                            current = new StyleState(new string(hex).ToUpperInvariant(), false, false, false, false);
                            i += 13;
                            continue;
                        }
                    }
                    // Bare/malformed §x -> strip both characters, matching Minecraft client.
                    i++;
                    continue;
                }

                // §#RRGGBB
                if (code == '#' && i + 7 < text.Length && IsHexDigits(text.AsSpan(i + 2, 6)))
                {
                    Flush();
                    current = new StyleState("#" + text.Substring(i + 2, 6).ToUpperInvariant(), false, false, false, false);
                    i += 7;
                    continue;
                }

                if (ApplyFormatCode(code, ref current, Flush))
                {
                    i++;
                    continue;
                }

                // Unknown §<code> -> strip both characters just like Minecraft.
                i++;
                continue;
            }

            // Only treat '&' as a legacy format prefix when not embedded inside a word (preserves "Q&A", "AT&T", etc.).
            if (ch == '&' && i + 1 < text.Length && (i == 0 || !char.IsAsciiLetterOrDigit(text[i - 1])))
            {
                var code = char.ToLowerInvariant(text[i + 1]);

                // &#RRGGBB
                if (code == '#' && i + 7 < text.Length && IsHexDigits(text.AsSpan(i + 2, 6)))
                {
                    Flush();
                    current = new StyleState("#" + text.Substring(i + 2, 6).ToUpperInvariant(), false, false, false, false);
                    i += 7;
                    continue;
                }

                // &x&R&R&G&G&B&B
                if (code == 'x' && i + 13 < text.Length)
                {
                    var hex = new char[7];
                    hex[0] = '#';
                    var ok = true;
                    for (var j = 0; j < 6; j++)
                    {
                        if (text[i + 2 + j * 2] != '&' && text[i + 2 + j * 2] != '§') { ok = false; break; }
                        hex[j + 1] = text[i + 3 + j * 2];
                    }
                    if (ok && IsHexDigits(hex.AsSpan(1, 6)))
                    {
                        Flush();
                        current = new StyleState(new string(hex).ToUpperInvariant(), false, false, false, false);
                        i += 13;
                        continue;
                    }
                }

                if (ApplyFormatCode(code, ref current, Flush))
                {
                    i++;
                    continue;
                }
            }

            sb.Append(ch);
        }

        Flush();
    }

    private static bool ApplyFormatCode(char code, ref StyleState current, Action flush)
    {
        if (LegacyColors.TryGetValue(code, out var hexColor))
        {
            flush();
            current = new StyleState(hexColor, false, false, false, false);
            return true;
        }

        switch (code)
        {
            case 'l': flush(); current = current with { Bold = true }; return true;
            case 'o': flush(); current = current with { Italic = true }; return true;
            case 'n': flush(); current = current with { Underline = true }; return true;
            case 'm': flush(); current = current with { Strikethrough = true }; return true;
            case 'k': return true;
            case 'r': flush(); current = StyleState.Default; return true;
            default: return false;
        }
    }
}
