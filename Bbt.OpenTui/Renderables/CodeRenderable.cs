using System.Collections.Immutable;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>The source and requested theme for one highlight request.</summary>
public sealed record CodeHighlightContext(string Content, string Filetype, SyntaxStyle? SyntaxStyle);

/// <summary>Half-open UTF-16 offsets in the source, before concealment.</summary>
public readonly record struct CodeSourceRange(int Start, int End);

/// <summary>The highlights and one original source range per generated chunk before the hook runs.</summary>
public sealed record CodeChunkContext(CodeHighlightContext Source, ImmutableArray<CodeHighlight> Highlights,
    ImmutableArray<CodeSourceRange> SourceRanges);

/// <summary>Starts on the Context owner. Return null to keep the supplied captures.</summary>
public delegate ValueTask<ImmutableArray<CodeHighlight>?> CodeHighlightHook(ImmutableArray<CodeHighlight> highlights,
    CodeHighlightContext context, CancellationToken cancellationToken);

/// <summary>Starts on the Context owner. Return null to keep the supplied text.</summary>
public delegate ValueTask<StyledText?> CodeChunksHook(StyledText text, CodeChunkContext context, CancellationToken cancellationToken);

/// <summary>Asynchronously styles source code in one native text view. The highlighter and style are borrowed.</summary>
public sealed class CodeRenderable(RenderContext context, string? id = null) : TextBufferRenderable(context, id)
{
    private sealed record Options(string Content = "", string? Filetype = null, SyntaxStyle? Style = null,
        ICodeHighlighter? Highlighter = null, bool Conceal = true, bool DrawUnstyledText = true, bool Streaming = false,
        string? BaseHighlight = null, CodeHighlightHook? OnHighlight = null, CodeChunksHook? OnChunks = null);

    private Options options = new();
    private HighlightRequest? pending;
    private Task highlightingDone = Task.CompletedTask;
    private bool paintEnabled = true;
    private string? settledContent;

