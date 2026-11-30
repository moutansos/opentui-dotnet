using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox;

internal static class UninitializedTerminalControlsCheck
{
    internal static async Task RunMemoryAsync()
    {
        using Renderer baseline = new(10, 4);
        using Renderer tested = new(10, 4);
        baseline.SetCursor(2, 1, true);
        tested.SetCursor(2, 1, true);
        ApplyControls(tested);
        if (tested.Session.TakeMemoryOutput().Length != 0)
            throw new InvalidOperationException("Controls emitted standalone bytes in memory mode.");

        await RenderAsync(baseline);
        byte[] expected = baseline.Session.TakeMemoryOutput();
        await RenderAsync(tested);
        byte[] actual = tested.Session.TakeMemoryOutput();
        if (!expected.AsSpan().SequenceEqual(actual))
            throw new InvalidOperationException($"Memory frame differs: expected {Convert.ToHexString(expected)}; got {Convert.ToHexString(actual)}.");

        tested.SetCursor(4, 2, true);
        if (tested.Cursor != new CursorState(4, 2, true) || tested.Session.TakeMemoryOutput().Length != 0)
            throw new InvalidOperationException("The legacy cursor must update memory intent without a standalone packet.");
        await RenderAsync(tested);
        byte[] moved = tested.Session.TakeMemoryOutput();
        if (moved.AsSpan().IndexOf("\x1b[2;4H\x1b[?25h"u8) < 0)
            throw new InvalidOperationException("The memory frame omitted the legacy cursor movement.");
    }

    internal static async Task RunStdoutAsync(bool applyControls)
    {
        await using NativeSession session = new(10, 4, SessionOutput.StandardOutput());
        using Renderer renderer = new(session);
        renderer.SetCursor(2, 1, true);
        if (applyControls) ApplyControls(renderer);
        await RenderAsync(renderer);
    }

    private static void ApplyControls(Renderer renderer)
    {
        TerminalCursorState before = renderer.GetCursorState();
        renderer.SetCursorPosition(7, 3, visible: false);
        renderer.SetCursorStyle(CursorShape.Line, blinking: true);
        renderer.SetCursorColor(Color.Rgb(0x12, 0xab, 0x34));
        renderer.SetMousePointer(MousePointerShape.Crosshair);
        renderer.SetTerminalTitle("uninitialized fixture");
        renderer.ResetTerminalBackground();
        if (renderer.TriggerNotification("uninitialized fixture") || renderer.SetProgramStatus(new(ProgramState.Working)))
            throw new InvalidOperationException("An uninitialized Session accepted a terminal report.");
        if (renderer.GetCursorState() != before)
            throw new InvalidOperationException("Controls changed cursor intent before terminal setup.");
    }

    private static async Task RenderAsync(Renderer renderer)
    {
        FrameSubmission frame = renderer.RenderOnce(surface => surface.DrawText("memory", 0, 0, Color.White));
        if (await frame.Presentation is null)
            throw new InvalidOperationException($"The native frame did not present: {frame.Status}.");
    }
}
