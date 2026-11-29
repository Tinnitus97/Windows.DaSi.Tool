using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DaSiTesting;

/// <summary>Shared helpers of both test projects.</summary>
internal static class Fakes
{
    /// <summary>The repository folder (where WindowsDaSiTool.csproj lives).</summary>
    public static string Repository()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "WindowsDaSiTool.csproj"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("Repository not found.");
    }

    /// <summary>The built winget fake (tests/WingetFake) - null if it is not built.</summary>
    public static string? WingetFake()
    {
        var baseFolder = Path.Combine(Repository(), "tests", "WingetFake", "bin");
        foreach (var config in new[] { "Release", "Debug" })
            foreach (var name in new[] { "winget.exe", "winget" })
            {
                var p = Path.Combine(baseFolder, config, "net10.0-windows", name);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    /// <summary>
    /// Sets up a scenario for the fake: a new folder, scenario.txt, an
    /// environment variable for the started processes.
    /// </summary>
    public static string WingetScenario(string root, IDictionary<string, string> values)
    {
        var folder = Path.Combine(root, "winget-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        WriteScenario(folder, values);
        Environment.SetEnvironmentVariable("DASI_WINGET_FAKE", folder);
        return folder;
    }

    public static void WriteScenario(string folder, IDictionary<string, string> values)
        => File.WriteAllLines(Path.Combine(folder, "scenario.txt"),
                              values.Select(kv => kv.Key + "=" + kv.Value.Replace("\n", "\\n")));

    /// <summary>What the fake has been asked so far - one line per call.</summary>
    public static List<string> Calls(string folder)
    {
        var p = Path.Combine(folder, "calls.txt");
        return File.Exists(p) ? File.ReadAllLines(p).ToList() : new List<string>();
    }
}
