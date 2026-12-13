#!/usr/bin/env dotnet-script
#nullable enable annotations
#r "nuget: System.CommandLine, 2.0.1"
#load "native/Acquisition.csx"

using System.CommandLine;
using System.Diagnostics;
using System.Runtime.CompilerServices;

string ScriptRoot([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
string rootPath = ScriptRoot();
string? treeSitterRids = null;
RootCommand root = new("Build and verify Bbt.OpenTui");
Option<bool> restore = new("--native-restore");
Option<string> pin = new("--native-pin");
Option<string> rid = new("--rid");
Option<bool> all = new("--all-rids");
Option<bool> build = new("--build");
Option<bool> run = new("--run") { Description = "Launch the interactive sandbox menu." };
Option<bool> test = new("--test");
Option<bool> pack = new("--pack");
Option<bool> ci = new("--ci");
Option<bool> offline = new("--offline");
Option<bool> nativeCi = new("--native-ci");
foreach (Option option in new Option[] { restore, pin, rid, all, build, run, test, pack, ci, offline, nativeCi }) root.Options.Add(option);
root.SetAction(result =>
{
    try
    {
        bool b = result.GetValue(build), t = result.GetValue(test), p = result.GetValue(pack), c = result.GetValue(ci);
        bool n = result.GetValue(nativeCi), off = result.GetValue(offline);
        bool runSandbox = result.GetValue(run);
        bool needsBuild = b || t || p || c || runSandbox;
        string? version = result.GetValue(pin);
        if (result.GetValue(all) && result.GetValue(rid) != null) throw new ArgumentException("Use either --rid or --all-rids.");
        if (n && (needsBuild || version != null)) throw new ArgumentException("--native-ci is an acquisition-only gate, not full CI; run separately.");
        if (version != null && (needsBuild || result.GetValue(restore))) throw new ArgumentException("Run --native-pin separately, then review and test the ABI.");
        // Compiling and regenerating both load the checksum-pinned libclang. Restore alone does not.
        if (needsBuild || n || version != null) Stage("Pinned libclang", () => EnsurePinnedLibclang(off));
        if (version != null) Stage("Native pin", () => Acquisition.Pin(rootPath, version, result.GetValue(rid) ?? Acquisition.HostRid(), off).GetAwaiter().GetResult());
        else if (n)
        {
            Stage("Native restore", () => Acquisition.Restore(rootPath, "linux-x64", true, off).GetAwaiter().GetResult());
            Stage("Immutable native pin / source bundle verification", () => Acquisition.Pin(rootPath, Acquisition.Version, result.GetValue(rid) ?? Acquisition.HostRid(), off, verifyOnly: true).GetAwaiter().GetResult());
            Stage("Acquisition contract tests", () => Run("dotnet", "script", "--disable-isolated-load-context", "native/AcquisitionTests.csx"));
            Stage("Read-only native asset verification", () => Run("dotnet", "script", "--disable-isolated-load-context", "native/VerifyNativeAssets.csx"));
        }
        else if (needsBuild || result.GetValue(restore)) Stage("Native restore", () => Acquisition.Restore(rootPath, result.GetValue(rid) ?? Acquisition.HostRid(), result.GetValue(all) || p || c, off).GetAwaiter().GetResult());
        else throw new ArgumentException("Select --native-restore, --native-pin, --native-ci, --build, --run, --test, --pack or --ci.");
        if (p || c)
            Stage("Matched native source bundle", () => Acquisition.Pin(rootPath, Acquisition.Version, "linux-x64", off, verifyOnly: true).GetAwaiter().GetResult());
        if (needsBuild)
        {
            treeSitterRids = Environment.GetEnvironmentVariable("TreeSitterRids");
            if (string.IsNullOrEmpty(treeSitterRids)) treeSitterRids = Acquisition.HostRid();
            Stage("Pinned Tree-sitter grammars", () =>
            {
                List<string> args = ["native/tree-sitter/build.py"];
                foreach (string treeSitterRid in treeSitterRids.Split(';')) args.AddRange(["--rid", treeSitterRid]);
                if (p || c) args.Add("--rebuild");
                if (off) args.Add("--offline");
                Run("python3", args.ToArray());
            });
        }
        if (b || c) Stage("Build", () => Run("dotnet", "build", "Bbt.OpenTui.slnx", "-c", "Release"));
        string[] noBuild = b || c ? ["--no-build"] : [];
        if (t || c) Stage("Native tests", () => Run("dotnet", ["test", "Bbt.OpenTui.Tests", "-c", "Release", ..noBuild]));
        // Headless render of every demo; the interactive menu is verified by hand.
        if (t || c) Stage("Sandbox demos", () => Run("dotnet", ["run", "--project", "Bbt.OpenTui.Sandbox", "-c", "Release", ..noBuild, "--", "--check"]));
        if (t || c) Stage("Hosted tree", () => Run("dotnet", ["run", "--project", "Bbt.OpenTui.Sandbox", "-c", "Release", ..noBuild, "--", "--host-check"]));
        if (t || c) Stage("Host terminal lifecycle", () => Run("python3", "native/verify-host.py", "Bbt.OpenTui.Sandbox/bin/Release/net10.0/Bbt.OpenTui.Sandbox"));
        if (t || c) Stage("Terminal controls PTY", () => Run("python3", "native/verify-terminal-controls.py", "Bbt.OpenTui.Sandbox/bin/Release/net10.0/Bbt.OpenTui.Sandbox"));
        if (t || c) Stage("Console overlay PTY", () => Run("python3", "native/verify-console-overlay.py", "Bbt.OpenTui.Sandbox/bin/Release/net10.0/Bbt.OpenTui.Sandbox"));
        if (t || c) Stage("Image protocols PTY", () => Run("python3", "native/verify-images.py", "Bbt.OpenTui.Sandbox/bin/Release/net10.0/Bbt.OpenTui.Sandbox"));
        if (t || c) Stage("Audio stream sandbox", () => Run("python3", "native/verify-audio.py", "Bbt.OpenTui.Sandbox/bin/Release/net10.0/Bbt.OpenTui.Sandbox"));
        if (c)
        {
            Stage("Acquisition checks", () => Run("dotnet", "script", "--disable-isolated-load-context", "native/AcquisitionTests.csx"));
            Stage("Read-only native asset verification", () => Run("dotnet", "script", "--disable-isolated-load-context", "native/VerifyNativeAssets.csx"));
        }
        if (p || c)
        {
            Stage("Pack", () => Run("dotnet", "pack", "Bbt.OpenTui.slnx", "-c", "Release", "-o", ".build_output/packages"));
            if (c) Stage("Tree-sitter pack regressions", () => Run("python3", "native/tree-sitter/test-pack.py"));
            Stage("Package consumer", () => Run("dotnet", "run", "--project", "native/PackageVerifier", "--", rootPath));
        }
        if (runSandbox) Stage("Sandbox", () => RunProcess("dotnet", ["run", "--project", "Bbt.OpenTui.Sandbox", "-c", "Release", ..noBuild], interactive: true));
        return 0;
    }
    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
});
return root.Parse(Args.ToArray()).Invoke();

void Stage(string name, Action action) { Console.WriteLine($"[{name}]"); action(); }
void EnsurePinnedLibclang(bool offline)
{
    if (!offline)
    {
        Run("python3", "native/AbiGenerator/toolchain.py");
        return;
    }
    // Leave AbiGenerator/*.py unchanged: those bytes are part of the generated ABI fingerprint.
    Run("python3", "-c", "import sys; sys.path.insert(0, 'native/AbiGenerator'); from pathlib import Path; from toolchain import LIBRARY; raise SystemExit(0 if Path(LIBRARY).is_file() else 'Pinned libclang missing; --offline refuses download. Run python3 native/AbiGenerator/toolchain.py while online.')");
}
void Run(string file, params string[] args) => RunProcess(file, args, interactive: false);
void RunProcess(string file, string[] args, bool interactive)
{
    ProcessStartInfo info = new(file) { WorkingDirectory = rootPath, RedirectStandardOutput = !interactive, RedirectStandardError = !interactive };
    if (treeSitterRids is not null) info.Environment["TreeSitterRids"] = treeSitterRids;
    foreach (string arg in args) info.ArgumentList.Add(arg);
    using Process process = Process.Start(info) ?? throw new Exception($"Could not start {file}");
    Task stdout = interactive ? Task.CompletedTask : Task.Run(async () => { while (await process.StandardOutput.ReadLineAsync() is string line) Console.WriteLine(line); });
    Task stderr = interactive ? Task.CompletedTask : Task.Run(async () => { while (await process.StandardError.ReadLineAsync() is string line) Console.Error.WriteLine(line); });
    process.WaitForExit(); Task.WaitAll(stdout, stderr);
    if (process.ExitCode != 0) throw new Exception($"{file} exited with {process.ExitCode}");
}
