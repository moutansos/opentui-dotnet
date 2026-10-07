namespace Bbt.OpenTui.Renderables;

/// <summary>Why the context's single focused target changed. Terminal window focus is a separate signal.</summary>
public enum FocusChangeReason
{
    /// <summary>An application called <see cref="Renderable.Focus"/> or <see cref="Renderable.Blur"/>.</summary>
    Explicit,
    /// <summary>The focused node, or an ancestor, became hidden.</summary>
    Hidden,
    /// <summary>The focused node left the attached tree without disposal.</summary>
    Detached,
    /// <summary>The focused node, or an ancestor, was disposed.</summary>
    Disposed,
    /// <summary><see cref="Renderable.Focusable"/> became false while the node was focused.</summary>
    Unfocusable
}

/// <summary>The previous and current focused renderable after one transition. References may later be disposed.</summary>
public sealed class FocusChangedEventArgs : EventArgs
{
    internal FocusChangedEventArgs(Renderable? previous, Renderable? current, FocusChangeReason reason)
    {
        Previous = previous;
        Current = current;
        Reason = reason;
    }

    /// <summary>The node that lost focus, or null when nothing was focused.</summary>
    public Renderable? Previous { get; }
    /// <summary>The node that gained focus, or null when focus was cleared.</summary>
    public Renderable? Current { get; }
    public FocusChangeReason Reason { get; }
}
