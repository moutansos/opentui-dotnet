using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Ssh;

namespace Bbt.OpenTui.Sandbox;

internal static class SshExample
{
    internal static async Task<int> RunAsync(string hostKey, string authorizedKeys)
    {
        await using var server = SshApplicationServer.Listen(new()
        {
            HostKeyPem = File.ReadAllText(hostKey),
            AuthorizedKeys = File.ReadLines(authorizedKeys),
            IdleTimeout = TimeSpan.FromMinutes(10),
        }, session =>
        {
            var renderer = session.Renderer;
            int presses = 0;
            TextRenderable text = new(renderer.Context);
            renderer.Root.Add(text);
            void Update() => text.Content = $"OpenTUI over SSH ({renderer.Width}x{renderer.Height})\nKeystrokes: {presses}\nPress q to exit.";
            renderer.Resized += (_, _) => Update();
            renderer.KeyDown += (_, key) =>
            {
                if (key.Key == "q" || (key.Key == "c" && key.Modifiers == KeyModifiers.Control)) session.End();
                else { presses++; Update(); }
            };
            Update();
        });

        Console.WriteLine($"SSH listening on {server.LocalEndPoint}; {server.HostKeyFingerprint}");
        Console.WriteLine($"known_hosts: [{server.LocalEndPoint.Address}]:{server.LocalEndPoint.Port} {server.HostPublicKey}");
        using CancellationTokenSource stop = new();
        ConsoleCancelEventHandler interrupt = (_, args) => { args.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += interrupt;
        try { await server.Completion.WaitAsync(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { Console.CancelKeyPress -= interrupt; }
        return 0;
    }
}
