using System.Runtime.InteropServices;

internal static class TerminalLifecycleCheck
{
    internal static async Task RunAsync(string mode)
    {
        await using CliRenderer host = CliRenderer.CreateTerminal(alternateScreen: mode != "main", options: new()
        {
            ExitOnCtrlC = true,
            ExitOnSignals = true,
        });
        TextRenderable text = new(host.Context) { Content = "LEASE ACTIVE" };
        host.Root.Add(text);
        TaskCompletionSource suspend = new(TaskCreationOptions.RunContinuationsAsynchronously);
        host.KeyDown += (_, key) =>
        {
            if (key.Key == "s") suspend.TrySetResult();
            if (key.Key == "w") text.Content = "NEW FRAME AFTER PIPE CLOSED";
            if (key.Key == "c") throw new InvalidOperationException("Opt-in Ctrl+C was dispatched.");
        };
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(12));
        Task run = host.RunAsync(limit.Token);
        if (mode is "alternate" or "main")
        {
            TaskCompletionSource resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            // Linux SIGUSR1, used only to resume the suspended verifier when stdin belongs to the shell.
            using PosixSignalRegistration signal = PosixSignalRegistration.Create((PosixSignal)10, context =>
            {
                context.Cancel = true;
                resume.TrySetResult();
            });
            await suspend.Task.WaitAsync(limit.Token);
            await host.SuspendAsync(limit.Token);
            await host.SuspendAsync(limit.Token); // Idempotence must not emit a second restoration.
            await using (CliRenderer other = CliRenderer.CreateTerminal())
            {
                try { await other.RunAsync(limit.Token); throw new Exception("Competing host reached the terminal."); }
                catch (InvalidOperationException error) when (error.Message == "A terminal input reader is already running.") { }
            }
            Console.WriteLine("SUSPEND FENCE");
            await resume.Task.WaitAsync(limit.Token);
            await host.ResumeAsync(limit.Token);
            await host.ResumeAsync(limit.Token);
            await host.InvokeAsync(() => text.Content = "resumed phase");
        }
        await run;
        limit.Token.ThrowIfCancellationRequested();
        if (mode is not ("hangup" or "pipe")) Console.WriteLine("CLOSE FENCE");
    }
}
