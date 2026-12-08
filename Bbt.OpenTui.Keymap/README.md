# Bbt.OpenTui.Keymap

Add `Bbt.OpenTui.Keymap` **0.2.0** to a .NET 10 project for layered shortcuts,
multi-stroke sequences, and a command catalog. It has no managed package or
native dependencies. The contract follows the [OpenTUI 0.8.4 keymap core][pin].

## Standalone example

This console example uses the host contract directly. It reports one key at a
time and runs a command when `gg` completes. It also runs from the packed NuGet
package in the package verifier.

<!-- package-verifier-sample -->
```csharp
using Bbt.OpenTui.Keymap;

ExampleHost host = new();
using Keymap<object, ExampleKey> keymap = new(host);
int count = 0;
using IDisposable layer = keymap.RegisterLayer(new()
{
    Commands = [new("editor.top", _ => { count++; return CommandStatus.Handled; }) { Namespace = "editor" }],
    Bindings = [new(KeySequence.Literal("gg"), "editor.top")],
});
if (!host.Press("g").PropagationStopped || keymap.PendingSequence?.ToString() != "g" || count != 0)
    throw new InvalidOperationException("Expected a consumed prefix.");
host.Press("g");
if (count != 1 || keymap.PendingSequence is not null || keymap.GetCommands(new() { Namespaces = ["editor"] }).Count != 1)
    throw new InvalidOperationException("Expected the completed editor command.");
Console.WriteLine("OK");

sealed class ExampleHost : IKeymapHost<object, ExampleKey>
{
    private readonly int owner = Environment.CurrentManagedThreadId;
    private event Action<ExampleKey>? Input;
    public object Root { get; } = new();
    public object? Focused => null;
    public object? GetParent(object target) => null;
    public bool IsTargetDestroyed(object target) => false;
    public bool CheckAccess() => Environment.CurrentManagedThreadId == owner;
    public bool TryPost(Action action) => false; // This example has neither asynchronous producers nor timers.
    public ExampleKey CreateCommandEvent() => new("command");
    public IDisposable SubscribeFocusChanged(Action listener) => new Subscription(() => { });
    public IDisposable SubscribeInput(Action<ExampleKey> listener)
    {
        Input += listener;
        return new Subscription(() => Input -= listener);
    }

    public ExampleKey Press(string name)
    {
        ExampleKey key = new(name);
        Input?.Invoke(key);
        return key;
    }

    private sealed class Subscription(Action release) : IDisposable { public void Dispose() => release(); }
}

sealed class ExampleKey(string name) : IKeymapEvent
{
    public KeyStroke Stroke { get; } = new(name);
    public KeymapEventKind Kind => KeymapEventKind.Press;
    public bool PropagationStopped { get; private set; }
    public bool DefaultPrevented { get; private set; }
    public void StopPropagation() => PropagationStopped = true;
    public void PreventDefault() => DefaultPrevented = true;
}
```

## Host and widgets

Construct and dispose the keymap on the host's owner. Deliver normalized input
there, before the focused widget gets its turn. Supply the original event via
an `IKeymapEvent` wrapper whose cancellation methods forward to that event;
copying the event loses the cancellation flags. `Focused` and `GetParent`
read the actual tree and need no separate focus or layout model. Notify the
engine when focus changes, including blur to no focus. Use stable reference
identity for targets. Hosts can notify the keymap of target/host destruction;
without those hooks the application owns the registrations and engine lifetime.
Only `TryPost` and `CheckAccess` need to be safe from producer threads. Schedule
timer and reactive work via `TryPost` in a normal owner mutation turn; an
implementation must not invoke the action on the producer thread.

For `CliRenderer`, use [`Bbt.OpenTui.Keymap.Hosting`](../Bbt.OpenTui.Keymap.Hosting/README.md).
The `keymap-core` sandbox demo uses its production host for scoped commands,
textarea editing, and a visible pending sequence. Other hosts can implement
`IKeymapHost` using the example above.

Widgets continue to use `Bbt.OpenTui.Input.KeyBindingMap<TAction>` for their
own one-chord defaults and overrides. Put an application shortcut in a layer
and call a widget's public action (e.g. `input.InsertText`, `input.Submit`,
or `select.SelectCurrent`) from its handler. `PreventDefault` consumes the
matched event in the host so the widget won't apply its own action to it too.
Set it to `false` when both the application and the widget should see the key.
Unmatched keys continue through the renderer's normal input route.

## Matching and command rules

- A targetless layer is global. A targeted layer defaults to focus-within;
  `KeymapTargetMode.Focus` requires exact focus. When nothing has focus, only
  global and root focus-within layers apply. Precedence is descending priority,
  then newer registration, then binding source order. Direct strokes take
  precedence over fallback strokes supplied by the host, across layers.
- Use explicit `KeyStroke` values for named keys and modifiers (e.g.
  `new KeyStroke("s", KeymapModifiers.Control)`). `KeySequence.Literal("gg")`
  just converts Unicode scalars to unmodified strokes. A release binding has
  exactly one stroke; it doesn't appear in the next-press hints.
