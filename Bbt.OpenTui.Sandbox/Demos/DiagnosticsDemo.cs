using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class DiagnosticsDemo : IDemo
{
    public string Title => "Native diagnostics";
    public string Description => "Live frame work and timing with the native statistics overlay. O toggles it; Q goes back.";

    public void Run(DemoHost host)
    {
        IDisposable? ticker = null;
        try
        {
            host.RunTree(session =>
            {
                session.Screen.Layout = session.Screen.Layout with { Padding = new(1) };
                AddLine($"{Title} · OpenTUI {NativeDiagnostics.Version}", Palette.Accent);
                NativeContextLimits limits = NativeDiagnostics.GetContextLimits(session.Context.ResourceContext);
                AddLine($"ABI {NativeDiagnostics.AbiVersion} · Cell limit {limits.MaxRenderCells:N0}");
                NativeAllocatorStats allocator = NativeDiagnostics.GetAllocatorStats(session.Context.ResourceContext);
                AddLine($"Standalone allocations: {allocator.ActiveAllocations:N0}");
                var marker = new TimeToFirstDrawRenderable(session.Context) { Layout = new() { Height = 1 } };
                session.Screen.Add(marker);
                AddLine("O overlay · C corner · H dump hits");
                AddLine("F full repaint · R reset · Q back");
                TextRenderable status = AddLine("Overlay visible", Palette.Success);
                TextRenderable frames = AddLine("Native frames: 0");
                TextRenderable work = AddLine("Frame work: cells 0 / rows 0");
                TextRenderable timing = AddLine("Host timing: 0 ms");
                if (host.Runtime is not { } runtime) return;

                DebugOverlayState previous = runtime.DebugOverlay;
                runtime.ConfigureDebugOverlay(true, DebugOverlayCorner.BottomRight);
                ticker = runtime.OnAnimationTick(4, (_, _, _) => { if (!session.HasExited) RefreshStats(); });
                session.KeyDown += (_, key) =>
                {
                    switch (key.Key)
                    {
                        case "o":
                            runtime.ToggleDebugOverlay();
                            status.Content = runtime.DebugOverlay.Enabled ? "Overlay visible" : "Overlay hidden";
                            break;
                        case "c":
                            bool top = runtime.DebugOverlay.Corner == DebugOverlayCorner.TopRight;
                            runtime.ConfigureDebugOverlay(corner: top ? DebugOverlayCorner.BottomRight : DebugOverlayCorner.TopRight);
                            status.Content = top ? "Corner: bottom right" : "Corner: top right";
                            break;
                        case "h":
                            runtime.DumpHitGrid();
                            status.Content = "Hit grid dump requested";
                            break;
                        case "f":
                            RefreshStats();
                            runtime.RequestFullRepaint();
                            status.Content = "Full repaint requested";
                            break;
                        case "r":
                            runtime.ResetStats();
                            marker.Reset();
                            status.Content = "Host statistics reset";
                            break;
                        case "q" or "escape":
                            runtime.ConfigureDebugOverlay(previous.Enabled, previous.Corner);
                            session.Exit();
                            break;
                    }
                };

                void RefreshStats()
                {
                    RendererStats stats = runtime.GetStats();
                    frames.Content = FormattableString.Invariant($"Native frames: {stats.Native.FrameCount:N0} · Host FPS: {stats.FramesPerSecond}");
                    work.Content = FormattableString.Invariant($"Frame work: cells {stats.Native.CellsUpdated:N0} / rows {stats.Native.FrameWork.RowsDiffed:N0}");
                    timing.Content = FormattableString.Invariant($"Host timing: {stats.LastFrameTime.TotalMilliseconds:0.00} ms");
                }

                TextRenderable AddLine(string text, Color? color = null)
                {
                    TextRenderable line = new(session.Context)
                    {
                        Content = text,
                        Foreground = color ?? Palette.Text,
                        Layout = new() { Width = LayoutValue.Percent(100), Height = 1, FlexShrink = 0 },
                    };
                    session.Screen.Add(line);
                    return line;
                }
            });
        }
        finally { ticker?.Dispose(); }
    }
}
