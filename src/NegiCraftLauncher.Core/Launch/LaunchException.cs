using System;

namespace NegiCraftLauncher.Core.Launch;

/// <summary>An error the user can act on, as opposed to an unexpected internal failure.</summary>
public class LaunchException : Exception
{
    public LaunchException(string message) : base(message)
    {
    }

    public LaunchException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>启动时找不到满足版本要求的 Java 运行时，界面层可据此引导一键下载。</summary>
public sealed class MissingJavaException : LaunchException
{
    public int RequiredJavaMajor { get; }
    public string? Component { get; }

    public MissingJavaException(int requiredJavaMajor, string? component, string message) : base(message)
    {
        RequiredJavaMajor = requiredJavaMajor;
        Component = component;
    }
}
