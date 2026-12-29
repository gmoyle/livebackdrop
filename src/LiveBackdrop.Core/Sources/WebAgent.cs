using System.Reflection;

namespace LiveBackdrop.Core.Sources;

/// <summary>
/// The name LiveBackdrop gives when it opens a web page or a stream. Some websites turn away a program
/// that doesn't say what it is. It is the app's own name and version, never a browser's.
/// </summary>
public static class WebAgent
{
    public static string Name { get; } = "LiveBackdrop/" + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0");
}
