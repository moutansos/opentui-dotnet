using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Text.StyledText;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class TextTableDemo : IDemo
{
    public string Id => "text-table";
    public string Title => "Styled text table";
    public string Description => "Resize the table or drag across cells. F2 toggles the fitter; F3 toggles full/content width.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(34, 12)) { Ui.WaitForExit(host); return; }

        host.RunTree(session =>
        {
            var status = new TextRenderable(session.Context) { Selectable = false, Foreground = Palette.Muted,
                Layout = new() { Height = 2, FlexShrink = 0 } };
            var scroll = new ScrollBoxRenderable(session.Context) { Layout = new() { FlexGrow = 1, MinHeight = 3 } };
            var table = new TextTableRenderable(session.Context)
            {
                Layout = new() { Width = LayoutValue.Percent(100) },
                BorderStyle = BorderStyle.Rounded,
                BorderColor = Palette.Muted,
                CellPaddingX = 1,
                SelectionBackground = Palette.Selection,
                SelectionForeground = Palette.Text,
                Content =
                [
                    [new(Bold("Service")), new(Bold("Status")), new(Bold("Notes"))],
                    [new("API"), new(Fg("brightGreen", "Ready")), new("Latency is stable at 28 ms")],
                    [new("Worker"), new(Fg("brightYellow", "Busy")), new("Queued jobs include 東京 and e\u0301 👩‍💻")],
                    [new("Database"), new(Fg("brightGreen", "Ready")), new("The last backup finished successfully")],
                ],
            };
            session.Screen.Add(status);
            session.Screen.Add(scroll);
            scroll.Add(table);
            UpdateStatus("");

            EventHandler<SelectionChangedEventArgs> changed = (_, args) =>
            {
                if (!session.HasExited) UpdateStatus(args.SelectedText);
            };
            session.Context.Selection.Changed += changed;
            session.Screen.AttachmentChanged += (_, args) =>
            {
                if (!args.IsEffectivelyVisible) session.Context.Selection.Changed -= changed;
            };
            session.KeyDown += (_, key) =>
            {
                switch (key.Key)
                {
                    case "escape": session.Exit(); return;
                    case "f2": table.ColumnFitter = table.ColumnFitter == TextTableColumnFitter.Proportional
                            ? TextTableColumnFitter.Balanced : TextTableColumnFitter.Proportional; break;
                    case "f3": table.ColumnWidthMode = table.ColumnWidthMode == TextTableColumnWidthMode.Full
                            ? TextTableColumnWidthMode.Content : TextTableColumnWidthMode.Full; break;
                    default: return;
                }
                UpdateStatus(table.GetSelectedText());
            };

            void UpdateStatus(string selected) => status.Content =
                $"F2: {table.ColumnFitter} · F3: {table.ColumnWidthMode} · Esc: menu\n" +
                (selected.Length == 0 ? "Drag across table cells to select." : selected.Replace("\t", " | ").Replace("\n", " ↵ "));
        });
    }
}
