using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Testing;

/// <summary>Sends SGR mouse reports through the production input and native hit-routing path.</summary>
public sealed class TestMouse
{
    private readonly TestRenderer renderer;
    private readonly List<MouseButton> pressed = [];

    internal TestMouse(TestRenderer renderer) => this.renderer = renderer;

    public CellPoint Position { get; private set; }
    public IReadOnlyList<MouseButton> PressedButtons => pressed.ToArray();

    public Task MoveAsync(CellPoint position, KeyModifiers modifiers = KeyModifiers.None) =>
        SendAsync(position, (pressed.Count == 0 ? 3 : ButtonCode(pressed[0])) | 32, modifiers);

    public async Task PressAsync(CellPoint position, MouseButton button = MouseButton.Left, KeyModifiers modifiers = KeyModifiers.None)
    {
        await SendAsync(position, ButtonCode(button), modifiers);
        if (!pressed.Contains(button)) pressed.Add(button);
    }

    public async Task ReleaseAsync(CellPoint position, MouseButton button = MouseButton.Left, KeyModifiers modifiers = KeyModifiers.None)
    {
        await SendAsync(position, ButtonCode(button), modifiers, release: true);
        pressed.Remove(button);
    }

    public async Task ClickAsync(CellPoint position, MouseButton button = MouseButton.Left, KeyModifiers modifiers = KeyModifiers.None)
    {
        await PressAsync(position, button, modifiers);
        await ReleaseAsync(position, button, modifiers);
    }

    public async Task DoubleClickAsync(CellPoint position, MouseButton button = MouseButton.Left, KeyModifiers modifiers = KeyModifiers.None)
    {
        await ClickAsync(position, button, modifiers);
        await ClickAsync(position, button, modifiers);
    }

    /// <summary>Presses at start, sends 1–256 interpolated cell motions, then releases at end. Does not advance time.</summary>
    public async Task DragAsync(CellPoint start, CellPoint end, MouseButton button = MouseButton.Left, KeyModifiers modifiers = KeyModifiers.None, int steps = 5)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(steps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(steps, 256);
        ValidatePosition(end);
        int motion = ButtonCode(button) | 32;
        await PressAsync(start, button, modifiers);
        for (int step = 1; step <= steps; step++)
        {
            double fraction = (double)step / steps;
            CellPoint position = new((int)Math.Round(start.X + (end.X - start.X) * fraction, MidpointRounding.AwayFromZero),
                (int)Math.Round(start.Y + (end.Y - start.Y) * fraction, MidpointRounding.AwayFromZero));
            await SendAsync(position, motion, modifiers);
        }
        await ReleaseAsync(end, button, modifiers);
    }

    public Task ScrollAsync(CellPoint position, ScrollDirection direction, KeyModifiers modifiers = KeyModifiers.None) =>
        SendAsync(position, direction switch
        {
            ScrollDirection.Up => 64,
            ScrollDirection.Down => 65,
            ScrollDirection.Left => 66,
            ScrollDirection.Right => 67,
            _ => throw new ArgumentOutOfRangeException(nameof(direction)),
        }, modifiers);

    private async Task SendAsync(CellPoint position, int code, KeyModifiers modifiers, bool release = false)
    {
        ValidatePosition(position);
        if ((uint)modifiers > (uint)(KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Control))
            throw new ArgumentOutOfRangeException(nameof(modifiers), "SGR mouse reports support Shift, Alt and Control.");
        code |= (int)modifiers << 2;
        string sequence = FormattableString.Invariant($"\x1b[<{code};{position.X + 1};{position.Y + 1}{(release ? 'm' : 'M')}");
        await renderer.SendInputAsync(Encoding.ASCII.GetBytes(sequence));
        Position = position;
    }

    private static void ValidatePosition(CellPoint position)
    {
        if (position.X is < 0 or int.MaxValue || position.Y is < 0 or int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(position), "Expected zero-based terminal cells representable by SGR.");
    }

    private static int ButtonCode(MouseButton button) => button switch
    {
        MouseButton.Left => 0,
        MouseButton.Middle => 1,
        MouseButton.Right => 2,
        >= MouseButton.Button8 and <= MouseButton.Button11 => 128 + button - MouseButton.Button8,
        _ => throw new ArgumentOutOfRangeException(nameof(button)),
    };
}
