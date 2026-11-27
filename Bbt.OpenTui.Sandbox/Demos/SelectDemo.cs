using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox.Demos;

/// <summary>Port of upstream's select-demo on the persistent tree: one focused <see cref="SelectRenderable{TValue}"/>,
/// host-level toggles and a status panel driven by its typed events. Headless runs script the same public operations.</summary>
public sealed class SelectDemo : IDemo
{
    private static readonly SelectOption<string>[] Pages =
    [
        new("Home", "Navigate to the home page", "home"),
        new("Profile", "View and edit your user profile", "profile"),
        new("Settings", "Configure application preferences", "settings"),
        new("Dashboard", "View analytics and key metrics", "dashboard"),
        new("Projects", "Manage your active projects", "projects"),
        new("Reports", "Generate and view detailed reports", "reports"),
        new("Users", "Manage user accounts and permissions", "users"),
        new("Analytics", "Deep dive into usage analytics", "analytics"),
        new("Tools", "Access various utility tools", "tools"),
        new("API Documentation", "Browse API endpoints and examples", "api"),
        new("Help Center", "Find answers to common questions", "help"),
        new("Support", "Contact our support team", "support"),
        new("Billing", "Manage your subscription and billing", "billing"),
        new("Integrations", "Connect with third-party services", "integrations"),
        new("Security", "Configure security settings", "security"),
        new("Notifications", "Manage your notification preferences", "notifications"),
        new("Backup", "Backup and restore your data", "backup"),
        new("Import/Export", "Import or export your data", "import-export"),
        new("Advanced Settings", "Configure advanced options", "advanced"),
        new("About", "Learn more about this application", "about"),
    ];

    private static readonly Color Navigation = Hex(0xffcc00), Activation = Hex(0xff00ff);

    public string Title => "Select menu";
    public string Description => "SelectRenderable: ↑↓ or j/k, Shift+↑↓ fast scroll, Enter activates; f focus, d descriptions, s scroll indicator, w wrap.";

    public void Run(DemoHost host) => host.RunTree(Build);

    private static void Build(TreeSession session)
    {
        RenderContext context = session.Context;
        session.Screen.BackgroundColor = Hex(0x001122);
        session.Screen.Layout = session.Screen.Layout with { Padding = new(1), Gap = 1 };

        Renderable row = new(context) { Layout = new() { FlexDirection = FlexDirection.Row, FlexGrow = 1, Gap = 4 } };
        SelectRenderable<string> select = new(context, "demo-select")
        {
            Options = Pages,
            BackgroundColor = Hex(0x1e293b),
            FocusedBackgroundColor = Hex(0x2d3748),
            TextColor = Hex(0xe2e8f0),
            FocusedTextColor = Hex(0xf7fafc),
            SelectedBackgroundColor = Hex(0x3b82f6),
            SelectedTextColor = Hex(0xffffff),
            DescriptionColor = Hex(0x94a3b8),
            SelectedDescriptionColor = Hex(0xcbd5e1),
            ShowScrollIndicator = true,
            FastScrollStep = 5,
            Layout = new() { Width = 50, FlexShrink = 1 }
        };
        TextRenderable legend = new(context)
        {
            Content = "Key Controls:\n↑/↓ or j/k: Navigate items\nShift+↑/↓: Fast scroll\nEnter: Select item\nF: Toggle focus\n"
                + "D: Toggle descriptions\nS: Toggle scroll indicator\nW: Toggle wrap selection\nQ/Esc: Back to the menu",
            Foreground = Hex(0xaaaaaa),
            Layout = new() { FlexGrow = 1, FlexShrink = 1 }
        };
        row.Add(select);
        row.Add(legend);

        Renderable status = new(context) { Layout = new() { FlexShrink = 0 } }; // The select gives up rows first.
        TextRenderable selection = new(context) { Foreground = Hex(0x00ff00) };
        TextRenderable focus = new(context);
        TextRenderable settings = new(context) { Foreground = Hex(0xcccccc) };
        TextRenderable action = new(context);
        status.Add(selection);
        status.Add(focus);
        status.Add(settings);
        status.Add(action);

        session.Screen.Add(row);
        session.Screen.Add(status);

        string lastAction = "Welcome to SelectRenderable demo! Use the controls to test features.";
        Color lastActionColor = Navigation;
        IDisposable? fade = null;

        void Update()
        {
            selection.Content = select.SelectedOption is { } option
                ? $"Selection: {option.Name} ({option.Value}) - Index: {select.SelectedIndex}"
                : "No selection";
            focus.Content = select.Focused ? "Select element is FOCUSED" : "Select element is BLURRED";
            focus.Foreground = select.Focused ? Hex(0x00ff00) : Hex(0xff0000);
            settings.Content = $"Scroll indicator: {OnOff(select.ShowScrollIndicator)} | Description: {OnOff(select.ShowDescription)} | Wrap: {OnOff(select.WrapSelection)}";
            action.Content = lastAction;
            action.Foreground = lastActionColor;
        }

        void Report(string text)
        {
            lastAction = text;
            lastActionColor = Navigation;
            Update();
        }

        select.SelectionChanged += (_, change) => Report($"Navigation: Moved to \"{change.Option?.Name}\"");
        select.ItemSelected += (_, item) =>
        {
            Report($"*** ACTIVATED: {item.Option.Name} ({item.Option.Value}) ***");
            action.Foreground = lastActionColor = Activation;
            // Upstream resets the highlight after a second. A frame callback lease keeps frames live only until then.
            fade?.Dispose();
            TimeSpan shown = TimeSpan.Zero;
            fade = action.AddFrameCallback(elapsed =>
            {
                shown += elapsed;
                if (shown < TimeSpan.FromSeconds(1)) return;
                fade?.Dispose();
                fade = null;
                lastActionColor = Navigation;
                Update();
            });
        };
        select.GotFocus += (_, _) => Update();
        select.LostFocus += (_, change) => { if (change.Reason != FocusChangeReason.Disposed) Update(); };

        // Host-level keys run before the focused select, as upstream's global keypress handler does.
        session.KeyDown += (_, key) =>
        {
            if ((key.Modifiers & ~KeyModifiers.Shift) != 0) return;
            switch (key.Key)
            {
                case "f":
                    if (select.Focused) select.Blur(); else select.Focus();
                    Report(select.Focused ? "Select element focused" : "Focus removed from select element");
                    break;
                case "d":
                    select.ShowDescription = !select.ShowDescription;
                    Report($"Descriptions {(select.ShowDescription ? "enabled" : "disabled")}");
                    break;
                case "s":
                    select.ShowScrollIndicator = !select.ShowScrollIndicator;
                    Report($"Scroll indicator {(select.ShowScrollIndicator ? "enabled" : "disabled")}");
                    break;
                case "w":
                    select.WrapSelection = !select.WrapSelection;
                    Report($"Wrap selection {(select.WrapSelection ? "enabled" : "disabled")}");
                    break;
                case "q" or "escape":
                    session.Exit();
                    break;
            }
        };

        select.Focus();
        Update();

        if (!session.IsInteractive)
        {
            // The same operations the default key bindings reach: Down three times, Shift+Down, then Enter.
            select.MoveDown(3);
            select.MoveDown(select.FastScrollStep);
            select.SelectCurrent();
        }
    }

    private static string OnOff(bool value) => value ? "on" : "off";

    private static Color Hex(uint rgb) => Color.Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
