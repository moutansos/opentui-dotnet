using Bbt.OpenTui.Input;

internal static class TerminalParserStartupCheck
{
    internal static async Task RunAsync(TerminalInputParserMode mode)
    {
        await using CliRenderer host = CliRenderer.CreateTerminal(options: new() { Input = new() { ParserMode = mode } });
        TextRenderable text = new(host.Context) { Content = "INITIAL SCREEN" };
        host.Root.Add(text);
        List<string> received = [];
        host.KeyDown += (_, key) =>
        {
            received.Add(key.Text ?? key.Key);
            if (key.Key == "p") text.Content = "CHUNK PARKED";
            if (key.Key == "x") text.Content = "FRESH-TYPING";
            if (key.Key == "q")
            {
                if (!received.SequenceEqual(new[] { "p", "x", "f3", "A", "q" }) ||
                    !host.Capabilities.FocusTracking || host.NegotiatedKittyKeyboard == KittyKeyboardFlags.None)
                    throw new InvalidOperationException($"Unexpected startup input: {string.Join(',', received)}");
                host.Stop();
            }
        };
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        await host.RunAsync(limit.Token);
        limit.Token.ThrowIfCancellationRequested();
        if (host.DrainInputParserDifferences().Differences.Count != 0)
            throw new InvalidOperationException("Unexpected shadow difference on the PTY startup corpus.");
        Console.WriteLine("PARSER STARTUP RESTORED");
    }
}
