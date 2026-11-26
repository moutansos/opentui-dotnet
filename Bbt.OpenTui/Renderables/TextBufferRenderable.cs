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

    /// <summary>Binds a view from this Context without taking ownership of it or its document.</summary>
    public TextBufferRenderable(RenderContext context, TextBufferView view, string? id = null)
        : base(ValidateContext(context, view), id, OT_SCENE_TEXT_VIEW) => Initialize(view);

    /// <summary>Creates and owns a document and view for a derived renderable.</summary>
    protected TextBufferRenderable(RenderContext context, string? id = null) : base(context, id, OT_SCENE_TEXT_VIEW) => Initialize(null);

    private static RenderContext ValidateContext(RenderContext context, TextBufferView view)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        if (!ReferenceEquals(context.ResourceContext, view.ResourceContext))
            throw context.ResourceContext.Native.State.Error(OT_WRONG_CONTEXT, "managed view binding Context check", query: false);
        return context;
    }

    private void Initialize(TextBufferView? borrowed) => Mutate(() =>
    {
        try
        {
            var source = borrowed;
            if (source is null)
            {
                ownedDocument = new(Context.ResourceContext, Context.Session.WidthMethod);
                source = ownedDocument.CreateView();
                source.SetWrapMode(WrapMode.Word);
            }
            FlushTextProperties();
            TextBufferView.Bind(Context.ResourceContext, NodeHandle, source);
            view = source;
            Context.Invalidate();
        }
        catch (Exception primary)
        {
            try { DisposeFromContext(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    });

    protected TextBuffer TextBuffer => View.Document;
    protected TextBufferView TextView => View;
    public TextBufferView View => Read(() => view!);
    private protected override TextBufferView? BoundView => view;

    private T ReadView<T>(Func<TextBufferView, T> read) => Read(() => view!.Use(NativeOperation.MeasurementRead, (_, _) => read(view)));

    private void SetViewOption<T>(Func<TextBufferView, T> read, Action<TextBufferView, T> apply, T value,
        bool resetHorizontal = false) => Mutate(() =>
    {
        if (EqualityComparer<T>.Default.Equals(ReadView(read), value)) return;
        FlushTextProperties();
        TextBufferView source = view!;
        bool reset = resetHorizontal && source.AcceptedOffset.X != 0;
        var (width, height) = reset ? ViewportSize() : default;
        apply(source, value);
        try
        {
            if (reset)
            {
                // ABI 2 has separate view commands and a full viewport record, with no offset-only
                // update. This is one owner turn; keep the other coordinate in the ABI's bounds.
                source.SetBoundOffset(0, Math.Min(source.AcceptedOffset.Y, int.MaxValue - height), width, height);
            }
        }
        finally { Context.Invalidate(); } // The checked command has been accepted.
    });

    public override TextAlign TextAlign
    {
        get => ReadView(static v => v.AcceptedAlign);
        set => SetViewOption(static v => v.AcceptedAlign, static (v, value) => v.SetTextAlign(value), value);
    }

    public override WrapMode WrapMode
    {
        get => ReadView(static v => v.AcceptedWrap);
        set => SetViewOption(static v => v.AcceptedWrap, static (v, value) => v.SetWrapMode(value), value, value != WrapMode.None);
    }

    public override bool Truncate
    {
        get => ReadView(static v => v.AcceptedTruncate);
        set => SetViewOption(static v => v.AcceptedTruncate, static (v, value) => v.SetTruncate(value), value, value);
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
        // Node retirement already unbound the view. Document-first retirement also
        // retires its owned view through the checked ledger, including after Session close.
        ownedDocument?.Dispose();
        ownedDocument = null;
        view = null;
        base.DisposeResources();
    }
}
