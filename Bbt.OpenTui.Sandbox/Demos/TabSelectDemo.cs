using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>Upstream tab-select-demo controls, with an application-owned content panel.</summary>
public sealed class TabSelectDemo : IDemo
{
    private static readonly SelectOption<string>[] Pages =
    [
        new("Home", "Welcome to the home page", "home"),
        new("Profile", "Manage your user profile", "profile"),
        new("Settings", "Configure application settings", "settings"),
        new("About", "Learn more about this application", "about"),
        new("Help", "Get help and support", "help"),
        new("Projects", "View and manage your projects", "projects"),
        new("Dashboard", "View analytics and statistics", "dashboard"),
        new("Reports", "Generate and view reports", "reports"),
        new("Users", "Manage user accounts", "users"),
        new("Admin", "Administrative functions", "admin"),
        new("Tools", "Various utility tools", "tools"),
        new("API", "API documentation and testing", "api"),
    ];

    public string Title => "Tab select";
    public string Description => "Horizontal tabs: ←/→ or [/], Enter activates; f focus, u underline, p description, s arrows, w wrap.";

    public void Run(DemoHost host) => host.RunTree(Build);

    private static void Build(TreeSession session)
    {
        RenderContext context = session.Context;
        session.Screen.BackgroundColor = Color.Rgb(0, 0x11, 0x22);
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };
        TabSelectRenderable<string> tabs = new(context, "main-tabs")
        {
            Options = Pages,
            TabWidth = 12,
            BackgroundColor = Color.Rgb(0x1e, 0x29, 0x3b),
            FocusedBackgroundColor = Color.Rgb(0x2d, 0x37, 0x48),
            SelectedBackgroundColor = Color.Rgb(0x3b, 0x82, 0xf6),
            SelectedTextColor = Color.White,
            Layout = new() { FlexShrink = 0 }
        };
        BoxRenderable panel = new(context, "content-panel")
        {
            BorderStyle = BorderStyle.Rounded,
            Title = " Application-owned content ",
            Layout = new() { FlexGrow = 1, Padding = new(1), Overflow = Overflow.Hidden }
        };
        TextRenderable content = new(context);
        panel.Add(content);
        TextRenderable status = new(context) { Layout = new() { FlexShrink = 0 } };
        TextRenderable legend = new(context)
        {
            Content = "←/→ or [/]: navigate | Enter: activate | F: focus | U: underline | P: description | S: arrows | W: wrap | Esc/Q: back",
            Foreground = Color.Rgb(0xaa, 0xaa, 0xaa),
            Layout = new() { FlexShrink = 0 }
        };
        session.Screen.Add(tabs);
        session.Screen.Add(panel);
        session.Screen.Add(status);
        session.Screen.Add(legend);
        string lastSelected = "none (press Enter)";

        void Update()
        {
            status.Content = $"Highlighted: {tabs.SelectedOption?.Name} ({tabs.SelectedIndex}) | Last activated: {lastSelected}\n"
                + $"{(tabs.Focused ? "FOCUSED" : "BLURRED")} | Underline: {tabs.ShowUnderline} | Description: {tabs.ShowDescription} | Arrows: {tabs.ShowScrollArrows} | Wrap: {tabs.WrapSelection}";
        }

        void ShowPage(SelectOption<string>? option) => content.Content = option is null ? "No page" :
            $"{option.Name}\n\n{option.Description}\n\nRoute: /{option.Value}\n\n"
            + "This panel is a sibling of the tab strip. The application switches its content on SelectionChanged; Enter reports a separate activation.";

        tabs.SelectionChanged += (_, change) => { ShowPage(change.Option); Update(); };
        tabs.ItemSelected += (_, item) => { lastSelected = $"{item.Option.Name} ({item.Option.Value})"; Update(); };
        tabs.GotFocus += (_, _) => Update();
        tabs.LostFocus += (_, change) => { if (change.Reason != FocusChangeReason.Disposed) Update(); };
        session.KeyDown += (_, key) =>
        {
            if ((key.Modifiers & ~KeyModifiers.Shift) != 0) return;
            switch (key.Key)
            {
                case "f": if (tabs.Focused) tabs.Blur(); else tabs.Focus(); break;
                case "u": tabs.ShowUnderline = !tabs.ShowUnderline; break;
                case "p": tabs.ShowDescription = !tabs.ShowDescription; break;
                case "s": tabs.ShowScrollArrows = !tabs.ShowScrollArrows; break;
                case "w": tabs.WrapSelection = !tabs.WrapSelection; break;
                case "q" or "escape": session.Exit(); return;
            }
            Update();
        };
        ShowPage(tabs.SelectedOption);
        tabs.Focus();
        Update();
        if (!session.IsInteractive)
        {
            tabs.MoveRight();
            tabs.MoveRight();
            tabs.SelectCurrent();
        }
    }
}
