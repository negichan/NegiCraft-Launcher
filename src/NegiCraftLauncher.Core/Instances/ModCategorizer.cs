using System;
using System.Collections.Generic;
using System.Linq;

namespace NegiCraftLauncher.Core.Instances;

public enum ModCategory
{
    All,
    Performance,
    Library,
    Shader,
    Map,
    Ui,
    Gameplay,
    Other,
}

/// <summary>
/// Deterministic offline classifier for Minecraft mods based on mod ID, display name,
/// description, and declared dependencies. Zero network calls.
/// </summary>
public static class ModCategorizer
{
    private static readonly string[] PerformanceKeys =
    [
        "sodium", "lithium", "phosphor", "starlight", "ferrite", "entityculling",
        "modernfix", "immediatelyfast", "embeddium", "rubidium", "radium", "canary",
        "saturn", "memoryleakfix", "dynamic-fps", "dynamicfps", "moreculling",
        "krypton", "noisium", "c2me", "scalablelux", "badoptimizations", "threadtweak",
        "optifine", "fps", "optim", "cull", "fastload", "clumps",
    ];

    private static readonly string[] LibraryKeys =
    [
        "fabric-api", "fabricapi", "fabric-language-kotlin", "quilted-fabric-api", "qsl",
        "cloth-config", "architectury", "geckolib", "curios", "trinkets", "cardinal-components",
        "yacl", "yet_another_config_lib", "placeholder-api", "balm", "collective",
        "kotlinforforge", "flib", "bookshelf", "moonlight", "patchouli", "jei", "rei", "emi",
        "oωo", "owo-lib", "cicada", "konkrete", "melody", "puzzle", "library", "api", "core",
        "lib", "config", "commons", "framework",
    ];

    private static readonly string[] ShaderKeys =
    [
        "iris", "oculus", "indium", "optifine", "shader", "polytone", "continuum",
        "euphoria", "dh-iris", "distanthorizons", "distant-horizons", "bobby",
    ];

    private static readonly string[] MapKeys =
    [
        "xaero", "journeymap", "voxelmap", "minimap", "worldmap", "bluemap", "dynmap",
        "waystones", "antique-atlas", "map",
    ];

    private static readonly string[] UiKeys =
    [
        "modmenu", "appleskin", "jade", "wthit", "hwyla", "theoneprobe", "inventoryprofiles",
        "invtweaks", "mousetweaks", "controlling", "searchables", "shulkerboxtooltip",
        "tooltip", "zoomify", "wi-zoom", "ok-zoomer", "reeses-sodium-options", "blur",
        "hud", "gui", "title", "menu", "rei", "jei", "emi", "betterf3", "notenoughanimations",
        "eatinganimation", "appleskin", "replaymod", "freecam", "chat", "soundphysics",
    ];

    private static readonly string[] GameplayKeys =
    [
        "create", "botania", "mekanism", "thermal", "appliedenergistics", "ae2",
        "refinestorage", "refinedstorage", "farmersdelight", "twilight", "aether",
        "biomesoplenty", "terralith", "incendium", "yung", "supplementaries", "quark",
        "origins", "iceandfire", "cobblemon", "pixelmon", "alexsmobs", "alexscaves",
        "tconstruct", "immersive", "bloodmagic", "astralsorcery", "arsnouveau",
        "cataclysm", "betterend", "betternether", "travelersbackpack", "sophisticatedbackpacks",
    ];

    public static ModCategory Classify(string? modId, string? name, string? fileName = null, string? description = null)
    {
        var haystackId = string.Join(' ', new[] { modId, fileName }
            .Where(s => !string.IsNullOrWhiteSpace(s)))
            .ToLowerInvariant();
        var haystackAll = string.Join(' ', new[] { modId, name, fileName, description }
            .Where(s => !string.IsNullOrWhiteSpace(s)))
            .ToLowerInvariant();

        if (ContainsAny(haystackId, ShaderKeys)) return ModCategory.Shader;
        if (ContainsAny(haystackId, PerformanceKeys)) return ModCategory.Performance;
        if (ContainsAny(haystackId, MapKeys)) return ModCategory.Map;
        if (ContainsAny(haystackId, UiKeys)) return ModCategory.Ui;
        if (ContainsAny(haystackId, GameplayKeys)) return ModCategory.Gameplay;
        if (ContainsAny(haystackId, LibraryKeys)) return ModCategory.Library;

        if (ContainsAny(haystackAll, ShaderKeys)) return ModCategory.Shader;
        if (ContainsAny(haystackAll, PerformanceKeys)) return ModCategory.Performance;
        if (ContainsAny(haystackAll, MapKeys)) return ModCategory.Map;
        if (ContainsAny(haystackAll, UiKeys)) return ModCategory.Ui;
        if (ContainsAny(haystackAll, GameplayKeys)) return ModCategory.Gameplay;

        return ModCategory.Other;
    }

    public static string KeyOf(ModCategory category) => category switch
    {
        ModCategory.All => "all",
        ModCategory.Performance => "performance",
        ModCategory.Library => "library",
        ModCategory.Shader => "shader",
        ModCategory.Map => "map",
        ModCategory.Ui => "ui",
        ModCategory.Gameplay => "gameplay",
        _ => "other",
    };

    public static ModCategory ParseKey(string? key) => key?.ToLowerInvariant() switch
    {
        "performance" => ModCategory.Performance,
        "library" => ModCategory.Library,
        "shader" => ModCategory.Shader,
        "map" => ModCategory.Map,
        "ui" => ModCategory.Ui,
        "gameplay" => ModCategory.Gameplay,
        "other" => ModCategory.Other,
        _ => ModCategory.All,
    };

    private static bool ContainsAny(string haystack, string[] keys)
    {
        if (haystack.Length == 0) return false;
        foreach (var key in keys)
        {
            if (haystack.Contains(key, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
