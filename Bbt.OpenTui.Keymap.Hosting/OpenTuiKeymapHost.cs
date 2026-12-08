using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Keymap.Hosting;

/// <summary>The normalized stroke and original, cancellable renderer event for a keymap delivery.</summary>
public sealed class OpenTuiKeymapEvent : IKeymapEvent
{
    internal OpenTuiKeymapEvent(KeyEventArgs original, bool synthetic = false)
    {
        Original = original;
        IsSynthetic = synthetic;
        Stroke = new(original.Key, (KeymapModifiers)original.Modifiers);
    }

    public KeyEventArgs Original { get; }
    public bool IsSynthetic { get; }
    public KeyStroke Stroke { get; }
    public KeymapEventKind Kind => Original.Kind == KeyEventKind.Release ? KeymapEventKind.Release : KeymapEventKind.Press;
    public bool PropagationStopped => Original.PropagationStopped;
    public void PreventDefault() => Original.PreventDefault();
    public void StopPropagation() => Original.StopPropagation();
}

/// <summary>Adapts an active renderer on its owner. The renderer owns focus, delivery and scene lifetime.</summary>
public sealed class OpenTuiKeymapHost : IKeymapHost<Renderable, OpenTuiKeymapEvent>
{
    private readonly CliRenderer renderer;
    private readonly bool baseLayoutFallback;

    public OpenTuiKeymapHost(CliRenderer renderer, bool baseLayoutFallback = false)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        renderer.VerifyAccess();
        ObjectDisposedException.ThrowIf(renderer.IsRunEnded, renderer);
        this.renderer = renderer;
        this.baseLayoutFallback = baseLayoutFallback;
    }

    public Renderable Root => renderer.Root;
    public Renderable? Focused => renderer.ConsoleOverlay?.HasFocus == true ? null : renderer.EligibleFocus();
    public Renderable? GetParent(Renderable target) => IsTargetDestroyed(target) ? null : target.Parent;
    public bool IsTargetDestroyed(Renderable target) => !ReferenceEquals(target.Context, renderer.Context) || target.IsDisposed;
    public bool IsDestroyed => renderer.IsRunEnded;
    public bool IsInputInterrupted => renderer.InputDispatchInterrupted;
    public bool CheckAccess() => renderer.CheckAccess();

    public KeymapHostMetadata Metadata
    {
        get
        {
            KeymapPlatform platform = OperatingSystem.IsMacOS() ? KeymapPlatform.MacOS : OperatingSystem.IsLinux() ? KeymapPlatform.Linux :
                OperatingSystem.IsWindows() ? KeymapPlatform.Windows : KeymapPlatform.Unknown;
            KeymapCapability kitty = renderer.HasKittyInput ? KeymapCapability.Supported : KeymapCapability.Unknown;
            return new()
            {
                Platform = platform,
                PrimaryModifier = platform switch
                {
                    KeymapPlatform.MacOS => KeymapModifiers.Super,
                    KeymapPlatform.Linux or KeymapPlatform.Windows => KeymapModifiers.Control,
                    _ => KeymapModifiers.None,
                },
                Modifiers = new Dictionary<KeymapModifiers, KeymapCapability>
                {
                    [KeymapModifiers.Control] = KeymapCapability.Supported,
                    [KeymapModifiers.Shift] = KeymapCapability.Supported,
                    [KeymapModifiers.Alt] = KeymapCapability.Supported,
                    [KeymapModifiers.Meta] = kitty,
                    [KeymapModifiers.Super] = kitty,
                    [KeymapModifiers.Hyper] = kitty,
                }.AsReadOnly(),
            };
        }
    }

    public bool TryPost(Action action)
    {
        try { renderer.Post(action); return true; }
        catch (InvalidOperationException) { return false; }
    }

    public IDisposable SubscribeInput(Action<OpenTuiKeymapEvent> listener)
    {
        void Input(KeyEventArgs key) => listener(new(key));
        renderer.PreviewKey += Input;
        return new OwnerSubscription(() => renderer.PreviewKey -= Input);
    }

    public IDisposable SubscribeFocusChanged(Action listener)
    {
        void Changed(object? sender, FocusChangedEventArgs change) => listener();
        renderer.FocusChanged += Changed;
        if (renderer.ConsoleOverlay is { } console) console.InputFocusChanged += listener;
        return new OwnerSubscription(() =>
        {
            renderer.FocusChanged -= Changed;
            if (renderer.ConsoleOverlay is { } overlay) overlay.InputFocusChanged -= listener;
        });
    }

    public IDisposable SubscribeTargetDestroyed(Renderable target, Action listener)
    {
        if (IsTargetDestroyed(target))
        {
            listener();
            return new OwnerSubscription(static () => { });
        }
        target.Retired += listener;
        return new OwnerSubscription(() => target.Retired -= listener);
    }

    public IDisposable SubscribeDestroyed(Action listener)
    {
        renderer.OwnerRunEnded += listener;
        return new OwnerSubscription(() => renderer.OwnerRunEnded -= listener);
    }

    public OpenTuiKeymapEvent CreateCommandEvent() => new(new("command"), synthetic: true);

    public IEnumerable<KeyStroke> GetFallbackStrokes(OpenTuiKeymapEvent input)
    {
        if (!baseLayoutFallback || input.Original.BaseLayoutCode is not int code || code <= 32 || code == 127 ||
            !Rune.TryCreate(code, out Rune baseKey)) yield break;

        string typed = input.Stroke.Name;
        if (code is >= '0' and <= '9' || Rune.TryGetRuneAt(typed, 0, out Rune key) && !key.IsAscii && key.Utf16SequenceLength == typed.Length)
            yield return new((code is >= 'A' and <= 'Z' ? Rune.ToLowerInvariant(baseKey) : baseKey).ToString(), input.Stroke.Modifiers);
    }
}

internal sealed class OwnerSubscription(Action release) : IDisposable
{
    private Action? release = release;

    public void Dispose()
    {
        if (release is not { } action) return;
        action();
        release = null;
    }
}
