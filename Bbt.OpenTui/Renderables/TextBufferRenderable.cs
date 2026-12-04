using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>A native leaf measured and painted through a checked public text view.</summary>
public class TextBufferRenderable : TextFlowRenderable
{
    private TextBufferView? view;
    private TextBuffer? ownedDocument;
    private Action? documentMappingChanged, viewSelectionWriting, viewSelectionWritten;

    /// <summary>Binds a view from this Context without taking ownership of it or its document.</summary>
    public TextBufferRenderable(RenderContext context, TextBufferView view, string? id = null)
        : base(ValidateContext(context, view), id, OT_SCENE_TEXT_VIEW,
            (node, fresh) => ((TextBufferRenderable)node).Initialize(fresh, view),
            static node => ((TextBufferRenderable)node).ReleaseTextResources()) { }

    /// <summary>Creates and owns a document and view for a derived renderable.</summary>
    protected TextBufferRenderable(RenderContext context, string? id = null)
        : base(context, id, OT_SCENE_TEXT_VIEW,
            static (node, fresh) => ((TextBufferRenderable)node).Initialize(fresh, null),
            static node => ((TextBufferRenderable)node).ReleaseTextResources()) { }

    private static RenderContext ValidateContext(RenderContext context, TextBufferView view)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        if (!ReferenceEquals(context.ResourceContext, view.ResourceContext))
            throw context.ResourceContext.Native.State.Error(OT_WRONG_CONTEXT, "managed view binding Context check", query: false);
        return context;
    }

    private void Initialize(NativeRegistration fresh, TextBufferView? borrowed)
    {
        if (borrowed is null)
        {
            ownedDocument = new(Context.ResourceContext, Context.Session.WidthMethod);
            borrowed = ownedDocument.CreateView();
            borrowed.SetWrapMode(WrapMode.Word);
        }
        FlushTextProperties();
        TextBufferView.Bind(Context.ResourceContext, fresh.GetHandle, borrowed);
        view = borrowed;
        // A borrowed document can outlive the entire scene. Its mutation observer must
        // not root a dropped widget or a Session through that independent resource.
        WeakReference<TextBufferRenderable> observer = new(this);
        documentMappingChanged = () =>
        {
            if (observer.TryGetTarget(out var target)) target.OnDocumentMappingChanged();
        };
        view.Document.DocumentMappingChanged += documentMappingChanged;
        viewSelectionWriting = () =>
        {
            if (observer.TryGetTarget(out var target) && target.HasNativeNode)
                target.Context.Selection.CheckLocalSelectionWrite();
        };
        viewSelectionWritten = () =>
        {
            if (observer.TryGetTarget(out var target) && target.HasNativeNode)
                target.Context.Selection.BoundSelectionWritten(target);
        };
        view.SelectionWriting += viewSelectionWriting;
        view.SelectionWritten += viewSelectionWritten;
    }

    private void OnDocumentMappingChanged()
    {
        MarkDocumentMappingChanged();
        if (IsPointerEligible && Context.Session.AcceptsSceneOperations) Context.Invalidate();
    }

    protected TextBuffer TextBuffer => TextView.Document;
    protected TextBufferView TextView => Read(() => view!);
    internal bool HideView { get; init; }
    public TextBufferView View => Read(() => IsOwnedPart || HideView
        ? throw new InvalidOperationException("The native view belongs to the owning composite.") : view!);
    private protected override TextBufferView? BoundView => view;

    private T ReadView<T>(Func<TextBufferView, T> read) => Read(() => view!.Use(NativeOperation.MeasurementRead, (_, _) => read(view)));

    private void SetViewOption<T>(Func<TextBufferView, T> read, Action<TextBufferView, T> apply, T value,
        bool resetHorizontal = false, bool selectionGeometry = false) => Mutate(() =>
    {
        if (EqualityComparer<T>.Default.Equals(ReadView(read), value)) return;
        FlushTextProperties();
        TextBufferView source = view!;
        bool changed = false;
        try
        {
            if (resetHorizontal && source.AcceptedOffset.X != 0)
            {
                // Reset first. ABI 2 has no atomic mode+offset call. If the viewport
                // record is rejected, neither option changed; if a later command fails,
                // the preceding accepted offset still leaves a coherent view.
                var (width, height) = ViewportSize();
                source.SetBoundOffset(0, source.AcceptedOffset.Y, width, height);
                changed = true;
            }
            apply(source, value);
            changed = true;
        }
        finally
        {
            if (changed)
            {
                if (selectionGeometry) Context.MarkSelectionGeometryChanged();
                Context.Invalidate();
            }
        }
    });

    public override TextAlign TextAlign
    {
        get => ReadView(static v => v.AcceptedAlign);
        set => SetViewOption(static v => v.AcceptedAlign, static (v, value) => v.SetTextAlign(value), value, selectionGeometry: true);
    }

    public override WrapMode WrapMode
    {
        get => ReadView(static v => v.AcceptedWrap);
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            SetViewOption(static v => v.AcceptedWrap, static (v, value) => v.SetWrapMode(value), value, value != WrapMode.None, selectionGeometry: true);
        }
    }

    public override bool Truncate
    {
        get => ReadView(static v => v.AcceptedTruncate);
        set => SetViewOption(static v => v.AcceptedTruncate, static (v, value) => v.SetTruncate(value), value, value, selectionGeometry: true);
    }

    public Rune? TabIndicator
    {
        get => ReadView(static v => v.AcceptedTabIndicator);
        set => SetViewOption(static v => v.AcceptedTabIndicator, static (v, value) => v.SetTabIndicator(value),
            value is { Value: 0 } ? null : value);
    }

    public Color TabIndicatorColor
    {
        get => ReadView(static v => v.AcceptedTabColor ?? Color.White);
        set => SetTabIndicatorColor(value);
    }

    public void SetTabIndicatorColor(Color? color) => SetViewOption(static v => v.AcceptedTabColor, static (v, value) => v.SetTabIndicatorColor(value), color);

    public byte TabWidth
    {
        get => ReadView(static v => v.Document.TabWidth);
        set => SetViewOption(static v => v.Document.TabWidth, static (v, value) => v.Document.TabWidth = value, value);
    }

    public Color Foreground
    {
        get => ReadView(static v => v.Document.AcceptedDefaults.Foreground ?? Color.White);
        set => SetViewOption(static v => v.Document.AcceptedDefaults.Foreground ?? Color.White,
            static (v, value) => v.Document.SetDefaults(OT_EDITOR_STYLE_FOREGROUND, value, null, null), value);
    }

    public Color Background
    {
        get => ReadView(static v => v.Document.AcceptedDefaults.Background ?? Color.Transparent);
        set => SetViewOption(static v => v.Document.AcceptedDefaults.Background ?? Color.Transparent,
            static (v, value) => v.Document.SetDefaults(OT_EDITOR_STYLE_BACKGROUND, null, value, null), value);
    }

    public TextAttributes Attributes
    {
        get => ReadView(static v => v.Document.AcceptedDefaults.Attributes);
        set => SetViewOption(static v => v.Document.AcceptedDefaults.Attributes,
            static (v, value) => v.Document.SetDefaults(OT_EDITOR_STYLE_ATTRIBUTES, null, null, value), value);
    }

    public TextMeasurement MeasureText(int width = 0, int height = 0) => ReadView(v => v.Measure(width, height));

    private protected override (double X, double Y) ReadScroll() => ReadView(static v => v.AcceptedOffset);

    private protected override void ApplyScroll(double x, double y, int viewportWidth, int viewportHeight)
    {
        FlushTextProperties();
        view!.SetBoundOffset(x, y, viewportWidth, viewportHeight);
        Context.Invalidate();
    }

    protected override void DisposeResources()
    {
        ReleaseTextResources();
        base.DisposeResources();
    }

    private void ReleaseTextResources()
    {
        // Node retirement already unbound the view. Document-first retirement also
        // retires its owned view through the checked ledger, including after Session close.
        if (view is not null)
        {
            view.Document.DocumentMappingChanged -= documentMappingChanged;
            view.SelectionWriting -= viewSelectionWriting;
            view.SelectionWritten -= viewSelectionWritten;
        }
        documentMappingChanged = viewSelectionWriting = viewSelectionWritten = null;
        ResetBoundSelectionProjection();
        ownedDocument?.Dispose();
        ownedDocument = null;
        view = null;
    }
}
