using System.Globalization;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

public enum DiffView : byte { Unified, Split }
public enum DiffSide : byte { Left, Right }

/// <summary>Independent content and gutter backgrounds for each kind of patch line.</summary>
public sealed record DiffColors
{
    public LineColorConfig Added { get; init; } = new(Color.Transparent, Color.Rgb(0x1a, 0x4d, 0x1a));
    public LineColorConfig Removed { get; init; } = new(Color.Transparent, Color.Rgb(0x4d, 0x1a, 0x1a));
    public LineColorConfig Context { get; init; } = new(Content: Color.Transparent);
    public Color AddedSign { get; init; } = Color.Rgb(0x22, 0xc5, 0x5e);
    public Color RemovedSign { get; init; } = Color.Rgb(0xef, 0x44, 0x44);
    public Color GutterForeground { get; init; } = Color.Rgb(0x88, 0x88, 0x88);
    public Color GutterBackground { get; init; } = Color.Transparent;
}

/// <summary>Displays the first file in a unified patch through native code views and logical line gutters.</summary>
public sealed class DiffRenderable : Renderable
{
    private sealed record CodeOptions(string? Filetype = null, SyntaxStyle? Style = null, ICodeHighlighter? Highlighter = null,
        bool Conceal = false, WrapMode WrapMode = WrapMode.None, Color? Foreground = null)
    {
        internal Color? SelectionBackground { get; init; } = Color.Rgb(0x26, 0x4f, 0x78);
        internal Color? SelectionForeground { get; init; } = Color.White;
    }

    private readonly record struct Row(string Text, int Number, PatchLineKind Kind);

    private sealed class Pane(LineNumberRenderable gutter, CodeRenderable code, Row[] rows, WidthMethod widthMethod)
    {
        internal LineNumberRenderable Gutter { get; } = gutter;
        internal CodeRenderable Code { get; } = code;
        internal Row[] Rows { get; } = rows;
        internal WidthMethod WidthMethod { get; } = widthMethod;
        internal string Text { get; private set; } = "";
        internal StyledText? Styled { get; private set; }
        internal int[] Padding { get; private set; } = new int[rows.Length];

        internal void Accept(string text, StyledText? styled)
        {
            Text = text;
            Styled = styled;
            Array.Clear(Padding);
        }

        internal void SetPadding(int[] padding)
        {
            if (Padding.AsSpan().SequenceEqual(padding)) return;
            if (padding.Any(static count => count != 0))
            {
                var projected = InsertPadding(Styled?.Chunks ?? [new StyledChunk(Text)], padding);
                Code.SetPresentation(Text, projected);
            }
            else Code.SetPresentation(Text, Styled);
            Padding = padding;
        }
    }

    private string patch = "";
    private UnifiedPatch? file;
    private string? parseError;
    private DiffView view;
    private bool syncScroll, showLineNumbers = true;
    private DiffColors colors = new();
    private GutterLayout gutterLayout = new(MinWidth: 0, MinAfterWidth: 2);
    private CodeOptions codeOptions = new();
    private Pane? left, right;
    private int[] hunkStarts = [];
    private int minDigits;
    private bool needsProjection;
    private (int LeftWidth, int LeftHeight, int RightWidth, int RightHeight) measuredSize;

