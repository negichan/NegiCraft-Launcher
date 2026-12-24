using System;
using System.IO;
using System.Linq;

namespace NegiCraftLauncher.Core.Versions;

/// <summary>
/// 从已展开的版本清单中提炼真实的 Minecraft 版本号与加载器坐标，供实例扫描和整合包导出共用。
/// </summary>
public static class VersionMetadataHelper
{
    public sealed record DetectedLoader(string Kind, string Version, string? MinecraftVersion)
    {
        /// <summary>Modrinth 的依赖键：Fabric 用连字符，Quilt 用下划线。</summary>
        public string DependencyKey => Kind == "quilt-loader" ? "quilt_loader" : Kind;
    }

    public static string ResolveMinecraftVersion(ResolvedVersion resolved, string? fallback = null)
    {
        if (!string.IsNullOrWhiteSpace(resolved.Profile.ClientVersion))
        {
            return resolved.Profile.ClientVersion!.Trim();
        }

        // Forge 老 profile 没继承链、也没 clientVersion 时，MC 版本写在加载器坐标里。
        if (FindLoader(resolved, throwOnIncomplete: false) is { MinecraftVersion: { Length: > 0 } fromLoader })
        {
            return fromLoader;
        }

        if (!string.IsNullOrWhiteSpace(resolved.Profile.Jar))
        {
            return resolved.Profile.Jar!.Trim();
        }

        if (!string.IsNullOrWhiteSpace(resolved.RootVersionId))
        {
            return resolved.RootVersionId;
        }

        return fallback ?? "";
    }

    public static DetectedLoader? FindLoader(ResolvedVersion resolved, bool throwOnIncomplete = false)
    {
        foreach (var name in resolved.Profile.Libraries.Select(l => l.Name))
        {
            if (name.StartsWith("net.fabricmc:fabric-loader:", StringComparison.OrdinalIgnoreCase))
            {
                return Loader("fabric-loader", name, throwOnIncomplete);
            }

            if (name.StartsWith("org.quiltmc:quilt-loader:", StringComparison.OrdinalIgnoreCase))
            {
                return Loader("quilt-loader", name, throwOnIncomplete);
            }

            if (name.StartsWith("net.neoforged:neoforge:", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("net.neoforged:forge:", StringComparison.OrdinalIgnoreCase))
            {
                return Loader("neoforge", name, throwOnIncomplete);
            }

            if (name.StartsWith("net.minecraftforge:forge:", StringComparison.OrdinalIgnoreCase))
            {
                var coordinate = Part(name, 2);
                var dash = coordinate.IndexOf('-');

                // Forge 的坐标把游戏版本写进去了（1.16.5-36.2.20），这里把 MC 版本和加载器版本拆开。
                return dash > 0
                    ? new DetectedLoader("forge", coordinate[(dash + 1)..], coordinate[..dash])
                    : new DetectedLoader("forge", coordinate, null);
            }
        }

        return null;

        static DetectedLoader? Loader(string kind, string coordinate, bool throwOnIncomplete)
        {
            var version = Part(coordinate, 2);
            if (version.Length == 0)
            {
                if (throwOnIncomplete) throw new InvalidDataException($"加载器坐标不完整：{coordinate}");
                return null;
            }
            return new DetectedLoader(kind, version, null);
        }
    }

    private static string Part(string coordinate, int index)
    {
        var parts = coordinate.Split(':');
        return parts.Length > index ? parts[index] : "";
    }
}
