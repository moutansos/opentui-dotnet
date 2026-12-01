using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>A selection scene spanning wrapped read-only flows, scrolling and an exclusive editor.</summary>
public sealed class TextSelectionDemo : IDemo
{
    public string Title => "Text selection";
    public string Description => "Drag across wrapped text and a custom badge; double-click words or triple-click lines. Esc returns.";

    public void Run(DemoHost host) => host.RunTree(session =>
    {
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        session.Screen.Add(new TextRenderable(session.Context)
        {
            Content = "Drag to select · Alt+C: copy · Alt+V: paste into focused editor · Esc: menu",
            Selectable = false, Foreground = Palette.Muted, Layout = new() { FlexShrink = 0 }
        });
        TextRenderable opening = new(session.Context)
        {
            Content = "Selection follows native wrapped lines, not C# string indices: 界 e\u0301 👩‍💻. Drag from this paragraph into the viewport below.",
            Layout = new() { FlexShrink = 0 }
        };
        session.Screen.Add(opening);
        SelectionBadge badge = new(session.Context);
        session.Screen.Add(badge);
        ScrollBoxRenderable scroll = new(session.Context)
        {
            Title = " Select across rows; hold beyond an edge ", BorderStyle = BorderStyle.Single,
            Layout = new() { FlexGrow = 1, MinHeight = 3 }
        };
        session.Screen.Add(scroll);
        for (int i = 0; i < 40; i++)
            scroll.Add(new TextRenderable(session.Context)
            {
                Content = $"Row {i:00} — wrapped text with wide 界, combining e\u0301 and ZWJ 👩‍💻 clusters. Soft wrapping adds no copied newline.",
                Foreground = i % 2 == 0 ? Palette.Text : Palette.Muted,
                Layout = new() { FlexShrink = 0 }
            });
        TextareaRenderable editor = new(session.Context)
        {
            Text = "Editor-local selection uses the same coordinator.\nClick here, then drag or use Shift+arrows.",
            Background = Palette.Panel, Layout = new() { Height = 3, FlexShrink = 0 }
        };
        session.Screen.Add(editor);
        TextRenderable status = new(session.Context)
        {
            Content = "Select text to preview it. Clipboard access is explicit.", Selectable = false,
            Foreground = Palette.Muted, Layout = new() { Height = 2, FlexShrink = 0 }
        };
        session.Screen.Add(status);
        EventHandler<SelectionChangedEventArgs> changed = (_, change) =>
        {
            if (!session.HasExited) status.Content = "Selected: " + change.SelectedText.Replace("\n", " ↵ ");
        };
        session.Context.Selection.Changed += changed;
        CancellationTokenSource? clipboardLifetime = host.Runtime is null ? null : new();
        session.Screen.AttachmentChanged += (_, change) =>
        {
            if (change.IsEffectivelyVisible) return;
            session.Context.Selection.Changed -= changed;
            clipboardLifetime?.Cancel();
            clipboardLifetime?.Dispose();
            clipboardLifetime = null;
        };
        session.KeyDown += (_, key) =>
        {
            if (key.Key == "escape") { session.Exit(); return; }
            if (host.Runtime is not { } runtime || clipboardLifetime is null ||
                key.Modifiers != KeyModifiers.Alt || key.Key is not ("c" or "v")) return;
            key.PreventDefault();
            if (key.Kind == KeyEventKind.Repeat) return;
            CancellationToken token = clipboardLifetime.Token;
            if (key.Key == "c")
            {
                if (runtime.GetSelection()?.SelectedText is { Length: > 0 } text) _ = CopyAsync(runtime, text, token);
                else status.Content = "Select text before copying.";
            }
            else if (editor.Focused) _ = PasteAsync(runtime, token);
            else status.Content = "Focus the editor before pasting.";
        };

        async Task CopyAsync(CliRenderer runtime, string text, CancellationToken token)
        {
            try
            {
                ClipboardMutationResult result = await runtime.Clipboard.WriteTextAsync(text,
                    ClipboardDestination.BestAvailable, cancellationToken: token).ConfigureAwait(false);
                Report(runtime, () => status.Content = $"Copy: host {result.Host.Status}, terminal {result.Terminal.Status}", token);
            }
            catch (Exception error) { Report(runtime, () => status.Content = $"Copy failed: {error.Message}", token); }
        }

        async Task PasteAsync(CliRenderer runtime, CancellationToken token)
        {
            try
            {
                ClipboardHostResult result = await runtime.Clipboard.ReadAsync(["text/plain"], cancellationToken: token).ConfigureAwait(false);
                Report(runtime, () =>
                {
                    if (editor.Focused && result.Representation is { } text)
                        editor.InsertText(Encoding.UTF8.GetString(text.Data.Span));
                    status.Content = $"Host paste: {result.Status}";
                }, token);
            }
            catch (Exception error) { Report(runtime, () => status.Content = $"Paste failed: {error.Message}", token); }
        }

        void Report(CliRenderer runtime, Action action, CancellationToken token)
        {
            if (token.IsCancellationRequested || session.HasExited || host.SessionEnded) return;
            try
            {
                runtime.Post(() =>
                {
                    if (!token.IsCancellationRequested && !session.HasExited) action();
                });
            }
            catch (InvalidOperationException) { } // The run stopped accepting work.
        }
        if (!session.IsInteractive)
        {
            // Headless has no terminal input. Drive the same selection against a real presented hit.
            session.Context.Render().Presentation.GetAwaiter().GetResult();
            var point = new CellPoint(badge.Bounds.X + 1, badge.Bounds.Y);
            if (session.Context.Selection.Start(badge, point, SelectionBehavior.Word))
                session.Context.Selection.Update(point, finishDragging: true);
        }
    });

    internal sealed class SelectionBadge : Renderable
    {
        private const string Badge = "[custom badge]";
        private bool selected;

        internal SelectionBadge(RenderContext context) : base(context, recordSelf: true, id: "selection-badge")
        {
            Layout = new() { Width = Badge.Length, Height = 1, FlexShrink = 0 };
            Selectable = true;
        }

        public override bool ShouldStartSelection(CellPoint position) => position.Y == 0 && position.X >= 0 && position.X < Badge.Length;

        public override void OnSelectionChanged(LocalSelection? selection)
        {
            bool next = selection is { } range && (range.Behavior != SelectionBehavior.Cell || range.Anchor != range.Focus);
            if (selected == next) return;
            selected = next;
            RequestRender();
        }

        public override bool HasSelection => selected;
        public override string GetSelectedText() => selected ? Badge : "";

        protected override void RenderSelf(RecordingSurface surface) =>
            surface.DrawText(Badge, surface.Bounds.X, surface.Bounds.Y, Palette.Text, selected ? Palette.Selection : Palette.Panel);
    }
}
