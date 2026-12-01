using System.Buffers.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui;

public sealed partial class CliRenderer
{
    private const int DefaultPaletteSize = 16, MaxPaletteSize = 256;
    private static readonly Version TmuxDirectPaletteVersion = new(3, 6);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PaletteQuietTime = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan PaletteTimeout = TimeSpan.FromSeconds(5);
    private readonly TaskCompletionSource<ThemeMode?> themeReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly OwnerTimer paletteTimer = new(), themeTimer = new(), pixelTimer = new();
    private int themeMode, paletteDetectionStatus;
    private Color? reportedForeground, reportedBackground;
    private TerminalPalette? paletteCache;
    private PaletteProbe? paletteProbe;
    private uint paletteEpoch;
    private bool startupThemeOutstanding, themeRequested, themeOutstanding, pixelRequested, pixelOutstanding, pixelExpired;
    private ulong? queriesBlockedAt;
    private PixelResolution? resolution;

    public PaletteDetectionStatus PaletteDetectionStatus => (PaletteDetectionStatus)Volatile.Read(ref paletteDetectionStatus);
    public ThemeMode? ThemeMode
    {
        get { int mode = Volatile.Read(ref themeMode); return mode == 0 ? null : (ThemeMode)mode; }
    }
    public PixelResolution? Resolution => Volatile.Read(ref resolution);

    /// <summary>Delivers a changed background-derived theme on the Context owner, including the first known theme.</summary>
    public event EventHandler<ThemeMode>? ThemeModeChanged;