    /// <summary>Original source. <see cref="TextFlowRenderable.PlainText"/> reflects the current native document.</summary>
    public string Content
    {
        get => Read(() => options.Content);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            _ = TextCoordinates.Utf8.GetByteCount(value);
            Change(options with { Content = value });
        });
    }

    public string? Filetype
    {
        get => Read(() => options.Filetype);
        set => Mutate(() => Change(options with { Filetype = string.IsNullOrWhiteSpace(value) ? null : value }));
    }

    public SyntaxStyle? SyntaxStyle
    {
        get => Read(() => options.Style);
        set => Mutate(() =>
        {
            if (value is not null)
            {
                if (!ReferenceEquals(value.ResourceContext, Context.ResourceContext))
                    throw Context.ResourceContext.Native.State.Error(OT_WRONG_CONTEXT, "Code syntax style Context check", query: false);
                ObjectDisposedException.ThrowIf(!value.IsLive, value);
            }
            Change(options with { Style = value });
        });
    }

    public ICodeHighlighter? Highlighter
    {
        get => Read(() => options.Highlighter);
        set => Mutate(() =>
        {
            if (value is not null && !ReferenceEquals(value.ResourceContext, Context.ResourceContext))
                throw new ArgumentException("The highlighter must use this renderable's ResourceContext.", nameof(value));
            Change(options with { Highlighter = value });
        });
    }

    public bool Conceal { get => Read(() => options.Conceal); set => Mutate(() => Change(options with { Conceal = value })); }
    public bool DrawUnstyledText { get => Read(() => options.DrawUnstyledText); set => Mutate(() => Change(options with { DrawUnstyledText = value })); }
    public bool Streaming { get => Read(() => options.Streaming); set => Mutate(() => Change(options with { Streaming = value })); }
    public string? BaseHighlight { get => Read(() => options.BaseHighlight); set => Mutate(() => Change(options with { BaseHighlight = value })); }
    public CodeHighlightHook? OnHighlight { get => Read(() => options.OnHighlight); set => Mutate(() => Change(options with { OnHighlight = value })); }
    public CodeChunksHook? OnChunks { get => Read(() => options.OnChunks); set => Mutate(() => Change(options with { OnChunks = value })); }

    /// <summary>Whether the current snapshot is awaiting highlighting or publication on the owner.</summary>
    public bool IsHighlighting => Read(() => !highlightingDone.IsCompleted);

    /// <summary>Completes after the current snapshot is applied to the native view or superseded.
    /// This is not a frame presentation fence.</summary>
    public Task HighlightingDone => Read(() => highlightingDone);

    /// <summary>Highlight again after changing a borrowed style's definitions or the parser registry.</summary>
    public void RefreshHighlighting() => Mutate(() => Change(options, force: true));

    private void Change(Options next, bool force = false)
    {
        if (!force && ReferenceEquals(next.Highlighter, options.Highlighter) && next == options) return;
        bool highlight = next.Content.Length != 0 && next.Highlighter is not null && next.Filetype is not null;
        bool retain = highlight && next.Streaming && settledContent is not null &&
            (next.DrawUnstyledText ? settledContent == next.Content : ReachesHooks());
        if (!retain)
        {
            // Keep a native measurement of the incoming text even when it must not paint.
            // Do not rewrite an unchanged plain preview (that would also clear manual highlights).
            WriteText(next.Content, null, !highlight || next.DrawUnstyledText,
                replace: next.Content != options.Content || settledContent is not null);
            settledContent = null;
        }

        options = next;
        pending?.Cancel();
        pending = highlight ? new() : null;
        highlightingDone = pending is { } request ? Task.Run(() => HighlightAsync(request, next)) : Task.CompletedTask;
    }

    private async Task HighlightAsync(HighlightRequest request, Options snapshot)
    {
        CancellationToken token = request.Token;
        try
        {
            StyledText? styled = null;
            try
            {
                token.ThrowIfCancellationRequested();
                var captures = await AwaitWorkAsync(snapshot.Highlighter!.HighlightAsync(snapshot.Content, snapshot.Filetype!, token), token)
                    .ConfigureAwait(false);
                if (captures is { } highlights)
                    styled = await TransformAsync(request, snapshot, highlights.IsDefault ? [] : highlights).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A broken parser, theme or application hook cannot leave the native body hidden.
                token.ThrowIfCancellationRequested();
            }

            await OnOwnerAsync(request, () =>
            {
                if (snapshot.Style is { IsLive: false }) styled = null;
                if (styled is not null)
                {
                    try { WriteText(snapshot.Content, styled, true); }
                    catch (Exception error) when (error is ArgumentException or NativeException)
                    {
                        WriteText(snapshot.Content, null, true);
                    }
                }
                else WriteText(snapshot.Content, null, true);
                settledContent = snapshot.Content;
                return true;
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested ||
            Context.ResourceContext.Native.State.Phase != NativeOwnerPhase.Active) { }
        finally { request.Finish(); }
    }

    private async Task<StyledText?> TransformAsync(HighlightRequest request, Options snapshot, ImmutableArray<CodeHighlight> highlights)
    {
        var source = new CodeHighlightContext(snapshot.Content, snapshot.Filetype!, snapshot.Style);
        CancellationToken token = request.Token;
        if (snapshot.OnHighlight is { } onHighlight)
        {
            var callback = await OnOwnerAsync(request, () => onHighlight(highlights, source, token)).ConfigureAwait(false);
            highlights = await AwaitWorkAsync(callback, token).ConfigureAwait(false) ?? highlights;
            if (highlights.IsDefault) highlights = [];
        }
        if (highlights.IsEmpty && snapshot.OnChunks is null && snapshot.BaseHighlight is null) return null;

        var definitions = await OnOwnerAsync(request, () => snapshot.Style?.CopyDefinitions()).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var (text, ranges) = CodeChunkProjection.Create(snapshot.Content, highlights, definitions, snapshot.BaseHighlight,
            snapshot.Conceal, snapshot.OnChunks is not null, token);
        if (snapshot.OnChunks is not { } onChunks) return text;

        var context = new CodeChunkContext(source, highlights, ranges);
        var transform = await OnOwnerAsync(request, () => onChunks(text, context, token)).ConfigureAwait(false);
        return await AwaitWorkAsync(transform, token).ConfigureAwait(false) ?? text;
    }

    private Task<T> OnOwnerAsync<T>(HighlightRequest request, Func<T> action)
    {
        request.Token.ThrowIfCancellationRequested();
        return Context.ResourceContext.Native.InvokeAsync(NativeOperation.Mutation, _ =>
            ReferenceEquals(request, pending) && !request.Token.IsCancellationRequested && !IsDisposed && HasNativeNode &&
            Context.Session.AcceptsSceneOperations && HasSelectionView ? action() : default!);
    }

    private static async Task<T> AwaitWorkAsync<T>(ValueTask<T> operation, CancellationToken token)
    {
        Task<T> work = operation.AsTask();
        try { return await work.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // An external task can ignore cancellation and fail later. Release the superseded
            // pipeline without losing observation of that failure or keeping the renderable alive.
            _ = work.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private void WriteText(string content, StyledText? text, bool show, bool replace = true)
    {
        FlushTextProperties();
        bool wasPainted = paintEnabled;
        if (!show) SetPaint(false);
        try
        {
            if (text is not null) TextBuffer.SetStyledText(text);
            else if (replace) TextBuffer.Text = content;
        }
        catch (Exception primary)
        {
            try { SetPaint(wasPainted); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        if (show) SetPaint(true);
        if (IsPointerEligible && (replace || show != wasPainted)) Context.Invalidate();
    }

    private unsafe void SetPaint(bool enabled)
    {
        if (enabled == paintEnabled) return;
        var owner = Context.ResourceContext.Native.State;
        var node = NodeHandle(owner);
        owner.Check(Native.ot_scene_set_text_view_paint(owner.Pointer, &node, enabled ? 1u : 0u), "ot_scene_set_text_view_paint", node);
        paintEnabled = enabled;
    }

    private unsafe bool ReachesHooks()
    {
        FlushTextProperties();
        var owner = Context.ResourceContext.Native.State;
        var node = NodeHandle(owner);
        uint reaches;
        owner.Check(Native.ot_scene_reaches_hooks(owner.Pointer, &node, &reaches), "ot_scene_reaches_hooks", node);
        return reaches != 0;
    }

    protected override void DisposeResources()
    {
        pending?.Cancel();
        pending = null;
        options = new();
        settledContent = null;
        base.DisposeResources();
    }

    private sealed class HighlightRequest
    {
        private readonly CancellationTokenSource cancellation = new();
        private readonly object gate = new();
        private Task? callbacks;
        private bool finished;

        internal HighlightRequest() => Token = cancellation.Token;
        internal CancellationToken Token { get; }

        internal void Cancel()
        {
            lock (gate)
            {
                // Cancellation registrations are application code. Invalidate synchronously,
                // but never run their bodies from a setter or the owner's disposal turn.
                if (!finished) callbacks = cancellation.CancelAsync();
            }
        }

        internal void Finish()
        {
            lock (gate) finished = true;
            if (callbacks is null) cancellation.Dispose();
            else _ = DisposeAfterCancellationAsync(callbacks);
        }

        private async Task DisposeAfterCancellationAsync(Task cancellationCallbacks)
        {
            try { await cancellationCallbacks.ConfigureAwait(false); }
            catch (AggregateException) { } // All listeners were attempted; a canceled generation is already obsolete.
            finally { cancellation.Dispose(); }
        }
    }
}
