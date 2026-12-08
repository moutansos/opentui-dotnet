namespace Bbt.OpenTui.Keymap;

/// <summary>Whitespace-delimited arguments passed to an ex command, with the caller's optional payload.</summary>
public sealed record ExCommandPayload(string Raw, IReadOnlyList<string> Args, object? Payload);

public sealed partial class Keymap<TTarget, TEvent>
{
    private readonly record struct CommandInput(string Name, string Raw, IReadOnlyList<string>? Args = null)
    {
        internal object? WrapPayload(object? payload) => Args is null ? payload : new ExCommandPayload(Raw, Args, payload);
    }

    private CommandInput ParseCommandInput(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string trimmed = name.Trim();
        if (HasAddon(Addon.Ex) && trimmed.StartsWith(':'))
        {
            string[] words = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words[0] == ":") throw new ArgumentException("An ex command requires a name.", nameof(name));
            return new(words[0], trimmed, Array.AsReadOnly(words[1..]));
        }
        string normalized = NormalizeName(trimmed);
        return new(normalized, normalized);
    }

    private KeymapCommand<TTarget, TEvent>[] ExpandExCommand(KeymapCommand<TTarget, TEvent> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Handler);
        if (!HasAddon(Addon.Ex) || !(command.Name.TrimStart().StartsWith(':') || command.Namespace == "excommands")) return [command];

        IReadOnlyDictionary<string, object?> fields = command.Fields ?? EmptyData;
        string[] names = [NormalizeExName(command.Name)];
        if (fields.TryGetValue("aliases", out object? rawAliases))
        {
            if (rawAliases is not IReadOnlyList<string> aliases) throw new ArgumentException("Ex aliases require a list of command names.");
            names = [.. names, .. aliases.Select(NormalizeExName)];
        }

        string? nargs = null;
        if (fields.TryGetValue("nargs", out object? rawNargs))
        {
            if (rawNargs is not ("0" or "1" or "?" or "*" or "+")) throw new ArgumentException("Ex nargs must be '0', '1', '?', '*' or '+'.");
            nargs = (string)rawNargs;
        }

        CommandStatus Invoke(CommandContext<TTarget, TEvent> context)
        {
            ExCommandPayload payload = context.Payload as ExCommandPayload ?? new((string?)context.Input ?? command.Name, [], context.Payload);
            bool valid = nargs switch
            {
                "0" => payload.Args.Count == 0,
                "1" => payload.Args.Count == 1,
                "?" => payload.Args.Count <= 1,
                "+" => payload.Args.Count > 0,
                _ => true,
            };
            return valid ? command.Handler(context with { Payload = payload }) : CommandStatus.InvalidArguments;
        }

        return names.Distinct(StringComparer.Ordinal).Select(name => command with { Name = name, Namespace = "excommands", Handler = Invoke }).ToArray();
    }

    private static string NormalizeExName(string name)
    {
        string normalized = NormalizeName(name);
        if (normalized == ":") throw new ArgumentException("An ex command requires a name.", nameof(name));
        return normalized.StartsWith(':') ? normalized : ":" + normalized;
    }
}
