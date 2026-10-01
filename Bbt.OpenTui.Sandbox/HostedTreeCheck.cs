using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox;

internal static class HostedTreeCheck
{
    internal static async Task<int> RunAsync(bool terminal, bool failHandler)
    {
        await using CliRenderer host = terminal ? CliRenderer.CreateTerminal() : new(40, 5);
        TextRenderable text = new(host.Context) { Content = "Hosted persistent tree" };
        host.Root.Add(text);
        TaskCompletionSource updated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.FrameRendered += (_, frame) =>
        {
            if (frame.Status == Rendering.FrameStatus.Rendered &&
                host.CaptureFrame().ToPlainText().Contains("Background dispatch completed")) updated.TrySetResult();
        };
        if (failHandler) host.Resized += (_, _) => throw new InvalidOperationException("host-check handler failure");
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(2));
        Task run = host.RunAsync(cancellation.Token);
        if (!failHandler)
        {
            await host.InvokeAsync(() => text.Content = "Background dispatch completed");
            await updated.Task.WaitAsync(TimeSpan.FromSeconds(1));
            await host.InvokeAsync(() =>
            {
                if (!host.CaptureFrame().ToPlainText().Contains("Background dispatch completed"))
                    throw new InvalidOperationException("Hosted tree update did not paint.");
            });
            // Allow the PTY check to observe raw mode while the host owns the terminal.
            if (!terminal) host.Stop();
        }
        try { await run; }
        catch (InvalidOperationException error) when (failHandler && error.Message == "host-check handler failure")
        {
            return 0;
        }
        if (failHandler) throw new InvalidOperationException("Expected handler failure.");
        return 0;
    }
}
