using Bbt.OpenTui.Fonts;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class ASCIIFontDemo : IDemo
{
    public string Id => "ascii-font";
    public string Title => "Bitmap fonts";
    public string Description => "Drag across the banner to copy its letters. Up/Down and Enter change its face; F2 changes menu labels.";

    public void Run(DemoHost host)
    {
        if (!host.RequireSize(35, 17)) { Ui.WaitForExit(host); return; }
        host.RunTree(session =>
        {
            var status = new TextRenderable(session.Context) { Selectable = false, Layout = new() { Height = 2, FlexShrink = 0 } };
            var art = new ASCIIFontRenderable(session.Context, CFonts.Block)
            {
                Text = "OPEN",
                Colors = [Color.Rgb(0x8b, 0xe9, 0xfd), Color.Rgb(0xff, 0x79, 0xc6)],
                SelectionBackground = Palette.Selection, SelectionForeground = Color.White,
            };
            var choices = new SelectRenderable<ASCIIFontFace>(session.Context)
            {
                Options =
                [
                    new(nameof(CFonts.Tiny), "", CFonts.Tiny), new(nameof(CFonts.Block), "", CFonts.Block),
                    new(nameof(CFonts.Shade), "", CFonts.Shade), new(nameof(CFonts.Slick), "", CFonts.Slick),
                    new(nameof(CFonts.Huge), "", CFonts.Huge), new(nameof(CFonts.Grid), "", CFonts.Grid),
                    new(nameof(CFonts.Pallet), "", CFonts.Pallet),
                ],
                Font = CFonts.Tiny, SelectedIndex = 1,
                ShowDescription = false, ShowScrollIndicator = true,
                Layout = new() { FlexGrow = 1, MinHeight = 2, Width = 33 },
            };
            session.Screen.Add(status);
            session.Screen.Add(art);
            session.Screen.Add(choices);
            Update("");
            choices.Focus();
            choices.ItemSelected += (_, item) => { art.Font = item.Option.Value; Update(""); };

            EventHandler<SelectionChangedEventArgs> changed = (_, args) => { if (!session.HasExited) Update(args.SelectedText); };
            session.Context.Selection.Changed += changed;
            session.Screen.AttachmentChanged += (_, args) =>
            {
                if (!args.IsEffectivelyVisible) session.Context.Selection.Changed -= changed;
            };
            session.KeyDown += (_, key) =>
            {
                if (key.Key is "q" or "escape") session.Exit();
                if (key.Key == "f2") choices.Font = choices.Font is null ? CFonts.Tiny : null;
            };

            void Update(string copy) => status.Content = $"Bitmap fonts: {choices.Options.First(option => option.Value == art.Font).Name} · Enter picks a face · F2 toggles menu art\n" +
                (copy.Length == 0 ? "Drag across the banner to select source text." : $"Selected: {copy}");
        });
    }
}
