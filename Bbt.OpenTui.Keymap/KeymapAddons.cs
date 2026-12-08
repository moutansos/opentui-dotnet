namespace Bbt.OpenTui.Keymap;

public sealed partial class Keymap<TTarget, TEvent>
{
    private readonly Dictionary<Addon, int> addons = [];
    private readonly Dictionary<string, KeyStroke> leaders = new(StringComparer.Ordinal);
    private readonly List<LeaderTimer> leaderTimers = [];
    private TimeSpan? neovimTimeout;

    private enum Addon { DefaultKeys, Emacs, Comma, Mod, Aliases, Enabled, Metadata, Ex, DeadWarnings, UnresolvedWarnings }

    public KeymapHostMetadata HostMetadata { get { VerifyAlive(); return host.Metadata; } }

    public IDisposable RegisterDefaultKeys() => RegisterAddon(Addon.DefaultKeys);
    public IDisposable RegisterEmacsBindings() => RegisterAddon(Addon.Emacs);
    public IDisposable RegisterCommaBindings() => RegisterAddon(Addon.Comma);
    public IDisposable RegisterModBindings() => RegisterAddon(Addon.Mod);
    public IDisposable RegisterEnabledFields() => RegisterAddon(Addon.Enabled);
    public IDisposable RegisterMetadataFields() => RegisterAddon(Addon.Metadata);
    public IDisposable RegisterAliasesField() => RegisterAddon(Addon.Aliases);
    public IDisposable RegisterExCommands() => RegisterAddon(Addon.Ex);
    public IDisposable RegisterDeadBindingWarnings() => RegisterAddon(Addon.DeadWarnings);
    public IDisposable RegisterUnresolvedCommandWarnings() => RegisterAddon(Addon.UnresolvedWarnings);

    private bool HasAddon(Addon addon) => addons.ContainsKey(addon);

    private IDisposable RegisterAddon(Addon addon)
    {
        VerifyStructure();
        int count = addons.GetValueOrDefault(addon);
        addons[addon] = count + 1;
        if (count == 0 && addon == Addon.Ex) InvalidateCommands();
        return new Subscription(() =>
        {
            if (disposed) return;
            VerifyStructure();
            if (addons[addon] == 1)
            {
                addons.Remove(addon);
                if (addon == Addon.Ex) InvalidateCommands();
            }
            else addons[addon]--;
        });
    }

    private KeySyntax.Parsed[] ParseBinding(string text)
    {
        if (!HasAddon(Addon.DefaultKeys) && !(HasAddon(Addon.Emacs) &&
            KeySyntax.IsEmacsChord(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))))
            throw new InvalidOperationException("Install the default key parser before registering text bindings.");

