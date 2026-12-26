namespace NegiCraftLauncher.Core.Localization;

/// <summary>
/// 预留的资源本地化元信息（如模组中文名、简介与百科链接）。
/// 当前阶段不做具体翻译数据源，只固定契约方便未来接入。
/// </summary>
public sealed record LocalizedResourceInfo(
    string? DisplayName = null,
    string? Summary = null,
    string? WikiUrl = null);

/// <summary>
/// 资源内容本地化提供者接口（与界面语言包解耦）。
/// 未来如需接入 MC百科 / 社区开源译名表 / 在线镜像，只需实现此接口并挂到 <see cref="Loc.ResourceProvider"/>。
/// </summary>
public interface IResourceLocalizationProvider
{
    LocalizedResourceInfo? TryGet(string source, string projectId, string culture);
}

/// <summary>默认空实现：透传原始资源名称与简介。</summary>
public sealed class NoOpResourceLocalizationProvider : IResourceLocalizationProvider
{
    public static readonly NoOpResourceLocalizationProvider Instance = new();

    private NoOpResourceLocalizationProvider()
    {
    }

    public LocalizedResourceInfo? TryGet(string source, string projectId, string culture) => null;
}
