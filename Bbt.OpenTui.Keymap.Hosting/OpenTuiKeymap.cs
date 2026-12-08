using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Binding = Bbt.OpenTui.Keymap.KeymapBinding<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Keymap.Hosting.OpenTuiKeymapEvent>;
using Command = Bbt.OpenTui.Keymap.KeymapCommand<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Keymap.Hosting.OpenTuiKeymapEvent>;

namespace Bbt.OpenTui.Keymap.Hosting;

public sealed record EditBufferCommandOptions
{
    public string Category { get; init; } = "Text Editing";
    public string Group { get; init; } = "Text Editing";
    public bool IncludeFineGroup { get; init; }
    public IReadOnlyDictionary<TextareaAction, string>? CommandNames { get; init; }
    public IReadOnlyDictionary<TextareaAction, string>? Descriptions { get; init; }
}

/// <summary>The default keymap and editor integrations for one active renderer. Create, register and dispose on its owner.</summary>
public sealed class OpenTuiKeymap : IDisposable
{
    private readonly CliRenderer renderer;
    private readonly OpenTuiKeymapHost host;

    public OpenTuiKeymap(CliRenderer renderer, KeymapOptions? options = null, bool baseLayoutFallback = false)
    {
        host = new(renderer, baseLayoutFallback);
        this.renderer = renderer;
        Keymap = new(host, options ?? new() { TimeProvider = renderer.OwnerClock });
        Keymap.RegisterDefaultKeys();
        Keymap.RegisterEnabledFields();
        Keymap.RegisterMetadataFields();
        Keymap.RegisterBindingField<string>("fineGroup", (value, context) => context.Attribute("fineGroup", RequireText(value, "fineGroup")));
    }

    public Keymap<Renderable, OpenTuiKeymapEvent> Keymap { get; }

    /// <summary>Registers programmatic editing and shortcut commands for the current focused edit buffer.</summary>
    public IDisposable RegisterEditBufferCommands(EditBufferCommandOptions? options = null, int priority = 0)
    {
        EditBindings setup = new(options);
        return Keymap.RegisterLayer(new() { Commands = MakeCommands(setup, null), Priority = priority });
    }

    /// <summary>Lets the keymap own the mapped shortcuts of one textarea, retaining the widget's typing and paste.</summary>
    public IDisposable RegisterTextarea(TextareaRenderable textarea, IReadOnlyList<Binding>? overrides = null,
        EditBufferCommandOptions? options = null, int priority = 0)
    {
        renderer.VerifyAccess();
        ArgumentNullException.ThrowIfNull(textarea);
        if (textarea is InputRenderable || host.IsTargetDestroyed(textarea))
            throw new ArgumentException("A live multiline textarea from this renderer is required.", nameof(textarea));
        EditBindings setup = new(options);
        IReadOnlyList<Binding> bindings = MakeBindings(setup, textarea.KeyMap, overrides);
        OwnerSubscription suspension = new(textarea.SuspendKeyMappings());
        try
        {
            return Keymap.RegisterLayer(new()
            {
                Target = textarea, TargetMode = KeymapTargetMode.Focus, Priority = priority,
                Bindings = bindings, Commands = MakeCommands(setup, textarea),
            }, suspension);
        }
        catch
        {
            suspension.Dispose();
            throw;
        }
    }

    /// <summary>Returns standard shortcuts, or a snapshot of an effective widget map, after any overrides.</summary>
    public static IReadOnlyList<Binding> CreateTextareaBindings(IReadOnlyList<Binding>? overrides = null,
        EditBufferCommandOptions? options = null, KeyBindingMap<TextareaAction>? keyMap = null) =>
        MakeBindings(new(options), keyMap ?? TextareaRenderable.DefaultKeyMap, overrides);

    private static IReadOnlyList<Binding> MakeBindings(EditBindings setup, KeyBindingMap<TextareaAction> keyMap, IReadOnlyList<Binding>? overrides)
    {
        List<Binding> bindings = overrides is null ? [] : [.. overrides];
        foreach (KeyBinding<TextareaAction> binding in keyMap.Bindings)
        {
            EditorCommand entry = setup.Commands[binding.Action];
            Dictionary<string, object?> fields = new() { ["desc"] = entry.Description, ["group"] = setup.Group };
            if (setup.IncludeFineGroup) fields.Add("fineGroup", entry.FineGroup);
            string canonical = keyMap.Canonical(binding.Key);
            // The widget uses one alias lookup on binding names and on events. Enumerate the same
            // accepted names at registration so explicit keypad bindings elsewhere remain exact.
            foreach (string alias in keyMap.Aliases.Keys.Append(canonical).Distinct(StringComparer.Ordinal))
            {
                if (keyMap.Canonical(alias) != canonical) continue;
                bindings.Add(new(new(new KeyStroke(alias, (KeymapModifiers)binding.Modifiers)), entry.Name)
                {
                    Fields = fields.AsReadOnly(),
                });
            }
        }
        return bindings.AsReadOnly();
    }

    private Command[] MakeCommands(EditBindings setup, TextareaRenderable? target) => setup.Commands.Select(pair =>
        new Command(pair.Value.Name, context =>
        {
            if (host.Focused is not EditBufferRenderable editor || target is not null && !ReferenceEquals(target, editor)) return CommandStatus.Rejected;
            if (!context.Event.IsSynthetic && (!ReferenceEquals(context.Event.Original.Target, editor) || editor.Traits.Suspend))
                return CommandStatus.Rejected;
            return editor.PerformEditingAction(pair.Key) ? CommandStatus.Handled : CommandStatus.Rejected;
        })
        {
            Fields = new Dictionary<string, object?> { ["desc"] = pair.Value.Description, ["category"] = setup.Category },
        }).ToArray();

