namespace tinypod.Services;

/// <summary>Finds the helper programs that are installed on this machine.</summary>
public static class InstalledProgram
{
    /// <summary>
    /// The full path of the program, or null when it is not on the PATH.
    /// </summary>
    public static string? Find(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var paths = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.BAT;.CMD").Split(';')
            : new[] { string.Empty };

        foreach (var directory in paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                string candidate;

                try
                {
                    candidate = Path.Combine(directory.Trim(), name + extension);
                }
                catch (ArgumentException)
                {
                    continue;
                }

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
