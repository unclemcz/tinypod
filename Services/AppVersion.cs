using System;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace tinypod.Services;

/// <summary>
/// The version of the app, for the About section of the settings page.
/// </summary>
public static class AppVersion
{
    /// <summary>
    /// The version the project file gives, or the date of today (20261115) when
    /// there is none.
    /// </summary>
    /// <remarks>
    /// The value is put into the assembly by the project file: the Version of
    /// the project, taken while the project is being evaluated — before the SDK
    /// fills its own default in — and written as the metadata attribute
    /// <c>AppVersion</c>. The informational version is not used: a build of a
    /// git checkout appends the commit to it, and it carries the 1.0.0 of the
    /// SDK when the project names no version at all.
    /// </remarks>
    public static string Text { get; } = Resolve();

    private static string Resolve()
    {
        var version = typeof(AppVersion).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "AppVersion")?
            .Value?
            .Trim();

        if (!string.IsNullOrEmpty(version))
        {
            return version;
        }

        // No version in the project file: the date of the build says as much as
        // there is to say about which one this is.
        return DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    }
}
