using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui;

public sealed partial class CliRenderer
{
    private ConsoleCapture? consoleCapture;

    public ConsoleMode ConsoleMode => options.ConsoleMode;
    /// <summary>The overlay and logger provider factory, or null in Disabled mode.</summary>
    public TerminalConsole? ConsoleOverlay { get; }

    internal void VerifyConsoleAccess()
    {
        VerifyAccess();
        if (stopping.IsCancellationRequested || inputPaused || Context.Session.PreparingScene)
            throw new InvalidOperationException("Console UI operations require an active, unpaused run outside frame preparation.");
    }

    internal bool ConsoleInputInterrupted => stopping.IsCancellationRequested || TryStopOnTerminalCancellation();

    internal void QueueConsoleUpdate(Action callback)
    {
        // Standalone Yoga forbids all checked owner admission from its callback. A
        // Console write remains plain data there, with the wake queued outside it.
        if (NativeRuntime.InStandaloneLayoutCallback)
            ThreadPool.UnsafeQueueUserWorkItem(static work => work.Host.QueueConsoleUpdate(work.Callback),
                (Host: this, Callback: callback), preferLocal: false);
        else Deliver(() => { if (acquired) callback(); });
    }

    private void AcquireConsoleCapture()
    {
        if (ConsoleOverlay is { } console) consoleCapture = ConsoleCapture.Acquire(console.History);
    }

    private void ReleaseConsoleCapture() => Interlocked.Exchange(ref consoleCapture, null)?.Dispose();

    private async Task FinishConsoleAsync(List<Exception> errors)
    {
        if (ConsoleOverlay is not { } console) return;
        try
        {
            if (errors.Count != 0 && options.ConsoleOverlay.OpenOnError && console.History.Active && !transportLost)
                await PresentConsoleFailureAsync(console, errors[0]).ConfigureAwait(false);
        }
        catch (Exception) { /* Best-effort diagnostic; the original failure owns the run result. */ }
        finally
        {
            try
            {
                await Owner.InvokeAsync(NativeOperation.Control, _ => { console.ReleaseDrawing(errors); return 0; }, control: true, defer: true)
                    .ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (Owner.IsNativeDestroyed) { }
            catch (Exception error) { errors.Add(error); }
        }
    }

    private async Task PresentConsoleFailureAsync(TerminalConsole console, Exception primary)
    {
        // Wait for any earlier accepted frame; it still owns the encoder and transport.
        // The diagnostic must not turn a stalled pipe into an unbounded extra wait.
        TimeProvider clock = options.TimeProvider;
        TimeSpan budget = TimeSpan.FromSeconds(1);
        long started = clock.GetTimestamp();
        TimeSpan Remaining() => TimeSpan.FromTicks(Math.Max(0, (budget - clock.GetElapsedTime(started)).Ticks));
        NativeSession session = Context.Session;
        await session.WaitForOutputIdleAsync().WaitAsync(Remaining(), clock).ConfigureAwait(false);
        FrameSubmission? submission = await Owner.InvokeAsync(NativeOperation.Mutation, _ =>
        {
            if (Remaining() == TimeSpan.Zero || transportLost || !session.AcceptsSceneOperations || session.OutputFailure is not null ||
                session.PreparingScene || session.RendererState.FramePending ||
                (setupAlternateScreen is not null && (!initialStarted || session.TerminalState != TerminalState.Active))) return null;

            // Use the same native scene and checked DONE ticket. Skip application
            // callbacks, including custom measurement and all ordinary frame subscribers.
            session.PreparingScene = true;
            Owner.SuppressMeasurementCallbacks = true;
            try
            {
                using FrameDraft frame = session.BeginSceneFrame(Color.Black, false, handleRequest: static (_, _) => true,
                    painted: static () => { }, recordPaint: static (_, _) => true)!;
                RendererState size = session.RendererState;
                using OptimizedBuffer buffer = new(Context.ResourceContext, size.Width, size.Height, widthMethod: session.WidthMethod);
                console.PaintFailure(buffer, primary);
                frame.Surface.Clear(Color.Black);
                frame.Surface.Compose(buffer, 0, 0);
                Context.MarkSelectionGeometryChanged();
                if (ScreenMode != ScreenMode.SplitFooter) return frame.CommitScene(force: true);
                FrameSubmission result = frame.CommitScene(force: true, snapshots: [], pinned: viewport.PinnedOffset);
                ObserveSplitFrameAdmission(result.Status);
                return result;
            }
            finally
            {
                Owner.SuppressMeasurementCallbacks = false;
                session.PreparingScene = false;
            }
        }, defer: true).WaitAsync(Remaining(), clock).ConfigureAwait(false);
        if (submission is not null && await submission.Presentation.WaitAsync(Remaining(), clock).ConfigureAwait(false) is not null &&
            terminalDimensions && options.ConsoleOverlay.ErrorDisplayDuration > TimeSpan.Zero)
            await Task.Delay(options.ConsoleOverlay.ErrorDisplayDuration, clock).ConfigureAwait(false);
    }
}
