using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NegiCraftLauncher.Core.Launch;

public enum BinarySearchStatus
{
    Idle,
    Testing,
    Found,
    NoSuspects,
}

/// <summary>
/// Guides players through binary-searching a crashing modpack:
/// each round disables half of the remaining suspect mods, then narrows the set
/// based on whether the game still crashes or launches cleanly.
/// </summary>
public sealed class BinarySearchTroubleshooter
{
    private const string DisabledSuffix = ".disabled";

    private readonly List<string> _allOriginalEnabled = new();
    private readonly List<string> _suspects = new();
    private readonly HashSet<string> _disabledBySession = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _activeHalf = new();
    private List<string> _inactiveHalf = new();

    public BinarySearchStatus Status { get; private set; } = BinarySearchStatus.Idle;
    public int Round { get; private set; }
    public int SuspectCount => _suspects.Count;
    public int EstimatedStepsLeft => _suspects.Count <= 1 ? 0 : (int)Math.Ceiling(Math.Log2(_suspects.Count));
    public IReadOnlyList<string> Suspects => _suspects;
    public string? CulpritBaseName => Status == BinarySearchStatus.Found && _suspects.Count == 1 ? _suspects[0] : null;
    public IReadOnlyList<string> DisabledInCurrentRound => _inactiveHalf;
    public IReadOnlyList<string> ActiveInCurrentRound => _activeHalf;

    /// <summary>
    /// Starts a binary search over the currently enabled <c>.jar</c> file names in <paramref name="modsDirectory"/>.
    /// Returns the number of mods disabled for the first round.
    /// </summary>
    public int Start(string modsDirectory)
    {
        if (!Directory.Exists(modsDirectory))
        {
            Status = BinarySearchStatus.NoSuspects;
            return 0;
        }

        var enabled = Directory.EnumerateFiles(modsDirectory, "*.jar", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Cast<string>()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _allOriginalEnabled.Clear();
        _allOriginalEnabled.AddRange(enabled);
        _suspects.Clear();
        _suspects.AddRange(enabled);
        _disabledBySession.Clear();
        _activeHalf.Clear();
        _inactiveHalf.Clear();
        Round = 0;

        if (_suspects.Count == 0)
        {
            Status = BinarySearchStatus.NoSuspects;
            return 0;
        }

        if (_suspects.Count == 1)
        {
            Status = BinarySearchStatus.Found;
            return 0;
        }

        return PrepareNextRound(modsDirectory);
    }

    /// <summary>
    /// Call when the test launch STILL crashed -> the culprit is in the currently active half.
    /// </summary>
    public int MarkCrashed(string modsDirectory)
    {
        if (Status != BinarySearchStatus.Testing) return 0;

        _suspects.Clear();
        _suspects.AddRange(_activeHalf);

        if (_suspects.Count <= 1)
        {
            Status = _suspects.Count == 1 ? BinarySearchStatus.Found : BinarySearchStatus.NoSuspects;
            return 0;
        }

        return PrepareNextRound(modsDirectory);
    }

    /// <summary>
    /// Call when the test launch SUCCEEDED -> the culprit is in the disabled half.
    /// </summary>
    public int MarkSucceeded(string modsDirectory)
    {
        if (Status != BinarySearchStatus.Testing) return 0;

        _suspects.Clear();
        _suspects.AddRange(_inactiveHalf);

        if (_suspects.Count <= 1)
        {
            Status = _suspects.Count == 1 ? BinarySearchStatus.Found : BinarySearchStatus.NoSuspects;
            return 0;
        }

        return PrepareNextRound(modsDirectory);
    }

    /// <summary>
    /// Restores all mods that were disabled by this troubleshooter session.
    /// Optionally keeps the identified culprit disabled.
    /// </summary>
    public int RestoreAll(string modsDirectory, bool keepCulpritDisabled = false)
    {
        var culprit = keepCulpritDisabled ? CulpritBaseName : null;
        var restored = 0;

        if (Directory.Exists(modsDirectory))
        {
            foreach (var name in _allOriginalEnabled)
            {
                if (culprit is not null && string.Equals(name, culprit, StringComparison.OrdinalIgnoreCase))
                {
                    SetModEnabled(modsDirectory, name, enabled: false);
                    continue;
                }

                if (SetModEnabled(modsDirectory, name, enabled: true))
                {
                    restored++;
                }
            }
        }

        _disabledBySession.Clear();
        _activeHalf.Clear();
        _inactiveHalf.Clear();
        if (!keepCulpritDisabled)
        {
            _suspects.Clear();
            _allOriginalEnabled.Clear();
            Round = 0;
            Status = BinarySearchStatus.Idle;
        }
        return restored;
    }

    private int PrepareNextRound(string modsDirectory)
    {
        Round++;
        var mid = _suspects.Count / 2;
        if (mid <= 0) mid = 1;

        _activeHalf = _suspects.Take(mid).ToList();
        _inactiveHalf = _suspects.Skip(mid).ToList();

        var activeSet = new HashSet<string>(_activeHalf, StringComparer.OrdinalIgnoreCase);
        var disabledCount = 0;

        foreach (var name in _allOriginalEnabled)
        {
            var shouldEnable = activeSet.Contains(name);
            SetModEnabled(modsDirectory, name, shouldEnable);
            if (!shouldEnable)
            {
                _disabledBySession.Add(name);
                disabledCount++;
            }
            else
            {
                _disabledBySession.Remove(name);
            }
        }

        Status = BinarySearchStatus.Testing;
        return disabledCount;
    }

    private static bool SetModEnabled(string modsDirectory, string jarFileName, bool enabled)
    {
        var jarPath = Path.Combine(modsDirectory, jarFileName);
        var disabledPath = jarPath + DisabledSuffix;

        try
        {
            if (enabled && File.Exists(disabledPath) && !File.Exists(jarPath))
            {
                File.Move(disabledPath, jarPath);
                return true;
            }

            if (!enabled && File.Exists(jarPath) && !File.Exists(disabledPath))
            {
                File.Move(jarPath, disabledPath);
                return true;
            }
        }
        catch
        {
            // Skip locked or missing files safely.
        }

        return false;
    }
}
