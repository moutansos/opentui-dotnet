using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class PointerRoutingTests
{
    [TestMethod]
    public async Task OverlayWinsAndClippedChildrenMiss()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel back = PanelAt(driver, 0, 0, 20, 8);
        Panel front = PanelAt(driver, 4, 2, 10, 4, z: 2);
        Panel clipped = PanelAt(driver, 6, 1, 8, 3);
        front.Layout = front.Layout with { Overflow = Overflow.Hidden };
        front.Add(clipped);
        await driver.StartAsync();

        await driver.InputAsync(Down(5, 3));
        await driver.InputAsync(Move(1, 1));
        await driver.InputAsync(Move(18, 6));
        await driver.InputAsync(Move(12, 2));

        await driver.DispatchAsync(() =>
        {
            // A hit on the overlay reaches the overlay and then its parent; the covered panel is not the target.
            CollectionAssert.AreEqual(new[] { "down", "over", "move" }, Names(front));
            CollectionAssert.AreEqual(new[] { "over", "move", "move", "out" }, back.Events);
            Assert.IsEmpty(clipped.Events);
            Assert.AreEqual("down@1,1", front.Events[0]);
        });
    }

    [TestMethod]
    public async Task DragStaysOnTheCaptureOwnerOutsideItsBounds()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel source = PanelAt(driver, 0, 0, 8, 4);
        Panel other = PanelAt(driver, 12, 0, 8, 4);
        await driver.StartAsync();

        await driver.InputAsync(Down(1, 1));
        await driver.InputAsync(Drag(3, 1));
        await driver.InputAsync(Drag(20, 2));
        await driver.InputAsync(Up(14, 1));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "down@1,1", "over", "drag@3,1", "drag@20,2", "drag-end", "up" }, source.Events);
            CollectionAssert.AreEqual(new[] { "drop@2,1" }, other.Events);
            Assert.AreEqual(new CellPoint(20, 2), source.DragPosition);
            Assert.AreSame(source, other.LastSource);
            Assert.AreSame(source, source.LastSource);
            Assert.IsNull(driver.Host.Context.Captured);
        });
    }

    [TestMethod]
    public async Task OtherButtonReleasesDoNotEndLeftCaptureButUnidentifiedReleasesDo()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel source = PanelAt(driver, 0, 0, 8, 4);
        Panel other = PanelAt(driver, 12, 0, 8, 4);
        await driver.StartAsync();
        await driver.InputAsync(Down(1, 1));
        await driver.InputAsync(Drag(3, 1));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 14, 1, MouseButton.Right));
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(source, driver.Host.Context.Captured);
            Assert.IsFalse(source.Events.Contains("drag-end"));
            Assert.IsEmpty(other.Events);
        });
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 14, 1, MouseButton.None));
        await driver.DispatchAsync(() =>
        {
            Assert.IsNull(driver.Host.Context.Captured);
            Assert.AreEqual(1, source.Events.Count(item => item == "drag-end"));
            CollectionAssert.AreEqual(new[] { "drop@2,1" }, other.Events);
        });
    }

    [TestMethod]
    public async Task RemovingTheCaptureOwnerEndsTheDrag()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel source = PanelAt(driver, 0, 0, 8, 4);
        Panel other = PanelAt(driver, 12, 0, 8, 4);
        await driver.StartAsync();
        await driver.InputAsync(Down(1, 1));
        await driver.InputAsync(Drag(3, 1));

        await driver.DispatchAsync(() => driver.Host.Root.Remove(source));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Drag(14, 1));
        await driver.InputAsync(Up(14, 1));

        await driver.DispatchAsync(() =>
        {
            // Removing the owner ends capture. The frame that publishes the change rechecks hover,
            // and the next reports address the panel now under the pointer.
            CollectionAssert.AreEqual(new[] { "down@1,1", "over", "drag@3,1" }, source.Events, "source " + string.Join(",", source.Events));
            CollectionAssert.AreEqual(new[] { "over", "drag@2,1", "drag-end", "up", "drop@2,1" }, other.Events);
            Assert.IsNull(driver.Host.Context.Captured);
        });
    }

    [TestMethod]
    public async Task HidingTheCaptureOwnerReleasesHover()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel source = PanelAt(driver, 0, 0, 8, 4);
        await driver.StartAsync();
        await driver.InputAsync(Down(1, 1));
        await driver.InputAsync(Drag(3, 1));

        await driver.DispatchAsync(() => source.Visible = false);
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Move(1, 1));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "down@1,1", "over", "drag@3,1" }, source.Events);
            Assert.IsNull(driver.Host.Context.Captured);
        });
    }

    [TestMethod]
    public async Task ScrollHitsTheNodeOrFallsBackToFocus()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel panel = PanelAt(driver, 0, 0, 8, 4);
        Field field = new(driver.Host.Context)
        {
            Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 20, Top = 6 }, Width = 6, Height = 2 }
        };
        driver.Host.Root.Add(field);
        await driver.StartAsync();
        await driver.DispatchAsync(field.Focus);

        await driver.InputAsync(Scroll(2, 2, ScrollDirection.Down));
        await driver.InputAsync(Scroll(28, 10, ScrollDirection.Up));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "scroll:Down" }, panel.Events);
            CollectionAssert.AreEqual(new[] { "scroll:Up" }, field.Scrolls);
        });
    }

    private sealed class Field : Renderable
    {
        public List<string> Scrolls { get; } = [];
        public Field(RenderContext context) : base(context)
        {
            Focusable = true;
            PointerScroll += (_, pointer) => Scrolls.Add("scroll:" + pointer.Scroll);
        }
    }

    [TestMethod]
    public async Task ResizeRepublishesHitsAndASkippedCommitKeepsThePreviousGrid()
    {
        bool skip = true;
        await using HostedRuntimeDriver driver = new(30, 12, (_, _) => skip ? FrameStatus.Skipped : FrameStatus.Rendered);
        Panel panel = PanelAt(driver, 0, 0, 8, 4);
        await driver.StartAsync();

        await driver.InputAsync(Down(2, 2));
        await driver.DispatchAsync(() => Assert.IsEmpty(panel.Events));

        skip = false;
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Down(2, 2));
        await driver.DispatchAsync(() => CollectionAssert.AreEqual(new[] { "over", "down" }, Names(panel)));

        await driver.ResizeAsync(40, 16);
        await driver.RunUntilIdleAsync();
        panel.Events.Clear();
        await driver.InputAsync(Down(2, 2));
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(panel.Events[0].StartsWith("down@"), string.Join(",", panel.Events));
            Assert.AreEqual(40, panel.Parent!.Bounds.Width, $"events {string.Join(",", panel.Events)} width {panel.Parent!.Bounds.Width}");
        });
    }

    [TestMethod]
    public async Task HostMouseSenderIsTheRenderer()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        object? sender = null;
        driver.Host.Mouse += (source, _) => sender = source;
        await driver.StartAsync();

        await driver.InputAsync(Move(1, 1));

        Assert.AreSame(driver.Host, sender);
    }

    [TestMethod]
    public async Task AncestorStopAndDefaultAreIndependent()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel parent = PanelAt(driver, 0, 0, 20, 8);
        Panel child = PanelAt(driver, 2, 2, 6, 3);
        parent.Add(child);
        child.PointerDown += (_, pointer) => pointer.StopPropagation();
        await driver.StartAsync();

        await driver.InputAsync(Down(3, 3));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "down" }, Names(child), string.Join(",", child.Events));
            Assert.IsTrue(child.SawDefault);
            Assert.IsEmpty(parent.Events);
        });
    }

    private static Panel PanelAt(HostedRuntimeDriver driver, int x, int y, int width, int height, int z = 0)
    {
        Panel panel = new(driver.Host.Context)
        {
            Layout = new()
            {
                Position = PositionType.Absolute,
                Inset = new() { Left = x, Top = y },
                Width = width,
                Height = height
            },
            ZIndex = z
        };
        driver.Host.Root.Add(panel);
        return panel;
    }

    private static string[] Names(Panel panel) => panel.Events.Select(name => name.Split('@')[0]).ToArray();

    private static MouseEventArgs Down(int x, int y) => new(MouseEventKind.Down, x, y, MouseButton.Left);
    private static MouseEventArgs Up(int x, int y) => new(MouseEventKind.Up, x, y, MouseButton.Left);
    private static MouseEventArgs Move(int x, int y) => new(MouseEventKind.Move, x, y);
    private static MouseEventArgs Drag(int x, int y) => new(MouseEventKind.Drag, x, y, MouseButton.Left);
    private static MouseEventArgs Scroll(int x, int y, ScrollDirection direction) =>
        new(MouseEventKind.Scroll, x, y, scroll: direction);

    private sealed class Panel : BoxRenderable
    {
        public List<string> Events { get; } = [];
        public CellPoint LastLocal { get; private set; }
        public CellPoint LastPosition { get; private set; }
        public CellPoint DragPosition { get; private set; }
        public Renderable? LastSource { get; private set; }
        public bool SawDefault { get; private set; }

        public Panel(RenderContext context) : base(context)
        {
            PointerDown += (_, pointer) => Record("down", pointer);
            PointerUp += (_, pointer) => Record("up", pointer);
            PointerMove += (_, pointer) => Record("move", pointer);
            PointerDrag += (_, pointer) => Record("drag", pointer);
            PointerDragEnd += (_, pointer) => Record("drag-end", pointer);
            PointerDrop += (_, pointer) => Record("drop", pointer);
            PointerOver += (_, pointer) => Record("over", pointer);
            PointerOut += (_, pointer) => Record("out", pointer);
            PointerScroll += (_, pointer) => Record("scroll:" + pointer.Scroll, pointer);
        }

        protected override void OnPointer(PointerEventArgs pointer) => SawDefault = true;

        private void Record(string name, PointerEventArgs pointer)
        {
            Events.Add(pointer.Kind is PointerEventKind.Down or PointerEventKind.Drag or PointerEventKind.Drop
                ? $"{name}@{pointer.LocalPosition.X},{pointer.LocalPosition.Y}" : name);
            LastLocal = pointer.LocalPosition;
            LastPosition = pointer.Position;
            if (pointer.Kind == PointerEventKind.Drag) DragPosition = pointer.Position;
            if (pointer.Source is not null) LastSource = pointer.Source;
        }
    }
}
