using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Scenario: lines "key=value"; "\n" in a value stands for a line break.
// These keys are evaluated (a missing key means the default):
//   version                 output of --version              (v1.12.460)
//   version.code            exit code of --version           (0)
//   source list             output of "source list"          ("winget  https://cdn.winget.microsoft.com/cache")
//   source list.code        exit code                        (0)
//   source reset.code / source update.code                   (0)
//   source list.wait        wait this many milliseconds      (0)
//   export.file             file copied to -o                (none -> no file)
//   export.output / export.code
//   show.<Id>.code          (1 = unknown)
//   install.<Id>.code / install.<Id>.output                  (0)
//   install.*.code          for every other Id
//   install.<Id>.machine.code / .machine.output   with "--scope machine"  (as without)
var folder = Environment.GetEnvironmentVariable("DASI_WINGET_FAKE");
if (string.IsNullOrEmpty(folder)) { Console.Error.WriteLine("DASI_WINGET_FAKE is missing"); return 99; }

var scenario = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
var file = Path.Combine(folder, "scenario.txt");
if (File.Exists(file))
    foreach (var line in File.ReadAllLines(file))
    {
        var i = line.IndexOf('=');
        if (i > 0) scenario[line[..i].Trim()] = line[(i + 1)..].Replace("\\n", "\n");
    }

try { File.AppendAllText(Path.Combine(folder, "calls.txt"), string.Join(" ", args) + Environment.NewLine); } catch { }

string Value(string k, string defaultValue) => scenario.TryGetValue(k, out var v) ? v : defaultValue;
int Code(string k, int defaultValue) => scenario.TryGetValue(k, out var v) && int.TryParse(v, out var c) ? c : defaultValue;
string? ValueAfter(string switches) { var i = Array.IndexOf(args, switches); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

var command = args.Length == 0 ? "" : args[0];
switch (command)
{
    case "--version":
        Console.WriteLine(Value("version", "v1.12.460"));
        return Code("version.code", 0);

    case "source":
        var what = "source " + (args.Length > 1 ? args[1] : "");
        System.Threading.Thread.Sleep(Code(what + ".wait", 0));
        if (what == "source list")
            Console.WriteLine(Value("source list", "Name   Argument\n-----------------------------------------\nwinget https://cdn.winget.microsoft.com/cache"));
        return Code(what + ".code", 0);

    case "export":
        var target = ValueAfter("-o");
        if (target is not null && scenario.TryGetValue("export.file", out var source)) File.Copy(source, target, true);
        Console.WriteLine(Value("export.output", ""));
        return Code("export.code", 0);

    case "show":
        return Code("show." + ValueAfter("--id") + ".code", 1);

    case "install":
        var id = ValueAfter("--id") ?? "";
        var plain = Code("install." + id + ".code", Code("install.*.code", 0));
        var plainOutput = Value("install." + id + ".output", Value("install.*.output", ""));
        if (ValueAfter("--scope") == "machine")
        {
            Console.WriteLine(Value("install." + id + ".machine.output", plainOutput));
            return Code("install." + id + ".machine.code", plain);
        }
        Console.WriteLine(plainOutput);
        return plain;
}
Console.Error.WriteLine("Unknown call: " + string.Join(" ", args));
return 98;
