using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace NegiCraftLauncher.Core.Localization;

/// <summary>
/// 轻量级多语言服务：内置 <c>zh-CN</c> / <c>en-US</c> JSON 语言包，支持跟随系统、运行时热切换并通知 WPF/Avalonia 刷新绑定。
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public const string System = "system";
    public const string ZhCn = "zh-CN";
    public const string EnUs = "en-US";

    private static readonly Assembly CoreAssembly = typeof(Loc).Assembly;
    private static readonly IReadOnlyDictionary<string, string> FallbackDict = LoadEmbedded(ZhCn);

    private IReadOnlyDictionary<string, string> _activeDict = FallbackDict;
    private string _currentCulture = ZhCn;

    public static Loc Current { get; } = new();

    /// <summary>预留的模组/资源本地化提供者（当前默认空实现）。</summary>
    public static IResourceLocalizationProvider ResourceProvider { get; set; } = NoOpResourceLocalizationProvider.Instance;

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler<string>? LanguageChanged;

    public string CurrentCulture => _currentCulture;

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        if (_activeDict.TryGetValue(key, out var val)) return val;
        if (FallbackDict.TryGetValue(key, out var fb)) return fb;
        return key;
    }

    public static string ResolveSystemCulture()
    {
        var name = CultureInfo.CurrentUICulture.Name;
        return name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? ZhCn : EnUs;
    }

    public static string NormalizePreference(string? preference) =>
        preference?.Trim().ToLowerInvariant() switch
        {
            "en" or "en-us" or "en-gb" => EnUs,
            "zh" or "zh-cn" or "zh-hans" or "zh-tw" or "zh-hk" or "zh-hant" => ZhCn,
            _ => System,
        };

    public static string NormalizeCulture(string? culture) =>
        culture?.Trim().ToLowerInvariant() switch
        {
            "system" or "" or null => ResolveSystemCulture(),
            "en" or "en-us" or "en-gb" => EnUs,
            _ => ZhCn,
        };

    public void SetLanguage(string? culture)
    {
        var normalized = NormalizeCulture(culture);
        if (string.Equals(_currentCulture, normalized, StringComparison.Ordinal)) return;

        _activeDict = normalized == ZhCn ? FallbackDict : LoadEmbedded(normalized);
        _currentCulture = normalized;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentCulture)));
        LanguageChanged?.Invoke(this, normalized);
    }

    private static IReadOnlyDictionary<string, string> LoadEmbedded(string culture)
    {
        var resourceName = $"NegiCraftLauncher.Core.Localization.Strings.{culture}.json";
        try
        {
            using var stream = CoreAssembly.GetManifestResourceStream(resourceName);
            if (stream is null) return new Dictionary<string, string>(StringComparer.Ordinal);
            using var reader = new StreamReader(stream);
            var json = reader.ReadToEnd();
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                   ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }
}
