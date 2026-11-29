using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox;

internal static class MemoryTerminalControlsCheck
{
    internal static async Task RunAsync()
    {
        using Renderer baseline = new(10, 4);
        using Renderer tested = new(10, 4);
        baseline.SetCursor(2, 1, true);
        tested.SetCursor(2, 1, true);
        TerminalCursorState before = tested.GetCursorState();

        tested.SetCursorPosition(7, 3, visible: false);
        tested.SetCursorStyle(CursorShape.Line, blinking: true);
        tested.SetCursorColor(Color.Rgb(0x12, 0xab, 0x34));
        tested.SetMousePointer(MousePointerShape.Crosshair);
        tested.SetTerminalTitle("memory-only fixture");
        tested.ResetTerminalBackground();
        if (tested.TriggerNotification("memory-only fixture") || tested.SetProgramStatus(new(ProgramState.Working)))
            throw new InvalidOperationException("A memory Session accepted a terminal report.");
        if (tested.Session.TakeMemoryOutput().Length != 0 || tested.GetCursorState() != before)
            throw new InvalidOperationException("Controls changed cursor intent or emitted standalone bytes in memory mode.");

        byte[] expected = await Render(baseline);
        byte[] actual = await Render(tested);
        if (!expected.AsSpan().SequenceEqual(actual))
            throw new InvalidOperationException($"Memory frame differs: expected {Convert.ToHexString(expected)}; got {Convert.ToHexString(actual)}.");

        tested.SetCursor(4, 2, true);
        if (tested.Cursor != new CursorState(4, 2, true) || tested.Session.TakeMemoryOutput().Length != 0)
            throw new InvalidOperationException("The legacy cursor must update memory intent without a standalone packet.");
        byte[] moved = await Render(tested);
        if (moved.AsSpan().IndexOf("\x1b[2;4H\x1b[?25h"u8) < 0)
            throw new InvalidOperationException("The memory frame omitted the legacy cursor movement.");
    }

    private static async Task<byte[]> Render(Renderer renderer)
    {
        FrameSubmission frame = renderer.RenderOnce(surface => surface.DrawText("memory", 0, 0, Color.White));
        if (await frame.Presentation is null)
            throw new InvalidOperationException($"The native memory frame did not present: {frame.Status}.");
        return renderer.Session.TakeMemoryOutput();
    }
}
