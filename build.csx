#!/usr/bin/env dotnet-script
#r "nuget: System.CommandLine, 2.0.1"
#load "native/Acquisition.csx"

using System.CommandLine;
using System.Diagnostics;
using System.Runtime.CompilerServices;

string ScriptRoot([CallerFilePath] string file = "") => Path.GetDirectoryName(file);
var rootPath = ScriptRoot();
var root = new RootCommand("Build and verify Bbt.OpenTui");
var restore = new Option<bool>("--native-restore");
var pin = new Option<string>("--native-pin");
var rid = new Option<string>("--rid");
var all = new Option<bool>("--all-rids");
var build = new Option<bool>("--build");
var test = new Option<bool>("--test");
var pack = new Option<bool>("--pack");
var ci = new Option<bool>("--ci");
foreach (var option in new Option[] { restore, pin, rid, all, build, test, pack, ci }) root.Options.Add(option);
root.SetAction(result =>
{
    try
    {
        bool b = result.GetValue(build), t = result.GetValue(test), p = result.GetValue(pack), c = result.GetValue(ci);
        var version = result.GetValue(pin);
        if (result.GetValue(all) && result.GetValue(rid) != null) throw new ArgumentException("Use either --rid or --all-rids.");
        if (version != null && (b || t || p || c || result.GetValue(restore))) throw new ArgumentException("Run --native-pin separately, then review and test the ABI.");
        if (version != null) Stage("Native pin", () => Acquisition.Pin(rootPath, version, result.GetValue(rid) ?? Acquisition.HostRid()).GetAwaiter().GetResult());
        else if (b || t || p || c || result.GetValue(restore)) Stage("Native restore", () => Acquisition.Restore(rootPath, result.GetValue(rid) ?? Acquisition.HostRid(), result.GetValue(all) || p || c).GetAwaiter().GetResult());
        else throw new ArgumentException("Select --native-restore, --native-pin, --build, --test, --pack or --ci.");
        if (b || c) Stage("Build", () => Run("dotnet", "build", "Bbt.OpenTui.slnx", "-c", "Release"));
        if (t || c) Stage("Native tests", () => Run("dotnet", "test", "Bbt.OpenTui.Tests", "-c", "Release"));
        // Headless render of every demo; the interactive menu is verified by hand.
        if (t || c) Stage("Sandbox demos", () => Run("dotnet", "run", "--project", "Bbt.OpenTui.Sandbox", "-c", "Release", "--", "--check"));
        if (c) Stage("Acquisition checks", () => Run("dotnet", "script", "native/AcquisitionTests.csx"));
        if (p || c)
        {
            Stage("Pack", () => Run("dotnet", "pack", "Bbt.OpenTui", "-c", "Release", "-o", ".build_output/packages"));
            Stage("Package consumer", () => Run("dotnet", "run", "--project", "native/PackageVerifier", "--", rootPath));
        }
        return 0;
    }
    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
});
return root.Parse(Args.ToArray()).Invoke();

void Stage(string name, Action action) { Console.WriteLine($"[{name}]"); action(); }
void Run(string file, params string[] args)
{
    var info = new ProcessStartInfo(file) { WorkingDirectory = rootPath, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in args) info.ArgumentList.Add(arg);
    using var process = Process.Start(info) ?? throw new Exception($"Could not start {file}");
    var stdout = Task.Run(async () => { while (await process.StandardOutput.ReadLineAsync() is string line) Console.WriteLine(line); });
    var stderr = Task.Run(async () => { while (await process.StandardError.ReadLineAsync() is string line) Console.Error.WriteLine(line); });
    process.WaitForExit(); Task.WaitAll(stdout, stderr);
    if (process.ExitCode != 0) throw new Exception($"{file} exited with {process.ExitCode}");
}