- `RunCommand` ignores activation; `DispatchCommand` and named key bindings
  use active command chains. Return `CommandStatus.Rejected` to try the next
  candidate. A named invocation selects eligible commands and resolves its
  fallback before calling a handler, using the same data snapshot for
  selection and execution. It skips candidates whose layer or target has been
  destroyed since selection. Resolvers should be side-effect-free: they can be
  called even when a registered command will handle the invocation. Changes
  from a handler still affect later bindings that fall through. `Fallthrough`
  continues keymap dispatch after a handled binding independently of
  `PreventDefault`. On release, remaining bindings for the direct stroke run
  in layer and source order. The host's fallback strokes are tried if no
  direct binding stops dispatch. Callbacks are synchronous; dispatch
  subsequent async results back to the owner yourself.
- The catalog reports either all registered commands in registration order,
  all active candidates in precedence order, or just the first active command
  for each name (`Reachable`, the default). Search is a case-insensitive
  substring (command name by default); `SearchIn` selects fields. Searchable
  values are strings, booleans, and numbers (formatted with invariant culture),
  including individual members of nested arrays. Search does not join array
  members, stringify arbitrary objects, or walk non-array collections.
  `Namespaces` filters exact namespace labels, and `Filter` accepts a typed
  predicate. `GetCommandEntries` applies the query before attaching bindings.
- `RegisterLayerField<T>`, `RegisterBindingField<T>`, and `RegisterCommandField<T>`
  compile custom fields into `Require`, `ActiveWhen`, and `Attribute` calls.
  Install the schema before registering layers. Requirements compare .NET
  values and strings by value and other objects by reference. Compilers may
  repeat a requirement or attribute with an equal value. Conflicting values
  diagnose and skip that definition (a layer, binding, or command). `SetData`
  retains null as a value; `RemoveData` removes the entry. Data snapshots are
  read-only at the top level. Matchers should be side-effect-free. A matcher
  implementing `IReactiveKeymapMatcher` may raise `Changed` from any thread;
  the keymap revalidates on the owner and releases the subscription when the
  layer goes away. Reactive fields require registration in a layer. A command
  returned by a fallback resolver can use `Require` with runtime data or a
  plain predicate, but a reactive matcher on that transient command produces a
  resolver diagnostic.

## Sequences and observation

`GetActiveKeys()` describes reachable next press keys; `PendingSequence`
changes synchronously. `StateChanged` batches derived-state notifications.
`InterceptBefore` and `InterceptAfter` use descending priority and then
subscription order. A before listener can cancel keymap dispatch by stopping
propagation; after listeners receive one outcome for the input event and can
still consume it. `Dispatched` traces individual bindings and sequence changes.
Avoid changing registrations from dispatch, compiler, or query callbacks;
runtime data and pending state can change during dispatch.

Prefixes consume the original event while waiting. A continuation miss clears
the prefix and may reach the focused widget, but is not retried as a new
keymap stroke. Focus changes, layer removal, and failed runtime conditions
invalidate pending branches. An interceptor can call `ClearPendingSequence`
or `PopPendingSequence` for Escape or Backspace handling.

To allow both `g` and `gg` in one layer, use
`new KeymapOptions { AmbiguityTimeout = TimeSpan.FromMilliseconds(300) }`.
The second `g` before the deadline runs `gg`; expiry runs the exact `g`
binding on the owner. Any new press before expiry, focus change, pending edit,
or invalidation of captured branches cancels the old timeout. A release does
not interrupt a pending press sequence. If the exact binding declines, lower
layers can still match the same sequence or keep a continuation pending.
The default (no timeout or resolver)
keeps the earlier valid binding and diagnoses a conflicting later one.
`ResolveAmbiguity` can instead select an immediate exact match, keep waiting
for a continuation, clear the prefix, or use the configured timeout. For
deterministic tests, set `TimeProvider = test.Clock` and drive
`test.AdvanceAsync(...)` on the shared test renderer; no sleep is needed.

## Addons

Install parser and field addons before registering the layers that use them.
They affect subsequent compilation; disposing them preserves already compiled
bindings and fields. Each of these registrations returns an `IDisposable`.