        string? mod = null;
        if (HasAddon(Addon.Mod))
        {
            KeymapHostMetadata metadata = host.Metadata;
            KeymapModifiers primary = metadata.PrimaryModifier;
            if (primary is not (KeymapModifiers.Control or KeymapModifiers.Super) || metadata.GetCapability(primary) == KeymapCapability.Unsupported)
                primary = metadata.GetCapability(KeymapModifiers.Control) == KeymapCapability.Unsupported ? KeymapModifiers.Super : KeymapModifiers.Control;
            mod = primary == KeymapModifiers.Super ? "super" : "ctrl";
        }
        return KeySyntax.Parse(text, HasAddon(Addon.Comma), HasAddon(Addon.Emacs), mod);
    }

    public IDisposable RegisterLeader(KeyStroke trigger, string name = "leader")
    {
        VerifyStructure();
        if (string.IsNullOrEmpty(trigger.Name)) throw new ArgumentException("A leader requires a valid stroke.", nameof(trigger));
        name = KeySyntax.TokenName(name);
        if (!leaders.TryAdd(name, trigger)) throw new ArgumentException($"The token '{name}' is already registered.", nameof(name));
        RefreshBindings(layer => layer.UsesToken(name));
        return new Subscription(() =>
        {
            if (disposed) return;
            VerifyStructure();
            leaders.Remove(name);
            RefreshBindings(layer => layer.UsesToken(name));
        });
    }

    public IDisposable RegisterTimedLeader(KeyStroke trigger, TimeSpan? timeout = null, string name = "leader",
        Action? onArm = null, Action? onDisarm = null)
    {
        TimeSpan interval = timeout ?? TimeSpan.FromMilliseconds(1500);
        ValidateTimerInterval(interval, nameof(timeout));
        IDisposable token = RegisterLeader(trigger, name);
        if (disposed) return token;
        LeaderTimer timer = new(this, trigger, interval, onArm, onDisarm);
        leaderTimers.Add(timer);
        timer.Sync(pending?.Sequence);
        return new Subscription(() =>
        {
            if (disposed) return;
            VerifyStructure();
            leaderTimers.Remove(timer);
            timer.Sync(null);
            token.Dispose();
        });
    }

    /// <summary>Waits for a continuation of an ambiguous sequence, then executes the held exact binding.</summary>
    public IDisposable RegisterNeovimDisambiguation(TimeSpan? timeout = null)
    {
        VerifyStructure();
        if (neovimTimeout is not null) throw new InvalidOperationException("A Neovim ambiguity policy is already registered.");
        TimeSpan interval = timeout ?? TimeSpan.FromMilliseconds(300);
        ValidateTimerInterval(interval, nameof(timeout));
        bool alreadySupported = SupportsAmbiguity;
        neovimTimeout = interval;
        if (!alreadySupported) RefreshBindings(static layer => layer.HasAmbiguity);
        return new Subscription(() =>
        {
            if (disposed) return;
            VerifyStructure();
            using Batch batch = BeginBatch();
            neovimTimeout = null;
            if (deferred is not null) ChangePending(null, trace: true);
            if (!SupportsAmbiguity) RefreshBindings(static layer => layer.HasAmbiguity);
        });
    }

    private TimeSpan? AmbiguityTimeout => neovimTimeout ?? options.AmbiguityTimeout;
    private bool SupportsAmbiguity => AmbiguityTimeout is not null || options.ResolveAmbiguity is not null;

    private static void ValidateTimerInterval(TimeSpan timeout, string parameter)
    {
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(parameter, "The timeout must be a positive timer interval.");
    }

    private sealed class LeaderTimer(Keymap<TTarget, TEvent> map, KeyStroke trigger, TimeSpan timeout, Action? onArm, Action? onDisarm)
    {
        private KeySequence? sequence;
        private long started;
        private ITimer? timer;

        internal void Sync(KeySequence? next)
        {
            if (next is not null && next[0] != trigger) next = null;
            if (ReferenceEquals(sequence, next)) return;
            bool wasArmed = sequence is not null;
            sequence = next;
            if (timer is { } previous) map.Release(previous);
            timer = null;
            if (next is not null)
            {
                started = map.options.TimeProvider.GetTimestamp();
                try
                {
                    ITimer scheduled = map.options.TimeProvider.CreateTimer(_ => map.OnOwner(() => Expire(next)), null, timeout, Timeout.InfiniteTimeSpan);
                    if (ReferenceEquals(sequence, next)) timer = scheduled;
                    else map.Release(scheduled);
                }
                catch (Exception error) { map.Report("leader-timer", "The leader timer could not be started.", error); }
            }
            if (ReferenceEquals(sequence, next) && wasArmed != (next is not null))
            {
                try { (next is null ? onDisarm : onArm)?.Invoke(); }
                catch (Exception error) { map.Report("leader-listener", "A timed leader listener failed.", error); }
            }
        }

        internal TimeSpan? Remaining(KeySequence expected, long now) => ReferenceEquals(expected, sequence)
            ? timeout - map.options.TimeProvider.GetElapsedTime(started, now) : null;

        private void Expire(KeySequence expected)
        {
            if (!ReferenceEquals(expected, sequence) || !ReferenceEquals(map.pending?.Sequence, sequence) ||
                map.DispatchInterrupted(fromInput: true)) return;
            map.ExpireDuePending();
            if (Remaining(expected, map.options.TimeProvider.GetTimestamp()) is { } remaining)
            {
                try { timer?.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, Timeout.InfiniteTimeSpan); }
                catch (Exception error) { map.Report("leader-timer", "The leader timer could not be rearmed.", error); }
            }
        }
    }

    private enum FieldKind { Layer, Binding, Command }

    private bool CompileAddonField(FieldKind kind, string name, object? value, KeymapFieldContext context)
    {
        if (name == "enabled" && kind != FieldKind.Binding && HasAddon(Addon.Enabled))
        {
            switch (value)
            {
                case true: break;
                case false: context.ActiveWhen(static _ => false); break;
                case Func<bool> predicate: context.ActiveWhen(_ => predicate()); break;
                case IReactiveKeymapMatcher reactive: context.ActiveWhen(reactive); break;
                default: throw new ArgumentException("Enabled expects a Boolean, Func<bool> or IReactiveKeymapMatcher.");
            }
            return true;
        }

        if (HasAddon(Addon.Metadata) && (kind == FieldKind.Binding && name is "desc" or "group" ||
                                       kind == FieldKind.Command && name is "desc" or "title" or "category"))
        {
            if (value is not string text || string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Metadata requires non-empty text.");
            context.Attribute(name, text.Trim());
            return true;
        }

        return kind == FieldKind.Layer && name == "aliases" && HasAddon(Addon.Aliases);
    }

    private IReadOnlyDictionary<string, string>? CompileAliases(IReadOnlyDictionary<string, object?>? fields)
    {
        if (!HasAddon(Addon.Aliases) || fields is null || !fields.TryGetValue("aliases", out object? value)) return null;
        if (value is not IReadOnlyDictionary<string, string> aliases) throw new ArgumentException("Aliases require a dictionary of key names.");
        return aliases.ToDictionary(entry => NormalizeKeyName(entry.Key).ToLowerInvariant(),
            entry => KeySyntax.CanonicalName(NormalizeKeyName(entry.Value)), StringComparer.Ordinal);

        static string NormalizeKeyName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("An alias requires two non-empty key names.");
            return name.Trim();
        }
    }
}