    /// <summary>Waits for the first known theme, or returns null on timeout or shutdown before detection.</summary>
    public async Task<ThemeMode?> WaitForThemeModeAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        TimeSpan wait = timeout ?? TimeSpan.FromSeconds(1);
        if (wait != Timeout.InfiniteTimeSpan && (wait < TimeSpan.Zero || wait.TotalMilliseconds > uint.MaxValue - 1))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        cancellationToken.ThrowIfCancellationRequested();
        if (ThemeMode is { } mode) return mode;
        try { return await themeReady.Task.WaitAsync(wait, options.TimeProvider, cancellationToken).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }
    }

    /// <summary>Reads up to 256 indexed colors and the supported special colors from an active terminal run.
    /// Concurrent callers share detection; cancellation only stops this caller's wait.</summary>
    public async Task<TerminalPalette> GetPaletteAsync(int size = DefaultPaletteSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxPaletteSize);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
        CancellationToken wait = waiting.Token;
        while (true)
        {
            wait.ThrowIfCancellationRequested();
            Task<TerminalPalette?>? pending = null;
            await InvokeAsync(() =>
            {
                wait.ThrowIfCancellationRequested();
                if (!terminalSetupRequested || inputPaused || Context.Session.TerminalState is not (TerminalState.SettingUp or TerminalState.Active))
                    throw new InvalidOperationException("Palette detection requires a terminal run with active input.");
                pending = paletteCache is { } cached && cached.Palette.Count >= size
                    ? Task.FromResult<TerminalPalette?>(cached) : RequestPalette(size).Completion.Task;
            }).WaitAsync(wait).ConfigureAwait(false);
            if (await pending!.WaitAsync(wait).ConfigureAwait(false) is { } observed)
                return observed.ForSize(size);
            // A scheme change superseded the shared sweep; join its replacement.
        }
    }

    private PaletteProbe RequestPalette(int size)
    {
        PaletteProbe probe = paletteProbe ??= new();
        if (!probe.Superseded && size > probe.Size)
        {
            probe.Size = size;
            paletteTimer.Cancel();
            PublishPaletteStatus();
            QueueOutputPulse();
        }
        return probe;
    }

    private void PublishPaletteStatus() => Volatile.Write(ref paletteDetectionStatus, (int)(paletteProbe is not null
        ? PaletteDetectionStatus.Detecting : paletteCache is not null ? PaletteDetectionStatus.Cached : PaletteDetectionStatus.Idle));

    private void InvalidatePalette()
    {
        paletteCache = null;
        PublishPaletteStatus();
        QueueOutputPulse();
    }

    private void PumpTerminalServices()
    {
        NativeSession session = Context.Session;
        if (!terminalSetupRequested || !initialStarted || inputPaused || terminalControls.Count != 0 ||
            session.TerminalState != TerminalState.Active || (queriesBlockedAt == session.DeliveryVersion && !session.OutputIdle)) return;

        if (pixelRequested && (!pixelOutstanding || pixelExpired))
        {
            QueryAdmission admission = SendQuery(OT_CONTROL_QUERY_PIXEL_RESOLUTION, []);
            if (admission == QueryAdmission.Blocked) return;
            pixelRequested = false;
            pixelExpired = false;
            pixelOutstanding = admission == QueryAdmission.Accepted;
            UpdateInputExpectations();
        }
        if (themeRequested && !themeOutstanding)
        {
            QueryAdmission admission = SendQuery(OT_CONTROL_QUERY_THEME_COLORS, []);
            if (admission == QueryAdmission.Blocked) return;
            themeRequested = false;
            themeOutstanding = admission == QueryAdmission.Accepted;
            if (themeOutstanding)
            {
                startupThemeOutstanding = false;
                themeTimer.Cancel();
            }
            UpdateInputExpectations();
        }

        if (session.OutputIdle)
        {
            if (pixelOutstanding && !pixelExpired && !pixelTimer.IsArmed)
                pixelTimer.Arm(options.TimeProvider, QueryTimeout, DeliverTerminalService, ExpirePixelQuery);
            if ((themeOutstanding || startupThemeOutstanding) && !themeTimer.IsArmed)
                themeTimer.Arm(options.TimeProvider, QueryTimeout, DeliverTerminalService, FinishThemeQuery);
        }

        if (capabilities is { Ansi256: true, Rgb: false } && (paletteCache?.Palette.Count ?? 0) < DefaultPaletteSize)
            RequestPalette(DefaultPaletteSize);
        if (paletteProbe is { } probe) PumpPaletteQuery(probe);
    }

    private enum QueryAdmission { Accepted, Blocked, Unavailable }

    private QueryAdmission SendQuery(uint kind, byte[] bytes)
    {
        NativeSession session = Context.Session;
        try { session.SendTerminalQuery(kind, bytes); }
        catch (NativeException error) when (error.Error.Status == OT_OUTPUT_BACKPRESSURE)
        {
            if (session.OutputIdle) { queriesBlockedAt = null; return QueryAdmission.Unavailable; }
            queriesBlockedAt = session.DeliveryVersion;
            return QueryAdmission.Blocked;
        }
        queriesBlockedAt = null;
        return QueryAdmission.Accepted;
    }

    private void PumpPaletteQuery(PaletteProbe probe)
    {
        NativeSession session = Context.Session;
        // Wait for the tmux version when possible. Older tmux needs OSC 4 passthrough.
        const uint tmuxMultiplexer = 1; // ot_session_capabilities.multiplexer: 0 none, 1 tmux.
        bool namedTmux = capabilities?.Name.Contains("tmux", StringComparison.OrdinalIgnoreCase) == true;
        bool tmux = namedTmux || capabilities?.Multiplexer == tmuxMultiplexer;
        if (tmux && awaitingStartupDa1 && !(namedTmux && capabilities!.Version.Length != 0) && capabilities?.FromXtVersion != true) return;
        bool wrap = namedTmux && ReadTmuxVersion(capabilities!.Version) is { } version && version < TmuxDirectPaletteVersion;

        int limit = (int)Math.Min(session.WriteLimit, OT_SESSION_CONTROL_PACKET_BYTES);
        while (probe.IndexedSent < probe.Size)
        {
            byte[] packet = BuildPaletteQuery(probe.IndexedSent, probe.Size, limit, wrap, out int end);
            if (end == probe.IndexedSent)
            {
                // The configured ordinary capacity cannot fit even one query.
                CompletePalette(probe);
                return;
            }
            QueryAdmission admission = SendQuery(OT_CONTROL_PALETTE_QUERY, packet);
            if (admission == QueryAdmission.Blocked) return;
            if (admission == QueryAdmission.Unavailable) { CompletePalette(probe); return; }
            bool first = probe.IndexedSent == 0;
            probe.IndexedSent = end;
            if (first) UpdateInputExpectations();
        }

        if (!probe.SentSpecials)
        {
            uint mask = tmux ? (1u << 10) | (1u << 11) | (1u << 12) : 0xBFC00; // OSC 10–17 and 19.
            // A small ordinary queue may need several checked packets. Resume at the first unsent OSC.
            for (int command = 10; command <= 19; command++)
            {
                uint bit = 1u << command;
                if ((mask & bit) == 0 || (probe.SpecialsSent & bit) != 0) continue;
                byte[] packet = "\x1b]10;?\x07"u8.ToArray();
                packet[3] = (byte)('0' + command - 10);
                if (packet.Length > limit) break;
                QueryAdmission admission = SendQuery(OT_CONTROL_PALETTE_QUERY, packet);
                if (admission == QueryAdmission.Blocked) return;
                if (admission == QueryAdmission.Unavailable) break;
                probe.SpecialsSent |= bit;
            }
            probe.SentSpecials = true;
        }

        if (probe.IndexedReceived == probe.Size && (probe.SpecialsReceived & probe.SpecialsSent) == probe.SpecialsSent)
            CompletePalette(probe);
        else if (session.OutputIdle && !paletteTimer.IsArmed) ArmPaletteTimer(probe);
    }

    private static Version? ReadTmuxVersion(string text)
    {
        // The XTVERSION string may end with a release suffix such as 3.5a.
        int length = 0;
        while (length < text.Length && (char.IsAsciiDigit(text[length]) || text[length] == '.')) length++;
        return Version.TryParse(text.AsSpan(0, length), out Version? version) ? version : null;
    }

    private static byte[] BuildPaletteQuery(int start, int count, int limit, bool wrap, out int end)
    {
        Span<byte> packet = stackalloc byte[(int)OT_SESSION_CONTROL_PACKET_BYTES];
        ReadOnlySpan<byte> prefix = wrap ? "\x1b\x1b]4;"u8 : "\x1b]4;"u8;
        ReadOnlySpan<byte> suffix = wrap ? "\x1b\\"u8 : [];
        int length = 0;
        if (wrap)
        {
            "\x1bPtmux;"u8.CopyTo(packet);
            length = "\x1bPtmux;"u8.Length;
        }
        end = start;
        for (; end < count; end++)
        {
            int digits = end < 10 ? 1 : end < 100 ? 2 : 3;
            if (length + prefix.Length + digits + 3 + suffix.Length > limit) break;
            prefix.CopyTo(packet[length..]);
            length += prefix.Length;
            Utf8Formatter.TryFormat(end, packet[length..], out int written);
            length += written;
            ";?\x07"u8.CopyTo(packet[length..]);
            length += 3;
        }
        suffix.CopyTo(packet[length..]);
        return packet[..(length + suffix.Length)].ToArray();
    }

    private void ArmPaletteTimer(PaletteProbe probe)
    {
        TimeProvider clock = options.TimeProvider;
        probe.ResponseWindowStarted ??= clock.GetTimestamp();
        TimeSpan remaining = PaletteTimeout - clock.GetElapsedTime(probe.ResponseWindowStarted.Value);
        if (remaining <= TimeSpan.Zero) { CompletePalette(probe); return; }
        paletteTimer.Arm(clock, remaining < PaletteQuietTime ? remaining : PaletteQuietTime, DeliverTerminalService, () => CompletePalette(probe));
    }

    private void DeliverTerminalService(Action callback) => Deliver(() =>
    {
        if (!inputPaused && scheduler!.CanDispatchInput()) callback();
    });

    private void CompletePalette(PaletteProbe probe)
    {
        if (!probe.Superseded)
        {
            Color[] normalized = new Color[MaxPaletteSize];
            for (int i = 0; i < normalized.Length; i++) normalized[i] = probe.Indexed[i] ?? Color.AnsiSnapshot(i);
            probe.Special[10] ??= reportedForeground;
            probe.Special[11] ??= reportedBackground;
            Context.Session.SetTerminalPalette(normalized, probe.Special[10] ?? Color.White, probe.Special[11] ?? Color.Black, unchecked(++paletteEpoch));
            paletteCache = new(probe.Indexed[..probe.Size], probe.Special);
            scheduler!.RequestFullRepaint();
        }
        paletteTimer.Cancel();
        paletteProbe = null;
        PublishPaletteStatus();
        UpdateInputExpectations();
        probe.Completion.TrySetResult(probe.Superseded ? null : paletteCache);
        QueueOutputPulse();
    }

    private bool HandleTerminalServiceReply(ReadOnlySpan<byte> raw)
    {
        if (!terminalSetupRequested || inputPaused || Context.Session.TerminalState is not (TerminalState.SettingUp or TerminalState.Active)) return false;

        if (TerminalReply.IsThemeNotification(raw))
        {
            if (!themeOutstanding) themeRequested = true;
            if (paletteProbe is { IndexedSent: > 0 } old) old.Superseded = true;
            InvalidatePalette();
            return true;
        }
        if (pixelOutstanding && TerminalReply.ReadPixelResolution(raw) is { } size)
        {
            if (!pixelRequested)
            {
                Context.Session.SetTerminalImageResolution(TerminalWidth, TerminalHeight, size.Width, size.Height);
                Volatile.Write(ref resolution, size);
                scheduler!.RequestFullRepaint();
            }
            FinishPixelQuery();
            return true;
        }
        if (!TerminalReply.ReadOscColor(raw, out int command, out int index, out Color color)) return false;

        bool matchedPalette = false, advanced = false;
        if (paletteProbe is { } probe)
        {
            if (command == 4 && index < probe.IndexedSent)
            {
                matchedPalette = true;
                if ((advanced = probe.Indexed[index] is null)) probe.IndexedReceived++;
                probe.Indexed[index] = color;
            }
            else if ((probe.SpecialsSent & (1u << command)) != 0)
            {
                matchedPalette = true;
                uint bit = 1u << command;
                advanced = (probe.SpecialsReceived & bit) == 0;
                probe.Special[command] = color;
                probe.SpecialsReceived |= bit;
            }
        }

        if (command is 10 or 11) ObserveThemeColor(command, color);
        if (matchedPalette && scheduler!.CanDispatchInput() && paletteProbe is { } current)
        {
            if (current.IndexedReceived == current.Size && current.SentSpecials && current.SpecialsReceived == current.SpecialsSent)
                CompletePalette(current);
            else if (advanced && paletteTimer.IsArmed) ArmPaletteTimer(current);
        }
        return matchedPalette || command is 10 or 11;
    }

    private void ObserveThemeColor(int command, Color color)
    {
        if (command == 10)
        {
            if (reportedForeground != color && paletteCache is not null) InvalidatePalette();
            reportedForeground = color;
            return;
        }
        if (reportedBackground != color && paletteCache is not null) InvalidatePalette();
        reportedBackground = color;
        if (themeOutstanding || startupThemeOutstanding) FinishThemeQuery();
        ThemeMode mode = color.Red * 299 + color.Green * 587 + color.Blue * 114 > 128_000 ? Bbt.OpenTui.ThemeMode.Light : Bbt.OpenTui.ThemeMode.Dark;
        if (mode == ThemeMode) return;
        Volatile.Write(ref themeMode, (int)mode);
        themeReady.TrySetResult(mode);
        if (ThemeModeChanged is { } handlers)
            foreach (EventHandler<ThemeMode> handler in handlers.GetInvocationList())
            {
                if (!scheduler!.CanDispatchInput()) break;
                handler(this, mode);
            }
    }

    private void FinishThemeQuery()
    {
        themeTimer.Cancel();
        themeOutstanding = startupThemeOutstanding = false;
        UpdateInputExpectations();
    }

    private void FinishPixelQuery()
    {
        pixelTimer.Cancel();
        pixelOutstanding = pixelExpired = false;
        UpdateInputExpectations();
        if (pixelRequested) QueueOutputPulse();
    }

    private void ExpirePixelQuery()
    {
        // Retire parser deferral and allow a newer resize to query. A late reply can
        // still describe the current size if there is no newer query to distinguish.
        pixelTimer.Cancel();
        pixelExpired = true;
        UpdateInputExpectations();
        if (pixelRequested) QueueOutputPulse();
    }

    private void RequestPixelResolution()
    {
        if (!terminalSetupRequested) return;
        Context.Session.SetTerminalImageResolution(0, 0, 0, 0);
        Volatile.Write(ref resolution, null);
        pixelRequested = true;
        QueueOutputPulse();
    }

    private void ResetTerminalServices()
    {
        paletteProbe?.Completion.TrySetCanceled();
        paletteProbe = null;
        paletteCache = null;
        PublishPaletteStatus();
        startupThemeOutstanding = themeRequested = themeOutstanding = pixelRequested = pixelOutstanding = pixelExpired = false;
        queriesBlockedAt = null;
        Volatile.Write(ref resolution, null);
        List<Exception> failures = [];
        RenderContext.TryCleanup(paletteTimer.Cancel, failures);
        RenderContext.TryCleanup(themeTimer.Cancel, failures);
        RenderContext.TryCleanup(pixelTimer.Cancel, failures);
        RenderContext.ThrowCleanup(failures);
    }

    private sealed class PaletteProbe
    {
        internal TaskCompletionSource<TerminalPalette?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Color?[] Indexed { get; } = new Color?[MaxPaletteSize];
        internal Color?[] Special { get; } = new Color?[20];
        internal int Size, IndexedSent, IndexedReceived;
        internal uint SpecialsSent, SpecialsReceived;
        internal bool SentSpecials, Superseded;
        internal long? ResponseWindowStarted;
    }
}