| API | Behavior |
| --- | --- |
| `RegisterDefaultKeys()` | Use `KeymapBinding<TTarget,TEvent>.FromText(...)` for named keys, modifiers (`ctrl+shift+s`), compact sequences (`gg`, `f2left`), and `<leader>` tokens. Use `space`, `lt`, `gt`, `plus`, or `comma` to make literal symbols explicit. `Sequence` is present for bindings constructed from a typed `KeySequence`; `Expression` is present for text bindings. `BindingInfo` always exposes a compiled sequence, plus its optional source `Display`. |
| `RegisterEmacsBindings()` | Parse whitespace-delimited chords such as `ctrl+x ctrl+s`. |
| `RegisterCommaBindings()` | Expand `f1, f2` into alternatives; empty entries are invalid. Use `comma` for a literal comma. |
| `RegisterModBindings()` | Use the host's primary Control or Super modifier unless unsupported. Fallback is Control, or Super when the host explicitly reports Control unsupported. |
| `RegisterLeader(trigger, name)` | Register an angle-bracket token backed by a `KeyStroke`; the name defaults to `leader`. Layers with unresolved tokens are retained and recompiled when the token is added or removed. |
| `RegisterTimedLeader(...)` | Add a leader whose pending sequence expires after 1500 ms by default. Its timer restarts as the pending sequence advances. `onArm` and `onDisarm` run on the owner, including on cleanup of an armed leader. |
| `RegisterAliasesField()` | A layer's `aliases` dictionary maps a single stroke's key name to an additional key name. Alias destinations use the default parser's canonical names. The original binding and modifiers remain; longer sequences aren't expanded. |
| `RegisterEnabledFields()` | The `enabled` field applies to layers and commands. Accepts `bool`, `Func<bool>`, or `IReactiveKeymapMatcher`. |
| `RegisterMetadataFields()` | Compile trimmed non-empty `desc` and `group` for bindings, and `title`, `desc`, and `category` for commands. Normalized values are in `Attributes`; command `Fields` retain the original values. |
| `RegisterExCommands()` | Register `:name` commands or commands in namespace `excommands`. Optional command fields are `aliases` (a list of names) and `nargs` (`"0"`, `"1"`, `"?"`, `"*"` or `"+"`). Invoke with `DispatchCommand(":name args")`, `RunCommand`, or a named binding. Arguments split on whitespace; `ExCommandPayload` carries `Raw`, `Args`, and the caller's `Payload`. Invalid arity returns `InvalidArguments`. |
| `RegisterNeovimDisambiguation()` | Use the owner's timer to wait for an ambiguous exact binding's continuation (300 ms by default). Removing the addon cancels its deferred match and restores the configured ambiguity policy. |
| `RegisterDeadBindingWarnings()`, `RegisterUnresolvedCommandWarnings()` | Emit compile-time diagnostics for bindings without an action/continuation or with a command unknown to the catalog and its resolvers. These are advisory and are not emitted to the console. |

`GetGraphSnapshot()` captures ordered layers, command candidates, press/release
tries, compiled and unresolved bindings, active next keys, and the captured
pending path. Bindings and commands distinguish inactive conditions, missing or
unavailable commands, and static shadowing (including a non-fallthrough exact
binding that blocks a lower layer's continuation). The snapshot treats visible
commands as handled and shows both paths of an ambiguous match without calling
application policy. An explicit `KeymapFocus<TTarget>` projects another focus
without changing the host. It retains the pending path when it names the current
focus. `includeTargets: false` omits the focus and layer target references.
`Diagnostic` reports problems, with binding and layer information on the
optional binding warnings.

If both a leader and an ambiguity timeout apply to one pending sequence, the
earlier deadline takes effect (the leader clears the sequence on a tie).

## Deliberate differences from the pin

- The bare core takes typed canonical strokes and uses the host's event
  normalization. The text parser is opt-in and uses Unicode scalars, canonical
  managed `enter`/`escape` and punctuation names, and distinct `Alt` and `Meta`
  modifiers. Uppercase spellings normalize to lowercase; specify `shift+` when
  required. Leader triggers are typed single strokes, not key lookup arrays.
  Emacs support is spaced chords only, not the full Emacs grammar.
- Dynamic `{pattern}` captures, custom parser/expander/transformer registrations,
  arbitrary layer analyzers, and the upstream `bindingOverrides` field are not
  included. Use typed bindings or order overrides first in the layer. Escape
  and Backspace pending edits can be implemented with `InterceptBefore`,
  `ClearPendingSequence`, and `PopPendingSequence`. Snapshots are typed .NET
  projections, without the upstream graph schema or formatting helpers.
- The timing primitive is `TimeProvider` with an optional synchronous decision
  callback and one-shot timeout, rather than upstream's async resolver/sleep
  protocol. Interceptors work with normalized key events. Hosts supply platform
  metadata and can supply ordered fallbacks for normalized strokes.
- The .NET API uses immutable projections, typed statuses and `IDisposable`.
  It doesn't preserve mutable JavaScript command objects or support layer
  slot replacement, framework bindings, resource acquisition, or async command
  return values. Disposing clears registrations; previously returned query
  snapshots can still be read. Argument contract errors can throw; invalid
  compiled entries and callback failures report through `Diagnostic`.
- For named invocations, fallback selection shares the initial eligibility
  snapshot with the registered chain. The pin can defer invoking a programmatic
  resolver until after the registered chain declines. A failed resolver
  reports a diagnostic if fallback is needed and yields `CommandStatus.Error`
  for programmatic dispatch without consuming keyboard input by itself.

[pin]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/keymap/core.mdx