    public void Dispose() => Keymap.Dispose();

    private sealed record EditorCommand(string Name, string Description, string FineGroup);

    private sealed class EditBindings
    {
        internal string Category { get; }
        internal string Group { get; }
        internal bool IncludeFineGroup { get; }
        internal Dictionary<TextareaAction, EditorCommand> Commands { get; } = new(DefaultCommands);

        internal EditBindings(EditBufferCommandOptions? options)
        {
            options ??= new();
            Category = RequireText(options.Category, nameof(options.Category));
            Group = RequireText(options.Group, nameof(options.Group));
            IncludeFineGroup = options.IncludeFineGroup;
            foreach ((TextareaAction action, string name) in options.CommandNames ?? new Dictionary<TextareaAction, string>())
            {
                string normalized = RequireText(name, nameof(options.CommandNames));
                if (!Commands.TryGetValue(action, out EditorCommand? command) || normalized.Any(char.IsWhiteSpace))
                    throw new ArgumentException("A command-name override requires a valid action and a name without whitespace.", nameof(options));
                Commands[action] = command with { Name = normalized };
            }
            foreach ((TextareaAction action, string description) in options.Descriptions ?? new Dictionary<TextareaAction, string>())
            {
                if (!Commands.TryGetValue(action, out EditorCommand? command))
                    throw new ArgumentException("A description override requires a valid action.", nameof(options));
                Commands[action] = command with { Description = RequireText(description, nameof(options.Descriptions)) };
            }
            if (Commands.Values.Select(command => command.Name).Distinct(StringComparer.Ordinal).Count() != Commands.Count)
                throw new ArgumentException("Each editing action requires a distinct command name.", nameof(options));
        }
    }

    private static string RequireText(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        return value.Trim();
    }

    private static readonly Dictionary<TextareaAction, EditorCommand> DefaultCommands = new()
    {
        [TextareaAction.MoveLeft] = new("input.move.left", "Cursor left", "Cursor"),
        [TextareaAction.MoveRight] = new("input.move.right", "Cursor right", "Cursor"),
        [TextareaAction.MoveUp] = new("input.move.up", "Cursor up", "Cursor"),
        [TextareaAction.MoveDown] = new("input.move.down", "Cursor down", "Cursor"),
        [TextareaAction.SelectLeft] = new("input.select.left", "Select left", "Selection"),
        [TextareaAction.SelectRight] = new("input.select.right", "Select right", "Selection"),
        [TextareaAction.SelectUp] = new("input.select.up", "Select up", "Selection"),
        [TextareaAction.SelectDown] = new("input.select.down", "Select down", "Selection"),
        [TextareaAction.LineHome] = new("input.line.home", "Line start", "Cursor"),
        [TextareaAction.LineEnd] = new("input.line.end", "Line end", "Cursor"),
        [TextareaAction.SelectLineHome] = new("input.select.line.home", "Select to line start", "Selection"),
        [TextareaAction.SelectLineEnd] = new("input.select.line.end", "Select to line end", "Selection"),
        [TextareaAction.VisualLineHome] = new("input.visual.line.home", "Visual line start", "Cursor"),
        [TextareaAction.VisualLineEnd] = new("input.visual.line.end", "Visual line end", "Cursor"),
        [TextareaAction.SelectVisualLineHome] = new("input.select.visual.line.home", "Select to visual line start", "Selection"),
        [TextareaAction.SelectVisualLineEnd] = new("input.select.visual.line.end", "Select to visual line end", "Selection"),
        [TextareaAction.BufferHome] = new("input.buffer.home", "Buffer start", "Cursor"),
        [TextareaAction.BufferEnd] = new("input.buffer.end", "Buffer end", "Cursor"),
        [TextareaAction.SelectBufferHome] = new("input.select.buffer.home", "Select to buffer start", "Selection"),
        [TextareaAction.SelectBufferEnd] = new("input.select.buffer.end", "Select to buffer end", "Selection"),
        [TextareaAction.DeleteLine] = new("input.delete.line", "Delete line", "Delete"),
        [TextareaAction.DeleteToLineEnd] = new("input.delete.to.line.end", "Delete to line end", "Delete"),
        [TextareaAction.DeleteToLineStart] = new("input.delete.to.line.start", "Delete to line start", "Delete"),
        [TextareaAction.Backspace] = new("input.backspace", "Delete backward", "Delete"),
        [TextareaAction.Delete] = new("input.delete", "Delete forward", "Delete"),
        [TextareaAction.Newline] = new("input.newline", "New line", "Insert"),
        [TextareaAction.Undo] = new("input.undo", "Undo", "History"),
        [TextareaAction.Redo] = new("input.redo", "Redo", "History"),
        [TextareaAction.WordForward] = new("input.word.forward", "Next word", "Cursor"),
        [TextareaAction.WordBackward] = new("input.word.backward", "Previous word", "Cursor"),
        [TextareaAction.SelectWordForward] = new("input.select.word.forward", "Select next word", "Selection"),
        [TextareaAction.SelectWordBackward] = new("input.select.word.backward", "Select previous word", "Selection"),
        [TextareaAction.DeleteWordForward] = new("input.delete.word.forward", "Delete next word", "Delete"),
        [TextareaAction.DeleteWordBackward] = new("input.delete.word.backward", "Delete previous word", "Delete"),
        [TextareaAction.SelectAll] = new("input.select.all", "Select all", "Selection"),
        [TextareaAction.Submit] = new("input.submit", "Submit", "Submit"),
    };
}
