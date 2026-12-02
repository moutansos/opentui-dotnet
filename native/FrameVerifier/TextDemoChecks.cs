using Bbt.OpenTui.Input;
using Bbt.OpenTui.Sandbox;
using Bbt.OpenTui.Sandbox.Demos;
using Bbt.OpenTui.Tests.Harness;

internal static class TextDemoChecks
{
    internal static Task StyledText() => Check(new StyledTextDemo(), static (demo, tree) => demo.Build(tree),
        new Dictionary<int, string>
        {
            [1] = " There's a house, with a window, and a corvette and everything is blue. 界 e\u0301 👩‍💻",
            [3] = " ERROR: Connection failed", [4] = " SUCCESS: Data loaded", [5] = "  NOTICE  System update available",
            [7] = " System Stats: Update 7", [8] = " CPU Load: 91% | Connection: RECONNECTING",
            [9] = " Progress: ███████░░░░░", [11] = " OpenTUI | Space: update | T: truncate lyrics | Esc/Q: back",
            [12] = " Docs: https://opentui.com/docs.",
        }, async driver =>
        {
            var frame = await driver.CaptureAsync();
            Assert.AreEqual(Color.Rgb(80, 150, 255), frame[11, 1].Foreground);
            Assert.AreEqual(TextAttributes.Underline, frame[11, 1].Attributes);
            Assert.AreEqual("https://opentui.com", driver.Host.Context.GetLinkAt(new(1, 11)));
            Assert.AreEqual("https://opentui.com/docs", driver.Host.Context.GetLinkAt(new(7, 12)));
            await driver.InputAsync(new KeyEventArgs("space"));
            await driver.RunUntilIdleAsync();
            Assert.AreEqual("System Stats: Update 8", (await driver.CaptureAsync()).GetText(1, 7, 22));
            await driver.ResizeAsync(36, 24);
            await driver.RunUntilIdleAsync();
            await driver.InputAsync(new KeyEventArgs("t"));
            await driver.RunUntilIdleAsync();
            StringAssert.Contains((await driver.CaptureAsync()).GetText(1, 1, 34), "...");
        });

    internal static Task TextNodes() => Check(new TextNodesDemo(), static (demo, tree) => demo.Build(tree),
        new Dictionary<int, string>
        {
            [1] = " Nested composition: one Yoga leaf, one native text flow",
            [3] = " This demonstrates nested highlighting within the same text flow, not adjacent",
            [4] = " layout boxes. Unicode boundaries: 界 e\u0301 👩‍💻. Counter: 1 — changed without",
            [5] = " rebuilding the inline tree", [7] = " function calculateTotal(items) {",
            // Unlike 0.5.11, owned ABI 2 text has a fixed two-cell tab, not the former demo's four.
            [8] = " → return items.Sum(item => item.Price);", [9] = " }",
            [11] = " Space: update | C: ancestor color | W: wrap | Esc/Q: back",
        }, async driver =>
        {
            var frame = await driver.CaptureAsync();
            Assert.AreEqual(Color.Rgb(255, 220, 80), frame[1, 8].Foreground);
            Assert.AreEqual(Color.Rgb(20, 30, 40), frame[2, 8].Background);
            Assert.AreEqual(TextAttributes.Bold | TextAttributes.Underline, frame[26, 3].Attributes);
            await driver.InputAsync(new KeyEventArgs("space"));
            await driver.RunUntilIdleAsync();
            StringAssert.Contains((await driver.CaptureAsync()).ToPlainText(), "Counter: 2");
            await driver.InputAsync(new KeyEventArgs("c"));
            await driver.RunUntilIdleAsync();
            Assert.AreEqual(Color.Rgb(100, 220, 150), (await driver.CaptureAsync())[1, 3].Foreground);
        });

    private static async Task Check<T>(T demo, Action<T, TreeSession> build, IReadOnlyDictionary<int, string> expected,
        Func<HostedRuntimeDriver, Task> interact) where T : IDemo
    {
        // Exercise both actual sandbox entry points via the same builder at the same geometry.
        using var sandbox = DemoHost.CreateHeadless(80, 24, 1);
        demo.Run(sandbox);
        FrameSnapshot direct = new(sandbox.Capture());

        await using HostedRuntimeDriver driver = new(80, 24);
        TreeSession tree = new(driver.Host.Context, interactive: false);
        driver.Host.Root.Add(tree.Screen);
        driver.Host.KeyDown += (_, key) => tree.Deliver(key);
        build(demo, tree);
        await driver.StartAsync();
        var hosted = await driver.CaptureAsync();
        Assert.AreEqual(0, direct.Diff(hosted).Count, string.Join("\n", direct.Diff(hosted)));
        for (int i = 0; i < hosted.Height; i++)
            Assert.AreEqual(expected.GetValueOrDefault(i, ""), hosted.GetText(0, i, hosted.Width).TrimEnd(' '), $"row {i}");
        await interact(driver);
    }
}
