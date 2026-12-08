namespace Bbt.OpenTui.Keymap;

/// <summary>All members and notifications run on the host owner, except <see cref="CheckAccess"/>
/// and <see cref="TryPost"/>, which must also be callable from a timer or producer thread.</summary>
public interface IKeymapHost<TTarget, TEvent>
    where TTarget : class
    where TEvent : class, IKeymapEvent
{
    TTarget Root { get; }
    TTarget? Focused { get; }
    TTarget? GetParent(TTarget target);
    bool IsTargetDestroyed(TTarget target);
    bool IsDestroyed => false;
    /// <summary>Stops the current keyboard dispatch without ending the keymap's lifetime.</summary>
    bool IsInputInterrupted => false;
    bool CheckAccess();

    KeymapHostMetadata Metadata => new();

    /// <summary>Queues work on the owner. Return false once the host is no longer accepting work.</summary>
    bool TryPost(Action action);

    /// <summary>Subscribes before focused-target delivery; cancellation must affect the original host event.
    /// A timed binding can retain the event until its ambiguity is resolved.</summary>
    IDisposable SubscribeInput(Action<TEvent> listener);
    IDisposable SubscribeFocusChanged(Action listener);
    IDisposable? SubscribeTargetDestroyed(TTarget target, Action listener) => null;
    IDisposable? SubscribeDestroyed(Action listener) => null;

    /// <summary>Creates an event for a programmatic command. It is never delivered as keyboard input.</summary>
    TEvent CreateCommandEvent();

    /// <summary>Optional additional normalized match keys in preference order, after the event's primary stroke.</summary>
    IEnumerable<KeyStroke> GetFallbackStrokes(TEvent input) => [];
}

public interface IKeymapEvent
{
    KeyStroke Stroke { get; }
    KeymapEventKind Kind { get; }
    bool PropagationStopped { get; }
    void PreventDefault();
    void StopPropagation();
}

/// <summary>Repeat events are delivered as presses by the host.</summary>
public enum KeymapEventKind { Press, Release }

public enum KeymapPlatform { Unknown, Linux, MacOS, Windows }
public enum KeymapCapability { Unknown, Supported, Unsupported }

public sealed record KeymapHostMetadata
{
    public KeymapPlatform Platform { get; init; }
    public KeymapModifiers PrimaryModifier { get; init; }
    public IReadOnlyDictionary<KeymapModifiers, KeymapCapability>? Modifiers { get; init; }

    public KeymapCapability GetCapability(KeymapModifiers modifier) => Modifiers?.GetValueOrDefault(modifier) ?? KeymapCapability.Unknown;
}
