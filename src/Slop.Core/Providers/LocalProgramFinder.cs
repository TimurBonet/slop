using Microsoft.Win32;

namespace Slop.Core.Providers;

/// <summary>Looks for programs similar to Ollama in the Windows list of installed programs.</summary>
internal static class LocalProgramFinder
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static bool IsInstalled(string programName)
    {
        var roots = new[]
        {
            (RegistryHive.CurrentUser, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
        };
        return roots.SelectMany(root => InstalledNames(root.Item1, root.Item2)).Any(name => IsSameProgram(name, programName));
    }

    /// <summary>The name is followed by the version: "Jan 0.6.8". "January" is another program.</summary>
    internal static bool IsSameProgram(string installedName, string programName) =>
        installedName.StartsWith(programName, StringComparison.OrdinalIgnoreCase)
        && (installedName.Length == programName.Length || !char.IsLetter(installedName[programName.Length]));

    private static List<string> InstalledNames(RegistryHive hive, RegistryView view)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var programs = root.OpenSubKey(UninstallKey);
        var names = new List<string>();
        foreach (var name in programs?.GetSubKeyNames() ?? [])
        {
            using var program = programs?.OpenSubKey(name);
            names.Add(program?.GetValue("DisplayName") as string ?? "");
        }

        return names;
    }
}