    public DiffRenderable(RenderContext context, string? id = null) : base(context, id)
    {
        try { Layout = new(); RegisterLifecycle(); }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            RenderContext.TryCleanup(Dispose, failures);
            RenderContext.ThrowCleanup(failures);
        }
    }

    protected override bool CanHaveChildren => false;

    public override LayoutOptions Layout
    {
        get => base.Layout;
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            ReplaceLayout(ContentLayout(value, right is not null));
        });
    }

    private static LayoutOptions ContentLayout(LayoutOptions value, bool split) => value with
    {
        FlexDirection = split ? FlexDirection.Row : FlexDirection.Column,
        FlexWrap = FlexWrap.NoWrap,
        Overflow = Overflow.Hidden,
    };

    public string Patch
    {
        get => Read(() => patch);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value == patch) return;
            _ = TextCoordinates.Utf8.GetByteCount(value);
            UnifiedPatch? parsed = null;
            string? error = null;
            try { parsed = UnifiedPatch.Parse(value); }
            catch (FormatException invalid) { error = invalid.Message; }
            Rebuild(value, parsed, error, view);
        });
    }

    public string? OldPath => Read(() => file?.OldPath);
    public string? NewPath => Read(() => file?.NewPath);
    public string? ParseError => Read(() => parseError);

    public DiffView View
    {
        get => Read(() => view);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (view == value) return;
            if (parseError is null) Rebuild(patch, file, null, value);
            else view = value;
        });
    }

    public bool SyncScroll { get => Read(() => syncScroll); set => Mutate(() => syncScroll = value); }

    public bool ShowLineNumbers
    {
        get => Read(() => showLineNumbers);
        set => Mutate(() =>
        {
            if (showLineNumbers == value) return;
            showLineNumbers = value;
            ApplyGutter(left);
            ApplyGutter(right);
        });
    }

    public GutterLayout GutterLayout
    {
        get => Read(() => gutterLayout);
        set => Mutate(() =>
        {
            LineNumberRenderable.ValidateLayout(value);
            if (value == gutterLayout) return;
            gutterLayout = value;
            ApplyGutter(left);
            ApplyGutter(right);
        });
    }

    public DiffColors Colors
    {
        get => Read(() => colors);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            if (colors == value) return;
            LineNumberRenderable.ValidateColor(value.Added);
            LineNumberRenderable.ValidateColor(value.Removed);
            LineNumberRenderable.ValidateColor(value.Context);
            value.AddedSign.ValidatePacked(nameof(value));
            value.RemovedSign.ValidatePacked(nameof(value));
            value.GutterForeground.ValidatePacked(nameof(value));
            value.GutterBackground.ValidatePacked(nameof(value));
            colors = value;
            Decorate(left);
            Decorate(right);
        });
    }

    public WrapMode WrapMode
    {
        get => Read(() => codeOptions.WrapMode);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            ChangeCodeOptions(codeOptions with { WrapMode = value });
        });
    }

    public bool Conceal { get => Read(() => codeOptions.Conceal); set => Mutate(() => ChangeCodeOptions(codeOptions with { Conceal = value })); }
    public string? Filetype { get => Read(() => codeOptions.Filetype); set => Mutate(() => ChangeCodeOptions(codeOptions with { Filetype = value })); }

    public SyntaxStyle? SyntaxStyle
    {
        get => Read(() => codeOptions.Style);
        set => Mutate(() =>
        {
            CodeRenderable.ValidateSyntaxStyle(Context, value);
            ChangeCodeOptions(codeOptions with { Style = value });
        });
    }

    public ICodeHighlighter? Highlighter
    {
        get => Read(() => codeOptions.Highlighter);
        set => Mutate(() =>
        {
            CodeRenderable.ValidateHighlighter(Context, value);
            ChangeCodeOptions(codeOptions with { Highlighter = value });
        });
    }

    public Color Foreground
    {
        get => Read(() => codeOptions.Foreground ?? Color.White);
        set => Mutate(() => { value.ValidatePacked(nameof(value)); ChangeCodeOptions(codeOptions with { Foreground = value }); });
    }

    public Color? SelectionBackground
    {
        get => Read(() => codeOptions.SelectionBackground);
        set => Mutate(() => { value?.ValidatePacked(nameof(value)); ChangeCodeOptions(codeOptions with { SelectionBackground = value }); });
    }

    public Color? SelectionForeground
    {
        get => Read(() => codeOptions.SelectionForeground);
        set => Mutate(() => { value?.ValidatePacked(nameof(value)); ChangeCodeOptions(codeOptions with { SelectionForeground = value }); });
    }

    /// <summary>Completes after the active pane requests settle. A later rendered frame applies any wrap alignment.</summary>
    public Task HighlightingDone => Read(() => Task.WhenAll(Active(left)?.Code.HighlightingDone ?? Task.CompletedTask,
        Active(right)?.Code.HighlightingDone ?? Task.CompletedTask));

    public void RefreshHighlighting() => Mutate(() =>
    {
        if (parseError is not null) return;
        if (Active(left) is { } a) UpdateOwnedPart(a.Code, a.Code.RefreshHighlighting);
        if (Active(right) is { } b) UpdateOwnedPart(b.Code, b.Code.RefreshHighlighting);
    });

    /// <summary>Scrolls the selected native view, and its partner when split sync is enabled.</summary>
    public void ScrollTo(double x, double y, DiffSide side = DiffSide.Left) => Mutate(() =>
    {
        if (!double.IsFinite(x)) throw new ArgumentOutOfRangeException(nameof(x));
        if (!double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(y));
        if (SelectPane(side) is { } pane) Scroll(pane, x, y);
    });

    public (double X, double Y) GetScrollOffset(DiffSide side = DiffSide.Left) => Read(() =>
        SelectPane(side) is { } pane ? (pane.Code.ScrollX, pane.Code.ScrollY) : default);

    /// <summary>Zero-based native virtual rows of hunk starts after preparation, independent of scrolling.</summary>
    public IReadOnlyList<int> GetHunkRowOffsets(DiffSide side = DiffSide.Left) => Read<IReadOnlyList<int>>(() =>
    {
        if (SelectPane(side) is not { } pane || hunkStarts.Length == 0) return [];
        var lines = pane.Code.GetLogicalLineInfo();
        int[] result = new int[hunkStarts.Length];
        int row = 0, projected = 0, visual = 0;
        for (int hunk = 0; hunk < hunkStarts.Length; hunk++)
        {
            while (row < hunkStarts[hunk]) projected += 1 + pane.Padding[row++];
            while (visual < lines.Count && lines[visual].SourceLine < projected) visual++;
            result[hunk] = visual;
        }
        return result;
    });

    private Pane? SelectPane(DiffSide side) => side switch
    {
        DiffSide.Left => Active(left),
        DiffSide.Right => Active(right),
        _ => throw new ArgumentOutOfRangeException(nameof(side)),
    };

    private Pane? Active(Pane? pane) => pane is not null && !pane.Gutter.IsDisposed && !pane.Code.IsDisposed &&
        ReferenceEquals(pane.Gutter.Parent, this) && ReferenceEquals(pane.Code.Parent, pane.Gutter) && pane.Code.HasSelectionView ? pane : null;

    private void ChangeCodeOptions(CodeOptions next)
    {
        if (ReferenceEquals(next.Highlighter, codeOptions.Highlighter) && next == codeOptions) return;
        bool rewrap = codeOptions.WrapMode != next.WrapMode;
        codeOptions = next;
        if (Active(left) is { } current) ConfigureCode(current.Code, parseError is null);
        if (Active(right) is { } partner) ConfigureCode(partner.Code, true);
        needsProjection |= rewrap;
    }

    private void ConfigureCode(CodeRenderable code, bool highlight)
    {
        UpdateOwnedPart(code, () =>
        {
            code.WrapMode = codeOptions.WrapMode;
            code.Foreground = codeOptions.Foreground ?? Color.White;
            code.SelectionBackground = codeOptions.SelectionBackground;
            code.SelectionForeground = codeOptions.SelectionForeground;
        });
        if (highlight) code.ConfigureOwnedHighlighting(codeOptions.Filetype,
            codeOptions.Style is { IsLive: true } ? codeOptions.Style : null, codeOptions.Highlighter, codeOptions.Conceal);
    }

    private void Rebuild(string source, UnifiedPatch? parsed, string? error, DiffView mode)
    {
        bool split = mode == DiffView.Split && error is null;
        var (oldRows, newRows, starts) = ProjectRows(parsed, split);
        int maxNumber = oldRows.Concat(newRows).Select(row => row.Number).DefaultIfEmpty().Max();
        int digits = maxNumber.ToString(CultureInfo.InvariantCulture).Length;
        string? errorText = error is null ? null : $"Error parsing diff: {error}\n{DisplayText(source.Replace("\r\n", "\n"))}";
        Pane? newLeft = null, newRight = null;
        var previousLayout = base.Layout;
        try
        {
            if (oldRows.Length != 0 || errorText is not null)
                newLeft = CreatePane(oldRows, split, digits, errorText);
            if (split && newRows.Length != 0) newRight = CreatePane(newRows, true, digits, null);
            ReplaceLayout(ContentLayout(base.Layout, newRight is not null));
            if (newLeft is not null) AddStructuralChild(newLeft.Gutter);
            if (newRight is not null) AddStructuralChild(newRight.Gutter);
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            RenderContext.TryCleanup(() => DisposePane(newLeft), failures);
            RenderContext.TryCleanup(() => DisposePane(newRight), failures);
            RenderContext.TryCleanup(() => ReplaceLayout(previousLayout), failures);
            RenderContext.ThrowCleanup(failures);
        }

        var previous = (left, right);
        (left, right, hunkStarts, minDigits) = (newLeft, newRight, starts, digits);
        (patch, file, parseError, view) = (source, parsed, error, mode);
        needsProjection = true;
        DisposePanes(previous.left, previous.right);
    }

    private Pane CreatePane(Row[] rows, bool split, int digits, string? errorText)
    {
        var gutter = new LineNumberRenderable(Context) { ExplicitLineNumbersOnly = true };
        CodeRenderable? code = null;
        try
        {
            gutter.Layout = new()
            {
                FlexBasis = split ? LayoutValue.Points(0) : LayoutValue.Undefined,
                FlexGrow = 1, FlexShrink = 1, MinWidth = 0, MinHeight = 0,
                AlignSelf = Align.Stretch,
            };
            WidthMethod widthMethod = Context.Session.WidthMethod;
            code = new(Context) { PreserveLineBreaks = true };
            code.Layout = new() { FlexBasis = 0, FlexGrow = 1, FlexShrink = 1, MinWidth = 0, AlignSelf = Align.Stretch };
            var pane = new Pane(gutter, code, rows, widthMethod);
            code.PresentationChanged = (text, styled) => { pane.Accept(text, styled); needsProjection = true; };
            code.Content = errorText ?? string.Join('\n', rows.Select(row => row.Text));
            gutter.Add(code);
            if (split) code.GeometryChanged += (_, _) => ReconcileProjection();
            OwnPart(code);
            OwnPart(gutter);
            ConfigureCode(code, errorText is null);
            ApplyGutter(pane, digits);
            Decorate(pane);
            return pane;
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            RenderContext.TryCleanup(gutter.DisposeFromContext, failures);
            if (code is not null) RenderContext.TryCleanup(code.DisposeFromContext, failures);
            RenderContext.ThrowCleanup(failures);
            throw;
        }
    }

    private void ApplyGutter(Pane? pane, int? digits = null)
    {
        if (pane is null || pane.Gutter.IsDisposed) return;
        UpdateOwnedPart(pane.Gutter, () =>
        {
            pane.Gutter.ShowLineNumbers = showLineNumbers && pane.Rows.Length != 0;
            pane.Gutter.GutterLayout = gutterLayout with { MinDigits = Math.Max(gutterLayout.MinDigits, digits ?? minDigits) };
        });
    }

    private void Decorate(Pane? pane)
    {
        if (pane is null || pane.Gutter.IsDisposed) return;
        Dictionary<uint, int> numbers = [];
        Dictionary<uint, LineColorConfig> backgrounds = [];
        Dictionary<uint, LineSign> signs = [];
        uint display = 0;
        for (int i = 0; i < pane.Rows.Length; i++)
        {
            var row = pane.Rows[i];
            if (row.Number != 0)
            {
                numbers.Add(display, row.Number);
                backgrounds.Add(display, row.Kind switch
                {
                    PatchLineKind.Added => colors.Added,
                    PatchLineKind.Removed => colors.Removed,
                    _ => colors.Context,
                });
                if (row.Kind == PatchLineKind.Added) signs.Add(display, new(After: " +", AfterColor: colors.AddedSign));
                if (row.Kind == PatchLineKind.Removed) signs.Add(display, new(After: " -", AfterColor: colors.RemovedSign));
            }
            display += 1u + (uint)pane.Padding[i];
        }
        UpdateOwnedPart(pane.Gutter, () =>
        {
            pane.Gutter.Foreground = colors.GutterForeground;
            pane.Gutter.Background = colors.GutterBackground;
            pane.Gutter.LineNumbers = numbers;
            pane.Gutter.LineColors = backgrounds;
            pane.Gutter.LineSigns = signs;
        });
    }

    private static (Row[] Left, Row[] Right, int[] Starts) ProjectRows(UnifiedPatch? parsed, bool split)
    {
        if (parsed is null) return ([], [], []);
        List<Row> oldRows = [], newRows = [];
        List<int> starts = [];
        foreach (var hunk in parsed.Hunks)
        {
            if (hunk.IsEmpty) continue;
            starts.Add(oldRows.Count);
            if (!split)
            {
                foreach (var line in hunk) oldRows.Add(new(DisplayText(line.Text), line.NewNumber == 0 ? line.OldNumber : line.NewNumber, line.Kind));
                continue;
            }

            int i = 0;
            while (i < hunk.Length)
            {
                var line = hunk[i];
                if (line.Kind == PatchLineKind.Context)
                {
                    string text = DisplayText(line.Text);
                    oldRows.Add(new(text, line.OldNumber, line.Kind));
                    newRows.Add(new(text, line.NewNumber, line.Kind));
                    i++;
                    continue;
                }

                int oldStart = oldRows.Count, newStart = newRows.Count;
                while (i < hunk.Length && hunk[i].Kind != PatchLineKind.Context)
                {
                    line = hunk[i++];
                    if (line.Kind == PatchLineKind.Removed) oldRows.Add(new(DisplayText(line.Text), line.OldNumber, line.Kind));
                    else newRows.Add(new(DisplayText(line.Text), line.NewNumber, line.Kind));
                }
                int length = Math.Max(oldRows.Count - oldStart, newRows.Count - newStart);
                while (oldRows.Count < oldStart + length) oldRows.Add(new("", 0, default));
                while (newRows.Count < newStart + length) newRows.Add(new("", 0, default));
            }
        }
        return (oldRows.ToArray(), newRows.ToArray(), starts.ToArray());
    }

    private static string DisplayText(string text) => text.Any(IsControl)
        ? string.Create(text.Length, text, static (display, source) =>
        {
            for (int i = 0; i < display.Length; i++) display[i] = IsControl(source[i]) ? '\uFFFD' : source[i];
        }) : text;

    private static bool IsControl(char character) => char.IsControl(character) && character is not ('\t' or '\n');

    protected override void OnLifecyclePass() => ReconcileProjection();

    private void ReconcileProjection()
    {
        if (!IsEffectivelyVisibleCore || Active(left) is not { } a) return;
        var b = Active(right);
        var leftSize = a.Code.GetLayout(LayoutObservation.Paint).Local;
        var rightSize = b?.Code.GetLayout(LayoutObservation.Paint).Local ?? default;
        var size = (LeftWidth: (int)leftSize.Width, LeftHeight: (int)leftSize.Height,
            RightWidth: (int)rightSize.Width, RightHeight: (int)rightSize.Height);
        if (!needsProjection && measuredSize == size) return;

        bool realign = b is not null && (needsProjection || measuredSize.LeftWidth != size.LeftWidth || measuredSize.RightWidth != size.RightWidth);
        if (b is not null && realign)
        {
            int[] padLeft = new int[a.Rows.Length], padRight = new int[b.Rows.Length];
            if (codeOptions.WrapMode != WrapMode.None)
            {
                // The checked native view resolves wrapping at the pane widths reported by the scene.
                // This scratch document holds the unpadded text and never takes part in paint or hits.
                using TextBuffer measure = new(Context.ResourceContext, a.WidthMethod);
                using TextBufferView measuringView = measure.CreateView();
                measuringView.SetWrapMode(codeOptions.WrapMode);
                int[] leftRows = MeasureRows(a, size.LeftWidth, measuringView);
                int[] rightRows = MeasureRows(b, size.RightWidth, measuringView);
                for (int i = 0; i < leftRows.Length; i++)
                {
                    padLeft[i] = Math.Max(0, rightRows[i] - leftRows[i]);
                    padRight[i] = Math.Max(0, leftRows[i] - rightRows[i]);
                }
            }
            a.SetPadding(padLeft);
            b.SetPadding(padRight);
            Decorate(b);
        }
        if (b is not null) ScrollView(b.Code, b.Code.ScrollX, b.Code.ScrollY);
        if (needsProjection || realign) Decorate(a);
        ScrollView(a.Code, a.Code.ScrollX, a.Code.ScrollY);
        measuredSize = size;
        needsProjection = false;
    }

    private static int[] MeasureRows(Pane pane, int width, TextBufferView measure)
    {
        int[] counts = new int[pane.Rows.Length];
        if (pane.Styled is { } styled) measure.Document.SetStyledText(styled);
        else measure.Document.Text = pane.Text;
        // The scene prepares even a fully clipped text view at a minimum width of one cell.
        measure.SetViewportSize(Math.Max(1, width), 1);
        foreach (var row in measure.GetLogicalLineInfo()) counts[row.SourceLine]++;
        // An empty paired line occupies a row even when the document contains no visible text.
        for (int i = 0; i < counts.Length; i++) counts[i] = Math.Max(1, counts[i]);
        return counts;
    }

    private static StyledText InsertPadding(IReadOnlyList<StyledChunk> source, int[] padding)
    {
        List<StyledChunk> result = [];
        int line = 0;
        foreach (StyledChunk chunk in source)
        {
            int start = 0;
            for (int end = chunk.Text.IndexOf('\n'); end >= 0; end = chunk.Text.IndexOf('\n', end + 1))
            {
                int count = padding[line++];
                if (count == 0) continue;
                result.Add(chunk with { Text = chunk.Text[start..(end + 1)] });
                result.Add(new(new string('\n', count)));
                start = end + 1;
            }
            if (start < chunk.Text.Length) result.Add(chunk with { Text = chunk.Text[start..] });
        }
        if (padding[line] != 0) result.Add(new(new string('\n', padding[line])));
        return new StyledText(result);
    }

    protected override void OnPointer(PointerEventArgs pointer)
    {
        if (pointer.Kind != PointerEventKind.Scroll || pointer.ScrollConsumed || pointer.ScrollDelta <= 0) return;
        Pane? a = Active(left), b = Active(right);
        var pane = InPane(a) ? a : InPane(b) ? b : null;
        if (pane is null) return;
        double oldX = pane.Code.ScrollX, oldY = pane.Code.ScrollY;
        double x = oldX, y = oldY;
        ScrollDirection direction = pointer.Scroll;
        if (pointer.Modifiers.HasFlag(KeyModifiers.Shift)) direction = direction switch
        {
            ScrollDirection.Up => ScrollDirection.Left,
            ScrollDirection.Down => ScrollDirection.Right,
            _ => direction,
        };
        switch (direction)
        {
            case ScrollDirection.Up: y -= pointer.ScrollDelta; break;
            case ScrollDirection.Down: y += pointer.ScrollDelta; break;
            case ScrollDirection.Left: x -= pointer.ScrollDelta; break;
            case ScrollDirection.Right: x += pointer.ScrollDelta; break;
            default: return;
        }
        Scroll(pane, x, y);
        pointer.ScrollConsumed = oldX != pane.Code.ScrollX || oldY != pane.Code.ScrollY;

        bool InPane(Pane? candidate) => candidate is not null &&
            (ReferenceEquals(pointer.Target, candidate.Code) || ReferenceEquals(pointer.Target, candidate.Gutter));
    }

    private void Scroll(Pane pane, double x, double y)
    {
        ScrollView(pane.Code, x, y);
        if (syncScroll && Active(ReferenceEquals(pane, left) ? right : left) is { } partner)
            ScrollView(partner.Code, pane.Code.ScrollX, pane.Code.ScrollY);
    }

    private void ScrollView(CodeRenderable code, double x, double y) => UpdateOwnedPart(code, () => code.ScrollTo(x, y));

    protected override void DisposeResources()
    {
        var previous = (left, right);
        (left, right, file, patch, parseError, hunkStarts, codeOptions) = (null, null, null, "", null, [], new());
        DisposePanes(previous.left, previous.right);
        base.DisposeResources();
    }

    private static void DisposePanes(Pane? a, Pane? b)
    {
        List<Exception> failures = [];
        RenderContext.TryCleanup(() => DisposePane(a), failures);
        RenderContext.TryCleanup(() => DisposePane(b), failures);
        RenderContext.ThrowCleanup(failures);
    }

    private static void DisposePane(Pane? pane)
    {
        if (pane is null) return;
        List<Exception> failures = [];
        RenderContext.TryCleanup(pane.Gutter.DisposeFromContext, failures);
        RenderContext.TryCleanup(pane.Code.DisposeFromContext, failures);
        RenderContext.ThrowCleanup(failures);
    }
}
