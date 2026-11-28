using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class SliderRenderableTests
{
    private static SliderRenderable Attach(HostedRuntimeDriver driver, SliderOrientation orientation = SliderOrientation.Horizontal,
        int length = 20, int thickness = 1)
    {
        SliderRenderable slider = new(driver.Host.Context, orientation, "slider")
        {
            Layout = orientation == SliderOrientation.Horizontal
                ? new() { Width = length, Height = thickness, FlexShrink = 0 }
                : new() { Width = thickness, Height = length, FlexShrink = 0 }
        };
        driver.Host.Root.Add(slider);
        return slider;
    }

    private static Task Mouse(HostedRuntimeDriver driver, MouseEventKind kind, int x, int y = 0, MouseButton button = MouseButton.Left)
        => driver.InputAsync(new MouseEventArgs(kind, x, y, button));

    private static async Task<FrameSnapshot> Settle(HostedRuntimeDriver driver)
    {
        await driver.RunUntilIdleAsync();
        return await driver.CaptureAsync();
    }

    [TestMethod]
    public void DefaultsValidationAndLeafOwnership()
    {
        using RenderContext context = new();
        SliderRenderable slider = new(context);
        Assert.IsTrue(slider.Focusable);
        Assert.AreEqual(SliderOrientation.Horizontal, slider.Orientation);
        Assert.AreEqual(0d, slider.Min);
        Assert.AreEqual(100d, slider.Max);
        Assert.AreEqual(0d, slider.Value);
        Assert.AreEqual(1d, slider.Step);
        Assert.AreEqual(10d, slider.ViewportSize);
        Assert.AreEqual(Color.Rgb(0x25, 0x25, 0x27), slider.BackgroundColor);
        Assert.AreEqual(Color.Rgb(0x9a, 0x9e, 0xa3), slider.ForegroundColor);
        CollectionAssert.AreEqual(SliderRenderable.DefaultKeyBindings.ToArray(), slider.KeyMap.Bindings.ToArray());
        Assert.ThrowsExactly<InvalidOperationException>(() => slider.Add(new Renderable(context)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SliderRenderable(context, (SliderOrientation)99));
        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.Value = invalid);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.Min = invalid);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.Max = invalid);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.Step = invalid);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.ViewportSize = invalid);
        }
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.Min = 101);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.Max = -1);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.SetRange(-double.MaxValue, double.MaxValue));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.Step = 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.Step = -1);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.ViewportSize = 0);
        Assert.AreEqual(0d, slider.Min);
        Assert.AreEqual(100d, slider.Max);
        Assert.AreEqual(1d, slider.Step);
        slider.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => slider.Value = 1);
        Assert.ThrowsExactly<ObjectDisposedException>(() => slider.Increase());
    }

    [TestMethod]
    public void ValuesSnapRelativeToMinWithHigherTiesAndAssignableEndpoints()
    {
        using RenderContext context = new();
        SliderRenderable slider = new(context);
        slider.SetRange(-5, 5);
        slider.Step = 2;
        List<SliderValueChangedEventArgs> changes = [];
        int completed = 0;
        slider.ValueChanged += (sender, change) =>
        {
            Assert.AreSame(slider, sender);
            Assert.AreEqual(change.Value, slider.Value);
            Assert.IsTrue(context.IsDirty);
            changes.Add(change);
        };
        slider.DragCompleted += (_, _) => completed++;
        slider.Value = -100;
        slider.Value = -4; // Midpoint of -5/-3, ties towards Max, not away from numeric zero.
        slider.Value = -3.9; // Same snapped value.
        slider.Value = 100;
        slider.Value = 5;
        slider.Decrease();
        slider.Increase();
        CollectionAssert.AreEqual(new[] { -5d, -3d, 5d, 3d, 5d }, changes.Select(change => change.Value).ToArray());
        Assert.IsTrue(changes.All(change => change.Reason == SliderChangeReason.Programmatic));
        Assert.AreEqual(0, completed);

        slider.SetRange(0, 10);
        slider.Step = 3;
        slider.Value = 10; // Off-grid endpoint.
        slider.Decrease();
        Assert.AreEqual(9d, slider.Value);
        slider.Increase();
        Assert.AreEqual(10d, slider.Value);
        slider.Step = .1;
        slider.Value = .15;
        Assert.AreEqual(.2, slider.Value, 1e-12, "Decimal half steps round upwards despite division noise");
        slider.Value = .3;
        slider.Decrease();
        Assert.AreEqual(.2, slider.Value, 1e-12);
        slider.Max = 3 * .1;
        slider.Value = slider.Max;
        slider.Decrease();
        Assert.AreEqual(.2, slider.Value, 1e-12, "An on-grid floating endpoint must not swallow Decrease");
        slider.Max = 10;
        slider.Step = double.Epsilon;
        slider.Value = 5;
        slider.Decrease();
        Assert.AreEqual(5d, slider.Value, "An unrepresentably small step cannot send Decrease to Max");
    }

    [TestMethod]
    public void RuntimeRangeAndStepUpdatesResnapOnceAndAllowCollapsedRanges()
    {
        using RenderContext context = new();
        SliderRenderable slider = new(context) { Value = 50 };
        List<SliderValueChangedEventArgs> changes = [];
        slider.ValueChanged += (_, change) => changes.Add(change);
        slider.Max = 40;
        slider.SetRange(100, 120); // Atomic replacement need not pass through an inverted range.
        slider.Value = 111;
        slider.Step = 4;
        slider.Min = 102; // Moves the step origin; 112 becomes 114 on a tie.
        slider.SetRange(7, 7);
        slider.Increase();
        slider.Decrease();
        slider.Value = 99;
        slider.SetRange(7, 7);
        CollectionAssert.AreEqual(new[] { 40d, 100d, 111d, 112d, 114d, 7d }, changes.Select(change => change.Value).ToArray());
        CollectionAssert.AreEqual(new[] { SliderChangeReason.Range, SliderChangeReason.Range, SliderChangeReason.Programmatic,
            SliderChangeReason.Step, SliderChangeReason.Range, SliderChangeReason.Range }, changes.Select(change => change.Reason).ToArray());
        slider.SetRange(0, 100);
        Assert.AreEqual(8d, slider.Value);
    }

    [TestMethod]
    public void IntegralIndicesAroundTwoToThe52RemainExactAndCanMoveInEitherDirection()
    {
        using RenderContext context = new();
        SliderRenderable slider = new(context);
        slider.SetRange(0, 1e16);
        foreach (double value in new[] { 4503599627370495d, 4503599627370496d, 4503599627370497d, 4503599627370498d, 9007199254740991d })
        {
            slider.Value = value;
            Assert.AreEqual(value, slider.Value);
            slider.Decrease();
            Assert.AreEqual(value - 1, slider.Value);
            slider.Increase();
            Assert.AreEqual(value, slider.Value);
        }
    }

    [TestMethod]
    public void ReentrantNotificationsKeepSnapshotsAndDisposalStopsLaterListeners()
    {
        using RenderContext context = new();
        SliderRenderable slider = new(context);
        List<string> events = [];
        slider.ValueChanged += (_, change) =>
        {
            if (change.Value == 1) slider.Value = 2;
            events.Add($"first:{change.PreviousValue}->{change.Value}");
        };
        slider.ValueChanged += (_, change) => events.Add($"second:{change.PreviousValue}->{change.Value}");
        slider.Value = 1;
        CollectionAssert.AreEqual(new[] { "first:1->2", "second:1->2", "first:0->1", "second:0->1" }, events);
        slider.ValueChanged += (_, _) => slider.Dispose();
        slider.ValueChanged += (_, _) => Assert.Fail("Disposed sender must stop event delivery");
        slider.Value = 3;
    }

    [TestMethod]
    [DataRow(SliderOrientation.Horizontal)]
    [DataRow(SliderOrientation.Vertical)]
    public async Task FocusedRawKeysUseStepsPagesEndpointsAliasesAndExactModifiers(SliderOrientation orientation)
    {
        await using HostedRuntimeDriver driver = new(30, 20);
        SliderRenderable slider = Attach(driver, orientation);
        slider.SetRange(-10, 95);
        slider.Step = 3;
        slider.Value = -10;
        List<SliderChangeReason> reasons = [];
        slider.ValueChanged += (_, change) => reasons.Add(change.Reason);
        await driver.StartAsync();
        await driver.InputAsync("\x1b[C"); // Unfocused.
        Assert.AreEqual(-10d, await driver.ReadAsync(() => slider.Value));
        await driver.DispatchAsync(slider.Focus);
        await driver.InputAsync("\x1b[C\x1b[B"); // Right, Down both increase.
        await driver.InputAsync(new KeyEventArgs("kpright", kind: KeyEventKind.Repeat));
        await driver.InputAsync(new KeyEventArgs("right", kind: KeyEventKind.Release));
        await driver.InputAsync(new KeyEventArgs("right", KeyModifiers.Control));
        Assert.AreEqual(-1d, await driver.ReadAsync(() => slider.Value));
        await driver.InputAsync(new KeyEventArgs("down", KeyModifiers.Shift));
        Assert.AreEqual(29d, await driver.ReadAsync(() => slider.Value));
        await driver.InputAsync("\x1b[5~\x1b[D\x1b[A"); // PageUp, Left, Up.
        Assert.AreEqual(-7d, await driver.ReadAsync(() => slider.Value));
        await driver.InputAsync(new KeyEventArgs("kpend"));
        Assert.AreEqual(95d, await driver.ReadAsync(() => slider.Value));
        await driver.InputAsync(new KeyEventArgs("kphome"));
        await driver.InputAsync("\x1b[6~");
        Assert.AreEqual(20d, await driver.ReadAsync(() => slider.Value));
        Assert.IsTrue(reasons.All(reason => reason == SliderChangeReason.Keyboard));
    }

    [TestMethod]
    public async Task KeyInterceptionOverridesAndOwnedAliasCopiesUseTheSharedPipeline()
    {
        await using HostedRuntimeDriver driver = new();
        SliderRenderable slider = Attach(driver);
        List<KeyBinding<SliderAction>> bindings = [new("left", SliderAction.Increase), new("space", SliderAction.Maximum)];
        Dictionary<string, string> aliases = new() { ["l"] = "right" };
        slider.KeyBindings = bindings;
        slider.KeyAliasMap = aliases;
        bindings.Clear();
        aliases.Clear();
        driver.Host.KeyDown += (_, key) => { if (key.Key == "space") key.PreventDefault(); if (key.Key == "up") key.StopPropagation(); };
        slider.KeyDown += (_, key) => { if (key.Key == "down") key.PreventDefault(); };
        await driver.StartAsync();
        await driver.DispatchAsync(slider.Focus);
        await driver.InputAsync(" l\x1b[D\x1b[B\x1b[A");
        Assert.AreEqual(2d, await driver.ReadAsync(() => slider.Value));
        await driver.DispatchAsync(() => slider.KeyBindings = []);
        await driver.InputAsync("\x1b[Dl");
        Assert.AreEqual(2d, await driver.ReadAsync(() => slider.Value));
        await driver.DispatchAsync(slider.Blur);
        await driver.InputAsync("l");
        Assert.AreEqual(2d, await driver.ReadAsync(() => slider.Value));
    }

    [TestMethod]
    public async Task TrackClicksReachBothEndpointsAndCompleteOnceWithoutDuplicateChanges()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 4);
        SliderRenderable slider = Attach(driver, length: 11);
        slider.Step = 3;
        List<SliderValueChangedEventArgs> changes = [];
        List<SliderDragCompletedEventArgs> completed = [];
        slider.ValueChanged += (_, change) => changes.Add(change);
        slider.DragCompleted += (_, change) => completed.Add(change);
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 10);
        Assert.AreSame(slider, await driver.ReadAsync(() => driver.Host.Context.Captured));
        Assert.IsTrue(await driver.ReadAsync(() => slider.Focused));
        Assert.AreEqual(100d, await driver.ReadAsync(() => slider.Value));
        await Mouse(driver, MouseEventKind.Up, 10);
        await Settle(driver);
        await Mouse(driver, MouseEventKind.Down, 0);
        await Mouse(driver, MouseEventKind.Up, 0);
        await Settle(driver);
        await driver.InputAsync("\x1b[<0;6;1M\x1b[<0;6;1m"); // Raw SGR click/release at column 5.
        Assert.AreEqual(51d, await driver.ReadAsync(() => slider.Value));
        Assert.AreEqual(3, changes.Count);
        Assert.IsTrue(changes.All(change => change.Reason == SliderChangeReason.Pointer));
        CollectionAssert.AreEqual(new[] { 100d, 0d, 51d }, completed.Select(change => change.Value).ToArray());
        CollectionAssert.AreEqual(new[] { 0d, 100d, 0d }, completed.Select(change => change.InitialValue).ToArray());
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
        await Settle(driver);
        await Mouse(driver, MouseEventKind.Down, 5); // Thumb click without motion.
        await Mouse(driver, MouseEventKind.Up, 5);
        Assert.AreEqual(3, changes.Count);
        Assert.AreEqual(4, completed.Count);
    }

    [TestMethod]
    [DataRow(SliderOrientation.Horizontal)]
    [DataRow(SliderOrientation.Vertical)]
    public async Task ThumbGrabOffsetAndOutsideDragReleaseUseSharedCapture(SliderOrientation orientation)
    {
        await using HostedRuntimeDriver driver = new(width: 25, height: 25);
        SliderRenderable slider = Attach(driver, orientation);
        slider.ViewportSize = 100;
        slider.Value = 50;
        slider.Layout = slider.Layout with { Position = PositionType.Absolute, Inset = new() { Left = 5, Top = 5 } };
        List<string> events = [];
        slider.ValueChanged += (_, change) => events.Add($"value:{change.Value}");
        slider.DragCompleted += (_, change) => events.Add($"done:{change.InitialValue}->{change.Value}");
        await driver.StartAsync();
        Task Send(MouseEventKind kind, int coordinate) => orientation == SliderOrientation.Horizontal
            ? Mouse(driver, kind, coordinate + 5, 5) : Mouse(driver, kind, 5, coordinate + 5);
        await Send(MouseEventKind.Down, 12); // Thumb spans cells 5..14; grab well away from its start.
        await Settle(driver);
        await Send(MouseEventKind.Drag, 13);
        Assert.AreEqual(60d, await driver.ReadAsync(() => slider.Value));
        await Settle(driver);
        await Send(MouseEventKind.Drag, 40); // First outside movement stays captured.
        Assert.AreEqual(100d, await driver.ReadAsync(() => slider.Value));
        await Send(MouseEventKind.Up, -5); // Release position is applied even without a preceding drag report.
        Assert.AreEqual(0d, await driver.ReadAsync(() => slider.Value));
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
        CollectionAssert.AreEqual(new[] { "value:60", "value:100", "value:0", "done:50->0" }, events);
        Assert.IsTrue((await driver.StateAsync()).PendingTimers <= 1);
        await Settle(driver);
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    [DataRow("hide")]
    [DataRow("detach")]
    [DataRow("dispose")]
    [DataRow("unfocusable")]
    public async Task AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures(string operation)
    {
        await using HostedRuntimeDriver driver = new(30, 5);
        Renderable parent = new(driver.Host.Context);
        driver.Host.Root.Add(parent);
        SliderRenderable slider = new(driver.Host.Context) { Layout = new() { Width = 20, Height = 1 } };
        parent.Add(slider);
        int completed = 0;
        slider.DragCompleted += (_, _) => completed++;
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 0);
        await driver.DispatchAsync(() =>
        {
            if (operation == "hide") parent.Visible = false;
            else if (operation == "detach") driver.Host.Root.Remove(parent);
            else if (operation == "unfocusable") slider.Focusable = false;
            else parent.Dispose();
            Assert.IsNull(driver.Host.Context.Captured);
            if (operation == "hide") parent.Visible = true;
            if (operation == "detach") driver.Host.Root.Add(parent);
            if (operation == "unfocusable") slider.Focusable = true;
        });
        await Settle(driver);
        await Mouse(driver, MouseEventKind.Drag, 15);
        await Mouse(driver, MouseEventKind.Up, 15);
        Assert.AreEqual(0, completed);
        if (operation == "dispose") return;
        Assert.AreEqual(0d, await driver.ReadAsync(() => slider.Value));
        await Settle(driver);
        await Mouse(driver, MouseEventKind.Down, 15);
        await Mouse(driver, MouseEventKind.Up, 15);
        Assert.AreEqual(1, completed, "Reattachment re-arms a new gesture, not the cancelled one");
    }

    [TestMethod]
    public async Task PointerAndFocusCallbacksCannotRestoreCancelledCaptureOrNotifyAfterDisposal()
    {
        await using HostedRuntimeDriver driver = new();
        SliderRenderable slider = Attach(driver);
        EventHandler<PointerEventArgs> prevent = (_, pointer) => pointer.PreventDefault();
        slider.PointerDown += prevent;
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 10);
        Assert.AreEqual(0d, await driver.ReadAsync(() => slider.Value));
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
        await driver.DispatchAsync(() =>
        {
            slider.PointerDown -= prevent;
            slider.GotFocus += (_, _) => slider.Visible = false;
        });
        await Mouse(driver, MouseEventKind.Down, 10);
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
        Assert.AreEqual(0d, await driver.ReadAsync(() => slider.Value));
        await driver.DispatchAsync(() =>
        {
            slider.Visible = true;
            slider.Focusable = false; // Replace below with another slider; old focus handler stays local.
        });
        SliderRenderable? replacement = null;
        await driver.DispatchAsync(() =>
        {
            slider.Dispose();
            replacement = Attach(driver);
            replacement.ValueChanged += (_, _) => replacement.Dispose();
            replacement.ValueChanged += (_, _) => Assert.Fail("No callbacks after disposal");
            replacement.DragCompleted += (_, _) => Assert.Fail("Disposal cancels completion");
        });
        await Settle(driver);
        await Mouse(driver, MouseEventKind.Down, 10);
        Assert.IsTrue(replacement!.IsDisposed);
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
    }

    [TestMethod]
    public async Task PreventedReleaseCancelsTheGestureEvenWhenTheRouterLaterRecapturesThisSlider()
    {
        await using HostedRuntimeDriver driver = new(30, 4);
        SliderRenderable slider = Attach(driver);
        int changes = 0, completed = 0;
        slider.ValueChanged += (_, _) => changes++;
        slider.DragCompleted += (_, _) => completed++;
        EventHandler<PointerEventArgs> prevent = (_, pointer) => pointer.PreventDefault();
        slider.PointerDragEnd += prevent;
        slider.PointerUp += prevent;
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 0);
        await Mouse(driver, MouseEventKind.Up, 0);
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
        await driver.DispatchAsync(() => { slider.PointerDragEnd -= prevent; slider.PointerUp -= prevent; });
        await Settle(driver);
        await Mouse(driver, MouseEventKind.Down, 25); // A new press outside the slider, on the root.
        await Mouse(driver, MouseEventKind.Drag, 5); // Shared routing can capture the slider on this first crossing.
        await Mouse(driver, MouseEventKind.Drag, 10);
        await Mouse(driver, MouseEventKind.Up, 10);
        Assert.AreEqual(0d, await driver.ReadAsync(() => slider.Value));
        Assert.AreEqual(0, changes);
        Assert.AreEqual(0, completed);
        await Settle(driver);
        await Mouse(driver, MouseEventKind.Down, 10);
        await Mouse(driver, MouseEventKind.Up, 10);
        Assert.AreEqual(1, completed, "Only a new press on the slider can start a new gesture");
    }

    [TestMethod]
    public async Task ChordedButtonsDoNotMoveOrCompleteTheLeftDragAndX10ReleaseStillWorks()
    {
        await using HostedRuntimeDriver driver = new(30, 4);
        SliderRenderable slider = Attach(driver);
        slider.ViewportSize = 100;
        slider.Value = 50;
        List<SliderDragCompletedEventArgs> completed = [];
        slider.DragCompleted += (_, change) => completed.Add(change);
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 12);
        await Mouse(driver, MouseEventKind.Down, 12, button: MouseButton.Right);
        await Mouse(driver, MouseEventKind.Drag, 13, button: MouseButton.Right);
        await Mouse(driver, MouseEventKind.Up, 19, button: MouseButton.Right);
        Assert.AreEqual(50d, await driver.ReadAsync(() => slider.Value));
        Assert.AreSame(slider, await driver.ReadAsync(() => driver.Host.Context.Captured));
        Assert.AreEqual(0, completed.Count);
        await Mouse(driver, MouseEventKind.Drag, 13);
        Assert.AreEqual(60d, await driver.ReadAsync(() => slider.Value));
        await Mouse(driver, MouseEventKind.Up, 13);
        Assert.AreEqual(1, completed.Count);
        Assert.AreEqual(50d, completed[0].InitialValue);
        Assert.AreEqual(60d, completed[0].Value);
        await driver.DispatchAsync(() => slider.Value = 50);
        await Settle(driver);
        await driver.InputAsync(new byte[] { 27, 91, 77, 32, 45, 33 }); // X10 left-down at (12,0).
        await driver.InputAsync(new byte[] { 27, 91, 77, 35, 46, 33 }); // Unidentified X10 release at (13,0).
        Assert.AreEqual(60d, await driver.ReadAsync(() => slider.Value));
        Assert.AreEqual(2, completed.Count);
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
    }

    [TestMethod]
    [DataRow(SliderOrientation.Horizontal)]
    [DataRow(SliderOrientation.Vertical)]
    public async Task NativeThumbAndTrackColorsHonorInheritedOpacity(SliderOrientation orientation)
    {
        await using HostedRuntimeDriver driver = new(20, 20);
        BoxRenderable backgroundBox = new(driver.Host.Context) { BackgroundColor = Color.Black, Layout = new() { Width = 20, Height = 20 } };
        Renderable opacityGroup = new(driver.Host.Context) { Layout = new() { Width = 20, Height = 20 } };
        driver.Host.Root.Add(backgroundBox);
        backgroundBox.Add(opacityGroup);
        SliderRenderable slider = Attach(driver, orientation, length: 10, thickness: 2);
        opacityGroup.Add(slider);
        slider.Value = 50;
        slider.ViewportSize = 100;
        slider.BackgroundColor = Color.Rgb(100, 0, 0);
        slider.ForegroundColor = Color.Rgb(200, 50, 20);
        int x = orientation == SliderOrientation.Horizontal ? 3 : 0;
        int y = orientation == SliderOrientation.Vertical ? 3 : 0;
        await driver.StartAsync();
        FrameSnapshot full = await driver.CaptureAsync();
        Assert.AreEqual("█", full[x, y].Text);
        Assert.AreEqual(Color.Rgb(200, 50, 20), full[x, y].Foreground);
        await driver.DispatchAsync(() => opacityGroup.Opacity = .5f);
        FrameSnapshot half = await Settle(driver);
        Assert.AreEqual(Color.Rgb(50, 0, 0), half[0, 0].Background);
        Assert.AreEqual(Color.Rgb(75, 0, 0), half[x, y].Background, "The pinned native thumb blends its own background over the track");
        Assert.AreNotEqual(full[x, y].Foreground, half[x, y].Foreground, "Glyph foreground must blend too");
        await driver.DispatchAsync(() => slider.Opacity = .5f);
        FrameSnapshot quarter = await Settle(driver);
        Assert.AreEqual(Color.Rgb(25, 0, 0), quarter[0, 0].Background);
        Assert.AreEqual(Color.Rgb(44, 0, 0), quarter[x, y].Background);
        Assert.AreNotEqual(half[x, y].Foreground, quarter[x, y].Foreground);
        await driver.DispatchAsync(() =>
        {
            opacityGroup.Opacity = slider.Opacity = 1;
            slider.BackgroundColor = Color.Rgb(100, 0, 0, 128);
            slider.ForegroundColor = Color.Rgb(200, 50, 20, 128);
        });
        FrameSnapshot alpha = await Settle(driver);
        Assert.AreEqual(Color.Rgb(50, 0, 0), alpha[0, 0].Background);
        Assert.AreEqual(Color.Rgb(75, 0, 0), alpha[x, y].Background);
        Assert.AreNotEqual(full[x, y].Foreground, alpha[x, y].Foreground);
    }

    [TestMethod]
    [DataRow(SliderOrientation.Horizontal, "▌", "▐")]
    [DataRow(SliderOrientation.Vertical, "▀", "▄")]
    public async Task HalfCellRenderingFocusAndTinyTracksUseProductionBuffers(SliderOrientation orientation, string firstHalf, string secondHalf)
    {
        await using HostedRuntimeDriver driver = new(20, 20);
        SliderRenderable slider = Attach(driver, orientation, length: 10, thickness: 2);
        slider.ViewportSize = 1;
        slider.Value = 5; // Virtual start 1, size 1.
        Color foreground = Color.Rgb(200, 50, 20), background = Color.Rgb(20, 30, 40);
        slider.ForegroundColor = foreground;
        slider.BackgroundColor = background;
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(secondHalf, frame[0, 0].Text);
        Assert.AreEqual(foreground, frame[0, 0].Foreground);
        Assert.AreEqual(background, frame[0, 0].Background);
        await driver.DispatchAsync(() => { slider.Value = 0; slider.Focus(); });
        frame = await Settle(driver);
        Assert.AreEqual(firstHalf, frame[0, 0].Text);
        Assert.AreEqual(Color.White, frame[0, 0].Foreground);
        await driver.DispatchAsync(() =>
        {
            slider.Blur();
            slider.Value = 100;
            slider.Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 1, Top = 1 }, Width = 1, Height = 1 };
        });
        frame = await Settle(driver);
        Assert.AreEqual(secondHalf, frame[1, 1].Text);
        await Mouse(driver, MouseEventKind.Down, 1, 1);
        await Mouse(driver, MouseEventKind.Drag, 0, 0);
        Assert.AreEqual(0d, await driver.ReadAsync(() => slider.Value));
        await Mouse(driver, MouseEventKind.Up, 5, 5);
        Assert.AreEqual(100d, await driver.ReadAsync(() => slider.Value));
        await driver.DispatchAsync(() => slider.SetRange(7, 7));
        frame = await Settle(driver);
        Assert.AreEqual("█", frame[1, 1].Text);
        await driver.DispatchAsync(() => slider.Layout = new() { Width = 0, Height = 0 });
        frame = await Settle(driver);
        Assert.IsTrue(string.IsNullOrWhiteSpace(frame.ToPlainText()));
        Assert.AreEqual(new CellRect(0, 0, 0, 0), await driver.ReadAsync(() => slider.ThumbBounds));
    }

    [TestMethod]
    public async Task ResizeRangeAndViewportChangesDuringCaptureStayClampedWithoutLayoutNotifications()
    {
        await using HostedRuntimeDriver driver = new(20, 4);
        SliderRenderable slider = new(driver.Host.Context) { Value = 50, ViewportSize = 100 };
        driver.Host.Root.Add(slider);
        List<SliderChangeReason> reasons = [];
        slider.ValueChanged += (_, change) => reasons.Add(change.Reason);
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 12);
        await driver.ResizeAsync(5, 4);
        await Settle(driver);
        Assert.AreEqual(50d, await driver.ReadAsync(() => slider.Value));
        Assert.AreEqual(0, reasons.Count);
        await driver.DispatchAsync(() => { slider.Max = 30; slider.Step = 4; slider.ViewportSize = 1; });
        await Mouse(driver, MouseEventKind.Drag, 40);
        Assert.AreEqual(30d, await driver.ReadAsync(() => slider.Value));
        await Mouse(driver, MouseEventKind.Up, 0);
        Assert.AreEqual(0d, await driver.ReadAsync(() => slider.Value));
        CollectionAssert.AreEqual(new[] { SliderChangeReason.Range, SliderChangeReason.Pointer }, reasons);
        await Settle(driver);
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    public async Task PaddingClippingOpacityAndOffscreenThumbsStayInsideTheNativeFrame()
    {
        await using HostedRuntimeDriver driver = new(20, 8);
        Renderable clip = new(driver.Host.Context) { Layout = new() { Width = 6, Height = 4, Overflow = Overflow.Hidden } };
        SliderRenderable slider = new(driver.Host.Context)
        {
            ViewportSize = 100, Value = 100, BackgroundColor = Color.Rgb(100, 0, 0),
            Layout = new() { Width = 12, Height = 3, Padding = new(1) }
        };
        clip.Add(slider);
        driver.Host.Root.Add(clip);
        await driver.StartAsync();
        Assert.AreEqual(new CellRect(0, 0, 12, 3), await driver.ReadAsync(() => slider.TrackBounds),
            "The native slider body uses its box even with requested node padding");
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(Color.Rgb(100, 0, 0), frame[0, 0].Background);
        Assert.AreEqual(" ", frame[5, 1].Text, "Thumb starts at column 6, outside ancestor clip");
        Assert.AreEqual(Color.Black, frame[6, 1].Background);
        await driver.DispatchAsync(() =>
        {
            clip.Opacity = .5f;
            slider.Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = -3, Top = -1 }, Width = 12, Height = 3 };
        });
        frame = await Settle(driver);
        Assert.AreEqual("█", frame[3, 0].Text);
        Assert.AreEqual(Color.Rgb(50, 0, 0), frame[0, 0].Background);
        Assert.AreEqual(Color.Black, frame[6, 0].Background);
        await driver.DispatchAsync(() =>
        {
            clip.Layout = clip.Layout with { Padding = new(1) };
            slider.Layout = new() { Width = 4, Height = 2, FlexShrink = 0 };
        });
        frame = await Settle(driver);
        Assert.AreEqual(new CellRect(1, 1, 4, 2), await driver.ReadAsync(() => slider.TrackBounds));
        Assert.AreSame(slider, await driver.ReadAsync(() => driver.Host.Context.HitTest(new(1, 1))));
        Assert.AreSame(clip, await driver.ReadAsync(() => driver.Host.Context.HitTest(new(0, 0))));
    }

    [TestMethod]
    [DataRow(SliderOrientation.Horizontal, 0d, 50d, .5, 25d, 1d, 1)]
    [DataRow(SliderOrientation.Horizontal, 0d, 200d, 5d, 100d, 50d, 3)]
    [DataRow(SliderOrientation.Vertical, -10d, 10d, 1d, 0d, 1d, 1)]
    [DataRow(SliderOrientation.Vertical, -50d, 50d, 2d, 0d, 5d, 3)]
    public async Task PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays(
        SliderOrientation orientation, double min, double max, double step, double initial, double viewport, int thickness)
    {
        await using HostedRuntimeDriver driver = new(40, 25);
        SliderRenderable slider = Attach(driver, orientation, thickness: thickness);
        slider.SetRange(min, max);
        slider.Step = step;
        slider.Value = initial;
        slider.ViewportSize = viewport;
        TextRenderable display = new(driver.Host.Context) { Content = $"Value: {initial}" };
        driver.Host.Root.Add(display);
        int completed = 0;
        slider.ValueChanged += (_, change) => display.Content = $"Value: {change.Value}";
        slider.DragCompleted += (_, _) => completed++;
        await driver.StartAsync();
        await driver.DispatchAsync(slider.Focus);
        await driver.InputAsync("\x1b[C");
        FrameSnapshot frame = await Settle(driver);
        Assert.AreEqual(initial + step, await driver.ReadAsync(() => slider.Value));
        Assert.Contains($"Value: {initial + step}", frame.ToPlainText());
        await driver.DispatchAsync(() => slider.Value = initial); // Upstream R/reset uses the same assignment.
        frame = await Settle(driver);
        Assert.Contains($"Value: {initial}", frame.ToPlainText());
        Assert.AreEqual(0, completed, "Programmatic reset and keys must not masquerade as a completed drag");
    }

    [TestMethod]
    public async Task RejectedNativeOptionsPreserveRangeValueAndPresentedCells()
    {
        await using HostedRuntimeDriver driver = new();
        SliderRenderable slider = Attach(driver);
        slider.ViewportSize = 1e308;
        slider.Value = 50;
        slider.Opacity = 1;
        int events = 0;
        slider.ValueChanged += (_, _) => events++;
        await driver.StartAsync();
        FrameSnapshot before = await driver.CaptureAsync();
        await driver.DispatchAsync(() =>
        {
            // A finite span can still overflow the native range + viewport calculation.
            NativeException error = Assert.ThrowsExactly<NativeException>(() => slider.SetRange(60, 1e308));
            Assert.AreEqual("ot_scene_set_slider", error.Error.Operation);
            Assert.AreEqual(0d, slider.Min);
            Assert.AreEqual(100d, slider.Max);
            Assert.AreEqual(50d, slider.Value);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => slider.FocusedForegroundColor = new(0x100, 0, 0, 255));
            Assert.AreEqual(Color.White, slider.FocusedForegroundColor);
            slider.RequestRender();
        });
        Assert.AreEqual(0, before.Diff(await Settle(driver)).Count);
        Assert.AreEqual(0, events);
    }

    [TestMethod]
    public async Task StopDuringFinalValueChangeCancelsCompletion()
    {
        await using HostedRuntimeDriver driver = new(20, 4);
        SliderRenderable slider = Attach(driver);
        slider.DragCompleted += (_, _) => Assert.Fail("Stopping is not a completed release");
        slider.ValueChanged += (_, args) =>
        {
            if (args.Reason == SliderChangeReason.Pointer) driver.Host.Stop();
        };
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 0);
        Assert.AreSame(slider, await driver.ReadAsync(() => driver.Host.Context.Captured));
        await Mouse(driver, MouseEventKind.Up, 15);
        await driver.JoinAsync();
        Assert.IsNull(driver.Host.Context.Captured);
    }

    [TestMethod]
    public async Task MeasureOnlyLayoutDoesNotInventANativeThumbObservation()
    {
        using RenderContext scene = new(20, 3);
        SliderRenderable slider = new(scene) { Value = 50 };
        scene.Root.Add(slider);
        scene.MeasureLayout();
        Assert.AreEqual(20, slider.TrackBounds.Width);
        Assert.AreEqual(default(CellRect), slider.ThumbBounds);
        await scene.Render().Presentation;
        Assert.AreEqual(new CellRect(9, 0, 2, 1), slider.ThumbBounds);
        slider.Layout = slider.Layout with { Width = 12 };
        scene.MeasureLayout();
        Assert.AreEqual(12, slider.TrackBounds.Width);
        Assert.AreEqual(default(CellRect), slider.ThumbBounds, "Measure-only does not refresh the pin's public thumb dimensions");
        await scene.Render().Presentation;
        Assert.AreEqual(new CellRect(5, 0, 2, 1), slider.ThumbBounds);
    }

    [TestMethod]
    [DataRow(SliderOrientation.Horizontal)]
    [DataRow(SliderOrientation.Vertical)]
    public async Task FractionallyTranslatedThumbUsesThePaintedCellsForBoundsAndDrag(SliderOrientation orientation)
    {
        await using HostedRuntimeDriver driver = new(16, 16);
        SliderRenderable slider = Attach(driver, orientation, length: 10, thickness: 2);
        slider.ViewportSize = 1;
        slider.Value = 25;
        bool horizontal = orientation == SliderOrientation.Horizontal;
        CellPoint painted = horizontal ? new(1, 0) : new(0, 1);
        CellPoint next = horizontal ? new(2, 0) : new(0, 2);
        await driver.StartAsync();
        CellRect unshiftedTrack = slider.TrackBounds;
        await driver.DispatchAsync(() => slider.TranslateX = slider.TranslateY = -.5);
        FrameSnapshot frame = await Settle(driver);
        Assert.AreEqual(unshiftedTrack, slider.TrackBounds, "The subcell change only moves the painted thumb projection");
        Assert.AreEqual(horizontal ? "▐" : "▄", frame[painted.X, painted.Y].Text);
        Assert.AreEqual(" ", frame[next.X, next.Y].Text);
        Assert.AreEqual(new CellRect(painted.X, painted.Y, 1, 1), slider.ThumbBounds);
        Assert.AreSame(slider, driver.Host.Context.HitTest(painted));

        await Mouse(driver, MouseEventKind.Down, painted.X, painted.Y);
        Assert.AreEqual(25d, slider.Value, "A press on the painted thumb must not jump the track");
        Assert.AreSame(slider, driver.Host.Context.Captured);
        await Mouse(driver, MouseEventKind.Drag, next.X, next.Y);
        await Mouse(driver, MouseEventKind.Up, next.X, next.Y);
        Assert.AreEqual(32d, slider.Value, "Screen cell 2 maps to local cell 3 of the translated track");
        await Settle(driver);
        await Mouse(driver, MouseEventKind.Down, 0, 0);
        await Mouse(driver, MouseEventKind.Up, 0, 0);
        Assert.AreEqual(0d, slider.Value, "The first displayed track cell can still reach the minimum");
    }

    [TestMethod]
    public async Task UnfocusableSliderCannotRecaptureAnOldDrag()
    {
        await using HostedRuntimeDriver driver = new(20, 4);
        SliderRenderable slider = Attach(driver);
        Renderable panel = new(driver.Host.Context) { Layout = new() { Width = 20, Height = 2 } };
        driver.Host.Root.Add(panel);
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 0);
        Assert.AreSame(slider, driver.Host.Context.Captured);
        await driver.DispatchAsync(() => slider.Focusable = false);
        await Settle(driver);
        Assert.IsNull(driver.Host.Context.Captured);
        Assert.AreSame(slider, driver.Host.Context.HitTest(new(5, 0)));

        await Mouse(driver, MouseEventKind.Drag, 5);
        Assert.IsNull(driver.Host.Context.Captured);
        await Mouse(driver, MouseEventKind.Drag, 5, 1);
        Assert.IsFalse(panel.Focusable);
        Assert.AreSame(panel, driver.Host.Context.Captured, "An ordinary nonfocusable node can still capture");
        await driver.DispatchAsync(() => driver.Host.Context.SetCaptured(slider));
        Assert.AreSame(panel, driver.Host.Context.Captured, "A rejected capture leaves the current owner intact");
        await Mouse(driver, MouseEventKind.Up, 5, 1);
        Assert.IsNull(driver.Host.Context.Captured);
    }
}
