using System.Collections.Immutable;
using System.Threading.Channels;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.TreeSitter;

/// <summary>Asynchronous Tree-sitter parsing with immutable snapshots published on an OpenTUI owner.</summary>
public sealed class TreeSitterClient : IAsyncDisposable, ICodeHighlighter
{
    private readonly WorkQueue queue;
    private readonly ResourceContext owner;

    /// <param name="owner">The OpenTUI Context owner that receives highlight results.</param>
    /// <param name="lifetime">Optional application lifetime. Cancellation closes the client and suppresses queued delivery.</param>
    public TreeSitterClient(ResourceContext owner, CancellationToken lifetime = default)
    {
        this.owner = owner ?? throw new ArgumentNullException(nameof(owner));
        queue = new(lifetime);
    }

    ResourceContext ICodeHighlighter.ResourceContext => owner;

    async ValueTask<ImmutableArray<CodeHighlight>?> ICodeHighlighter.HighlightAsync(string content, string filetype,
        CancellationToken cancellationToken)
    {
        var result = await HighlightAsync(content, filetype, cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.HasParser ? result.Captures.Select(capture => new CodeHighlight(capture.Start, capture.End,
            capture.Group, capture.InjectionLanguage, capture.ContainsInjection, capture.Conceal, capture.ConcealLines)).ToImmutableArray() : null;
    }

    /// <summary>Parse and query without keeping a document. The optional callback runs on the owner before successful completion.</summary>
    public Task<TreeSitterHighlight> HighlightAsync(string text, string fileType, Action<TreeSitterHighlight>? publish = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileType);
        return queue.Submit((parser, token) => parser.Highlight(text, fileType, null, null, token), cancellationToken, owner, publish);
    }

    /// <summary>Parse a complete snapshot, incrementally reusing the preceding tree when the document and grammar match.</summary>
    /// <remarks>Versions must increase per document. Use a single logical producer per document and compare versions when applying results.</remarks>
    public Task<TreeSitterHighlight> UpdateDocumentAsync(long documentId, long version, string text, string fileType,
        Action<TreeSitterHighlight>? publish = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileType);
        return queue.Submit((parser, token) => parser.Highlight(text, fileType, documentId, version, token), cancellationToken, owner, publish);
    }

    /// <summary>Release the retained tree and version. Successful completion follows earlier publications on the owner.</summary>
    public Task<bool> CloseDocumentAsync(long documentId, CancellationToken cancellationToken = default) =>
        queue.Submit((parser, _) => parser.CloseDocument(documentId), cancellationToken, owner);

    /// <summary>Load and validate a registered grammar and its queries without retaining a document.</summary>
    public Task<bool> PreloadParserAsync(string fileType, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileType);
        return queue.Submit((parser, _) => parser.Preload(fileType), cancellationToken);
    }

    /// <summary>Resolve a registered canonical file type, alias, basename, extension, or path.</summary>
    public Task<string?> ResolveFileTypeAsync(string fileTypeOrPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileTypeOrPath);
        return queue.Submit((parser, _) => parser.Resolve(fileTypeOrPath), cancellationToken);
    }

    /// <summary>Verify and load an explicit local grammar before installing or replacing its registration.</summary>
    public Task RegisterParserAsync(TreeSitterParser registration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registration);
        return queue.Submit((parser, token) => { parser.Register(registration, token); return true; }, cancellationToken);
    }

    /// <summary>Close admission, cancel pending work and join parser cleanup without waiting on the OpenTUI owner.</summary>
    public ValueTask DisposeAsync()
    {
        queue.Stop();
        GC.SuppressFinalize(this);
        return new(queue.Completion);
    }

    // The worker owns the pointers; the finalizer only posts a stop to the pool.
    ~TreeSitterClient()
    {
        if (queue is WorkQueue worker)
            ThreadPool.UnsafeQueueUserWorkItem(static state => state.Stop(), worker, preferLocal: false);
    }

    private sealed class WorkQueue
    {
        private readonly Channel<IRequest> requests = Channel.CreateUnbounded<IRequest>(new UnboundedChannelOptions { SingleReader = true });
        private readonly CancellationTokenSource stopping = new();
        private readonly CancellationTokenRegistration lifetimeRegistration;
        private int closed;
        internal Task Completion { get; }

        internal WorkQueue(CancellationToken lifetime)
        {
            lifetimeRegistration = lifetime.UnsafeRegister(static state => ((WorkQueue)state!).Stop(), this);
            Completion = Task.Run(RunAsync);
        }

        internal Task<T> Submit<T>(Func<HighlightWorker, CancellationToken, T> execute, CancellationToken caller,
            ResourceContext? owner = null, Action<T>? publish = null)
        {
            if (Volatile.Read(ref closed) != 0) return Task.FromException<T>(new ObjectDisposedException(nameof(TreeSitterClient)));
            if (caller.IsCancellationRequested) return Task.FromCanceled<T>(caller);
            Request<T> request = new(execute, owner, publish, caller);
            if (!requests.Writer.TryWrite(request)) return Task.FromException<T>(new ObjectDisposedException(nameof(TreeSitterClient)));
            return request.Completion.Task.WaitAsync(caller);
        }

        internal void Stop()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            stopping.Cancel();
            requests.Writer.TryComplete();
        }

        private async Task RunAsync()
        {
            try
            {
                using HighlightWorker parser = new();
                while (await requests.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    while (requests.Reader.TryRead(out IRequest? request))
                    {
                        // Native work completes synchronously on this serial lane. Delivery is posted,
                        // but must never gate the lane: owner callbacks can reenter or close the client.
                        _ = request.ExecuteAsync(this, parser, stopping.Token);
                    }
                }
            }
            finally
            {
                lifetimeRegistration.Dispose();
                stopping.Dispose();
            }
        }

        private interface IRequest
        {
            Task ExecuteAsync(WorkQueue queue, HighlightWorker parser, CancellationToken shutdown);
        }

        private sealed class Request<T>(Func<HighlightWorker, CancellationToken, T> execute, ResourceContext? owner,
            Action<T>? publish, CancellationToken caller) : IRequest
        {
            internal TaskCompletionSource<T> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public async Task ExecuteAsync(WorkQueue queue, HighlightWorker parser, CancellationToken shutdown)
            {
                using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(caller, shutdown);
                CancellationToken token = linked.Token;
                using CancellationTokenRegistration cancellation = token.UnsafeRegister(
                    static (state, canceled) => ((Request<T>)state!).Completion.TrySetCanceled(canceled), this);
                bool dispatching = false, enteredOwner = false;
                try
                {
                    token.ThrowIfCancellationRequested();
                    T result = execute(parser, token);
                    token.ThrowIfCancellationRequested();
                    if (owner is not null)
                    {
                        dispatching = true;
                        await owner.InvokeAsync(() =>
                        {
                            if (token.IsCancellationRequested) return;
                            enteredOwner = true;
                            publish?.Invoke(result);
                        }).ConfigureAwait(false);
                    }
                    Completion.TrySetResult(result);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    Completion.TrySetCanceled(token);
                }
                catch (Exception error)
                {
                    if (dispatching && !enteredOwner && error is ObjectDisposedException)
                    {
                        cancellation.Dispose();
                        queue.Stop();
                    }
                    Completion.TrySetException(error);
                }
            }
        }
    }
}
