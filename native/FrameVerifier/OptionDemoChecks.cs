using Bbt.OpenTui.Sandbox;
using Bbt.OpenTui.Sandbox.Demos;
using Bbt.OpenTui.Tests.Integration;

internal static class OptionDemoChecks
{
    // The full sandbox still depends on standalone Yoga. These exact sandbox sources
    // can run under trimming/AOT with an explicit catalog in the focused verifier.
    internal static void RunSandbox(string[] args)
    {
        IDemo[] demos = [new ASCIIFontDemo(), new BouncingBallDemo(), new DiagnosticsDemo(), new EditorDemo(), new PostProcessingDemo(), new SelectDemo(), new TabSelectDemo(), new TerminalControlsDemo(), new TimelineDemo()];
        demos = demos.OrderBy(demo => demo.Title, StringComparer.OrdinalIgnoreCase).ToArray();
        if (args is ["--list"])
        {
            foreach (IDemo demo in demos) Console.WriteLine($"{demo.Id,-24} {demo.Title}");
            return;
        }

        if (args is ["--demo", var id, "--interactive"])
        {
            IDemo demo = demos.Single(demo => demo.Id == id);
            using DemoHost single = DemoHost.CreateTerminal();
            try { if (!single.SessionEnded) demo.Run(single); }
            catch (DemoSessionEndedException) { }
            return;
        }
        if (args.Length != 0) throw new ArgumentException("Unsupported focused sandbox arguments.", nameof(args));

        using DemoHost host = DemoHost.CreateTerminal();
        new Menu(demos).Run(host);
    }

    internal static (string Name, Func<Task> Run)[] Cases()
    {
        SelectRenderableTests select = new();
        TabSelectRenderableTests tabs = new();
        const string scroll = nameof(select.ScrollIndicatorTracksTheVisibleWindow);
        const string narrow = nameof(tabs.NarrowWidthsKeepOneActiveTabAndBoundedArrows);
        const string zero = nameof(tabs.ZeroColumnClustersCannotCorruptLabelsOrAdjacentSlots);
        return
        [
            SelectSync(select.DefaultsFollowUpstream),
            SelectSync(select.IndexAssignmentClampsToTheOptionsPresent),
            SelectCase(select.KeyboardNavigationUsesTheProductionDecoderAndFocusRouting),
            SelectCase(select.KeyRepeatsNavigateButReleasesDoNot),
            SelectSync(select.SelectionAndActivationAreSeparateTypedEvents),
            SelectSync(select.WrappingJumpsToTheOppositeEndLikeUpstream),
            SelectCase(select.HandlersInterceptTheDefaultIndependentlyOfPropagation),
            SelectCase(select.AKeyThatMovesFocusIsNotReusedByTheNextSelect),
            SelectCase(select.CustomBindingsAndAliasesMergeWithDefaults),
            SelectCase(select.PaintsIndicatorDescriptionsAndFocusStyles),
            SelectCase(select.NativeParentPaddingPlacesWideText),
            SelectCase(select.RecordedFittingKeepsWideTextOffTheThumbAndOutOfAncestorClip),
            SelectCase(select.TallClippedSelectRecordsOnlyThePreparedViewportRows),
            ($"Select/{scroll}/0", () => select.ScrollIndicatorTracksTheVisibleWindow(0, 1)),
            ($"Select/{scroll}/2", () => select.ScrollIndicatorTracksTheVisibleWindow(2, 1)),
            ($"Select/{scroll}/7", () => select.ScrollIndicatorTracksTheVisibleWindow(7, 2)),
            ($"Select/{scroll}/12", () => select.ScrollIndicatorTracksTheVisibleWindow(12, 3)),
            ($"Select/{scroll}/17", () => select.ScrollIndicatorTracksTheVisibleWindow(17, 4)),
            ($"Select/{scroll}/19", () => select.ScrollIndicatorTracksTheVisibleWindow(19, 4)),
            SelectCase(select.AnInitialOffscreenSelectionIsScrolledIntoView),
            SelectCase(select.SmallHeightsKeepTheSelectedOptionVisible),
            SelectCase(select.ResizingRecentersTheWindowWithoutSelectionEvents),
            SelectCase(select.ReplacingOptionsClampsTheIndexAndRedraws),
            SelectSync(select.DisposingTheSelectInAHandlerEndsDelivery),
            SelectCase(select.OffscreenOriginsUseNativeSignedClipping),
            SelectCase(select.PortedSelectDemoKeyboardFlow),
            TabSync(tabs.DefaultsAndOptionsUseTheSelectContract),
            TabCase(tabs.RawHorizontalKeysAliasesAndActivationUseFocusedDispatch),
            TabCase(tabs.HostAndWidgetListenersCanPreventDefaults),
            TabCase(tabs.CustomBindingsAndAliasesRebuildWithoutLosingOtherDefaults),
            TabSync(tabs.ReplacementAndWrapOnlyNotifyEffectiveChanges),
            TabCase(tabs.BothWidgetsRepaintReplacementsWithoutAnActiveOptionChange),
            TabCase(tabs.RecordedWidgetsRetainUnchangedRowsAndPublishedHits),
            TabSync(tabs.ReentrantEventsKeepSnapshotsAndDisposalStopsLaterListeners),
            TabCase(tabs.PaintsFocusSelectedUnderlineAndDescriptionStyles),
            TabCase(tabs.IntrinsicHeightFollowsFlagsWhileExplicitHeightCanClip),
            TabCase(tabs.WindowRecentersOnResizeTabWidthAndReplacementWithoutExtraEvents),
            ($"TabSelect/{narrow}/1", () => tabs.NarrowWidthsKeepOneActiveTabAndBoundedArrows(1, "›")),
            ($"TabSelect/{narrow}/2", () => tabs.NarrowWidthsKeepOneActiveTabAndBoundedArrows(2, " ›")),
            ($"TabSelect/{narrow}/3", () => tabs.NarrowWidthsKeepOneActiveTabAndBoundedArrows(3, " …›")),
            ($"TabSelect/{narrow}/7", () => tabs.NarrowWidthsKeepOneActiveTabAndBoundedArrows(7, " Tab 0›")),
            TabCase(tabs.PartialUnusedWidthDoesNotDrawAnExtraTab),
            TabCase(tabs.UnicodeTruncationUsesCellsAndPreservesWholeGraphemes),
            TabCase(tabs.OversizedVisibleTabLabelsPaintWithoutChangingTheOriginalOption),
            TabCase(tabs.WhollyClippedTabLabelDoesNotChangeTheRecordingUntilRevealed),
            ($"TabSelect/{nameof(tabs.FittingUsesTheSessionsNativeWidthMethod)}/unicode", () => tabs.FittingUsesTheSessionsNativeWidthMethod(WidthMethod.Unicode, " 👩‍💻!")),
            ($"TabSelect/{nameof(tabs.FittingUsesTheSessionsNativeWidthMethod)}/wcwidth", () => tabs.FittingUsesTheSessionsNativeWidthMethod(WidthMethod.WcWidth, " …")),
            ($"TabSelect/{zero}/zwsp-middle", () => tabs.ZeroColumnClustersCannotCorruptLabelsOrAdjacentSlots("ab\u200Bcdef", "abcdef")),
            ($"TabSelect/{zero}/joiner-middle", () => tabs.ZeroColumnClustersCannotCorruptLabelsOrAdjacentSlots("ab\u2060cdef", "abcdef")),
            ($"TabSelect/{zero}/leading-accent", () => tabs.ZeroColumnClustersCannotCorruptLabelsOrAdjacentSlots("\u0301abcdef", "abcdef")),
            ($"TabSelect/{zero}/trailing", () => tabs.ZeroColumnClustersCannotCorruptLabelsOrAdjacentSlots("abcdef\u200B", "abcdef")),
            ($"TabSelect/{zero}/leading", () => tabs.ZeroColumnClustersCannotCorruptLabelsOrAdjacentSlots("\u200Babcdef", "abcdef")),
            ($"TabSelect/{zero}/empty", () => tabs.ZeroColumnClustersCannotCorruptLabelsOrAdjacentSlots("\u200B\u2060\u0301", "")),
            TabCase(tabs.ParentPaddingAncestorClipOpacityAndOffscreenOriginsUseNativeGeometry),
            TabCase(tabs.PortedDemoKeysAndApplicationOwnedContentKeepSelectionSeparateFromActivation),
            Sync("Select/Sandbox/select-menu", () => Demo(new SelectDemo(), "ACTIVATED: Tools (tools)", "Key Controls")),
            Sync("TabSelect/Sandbox/tab-select", () => Demo(new TabSelectDemo(), "Route: /settings", "Last activated: Settings (settings)")),
            Sync("Timeline/Sandbox/timeline", () => Demo(new TimelineDemo(), "Timeline: Space pause/resume", "Outbound")),
        ];
    }

    private static (string, Func<Task>) SelectCase(Func<Task> test) => ($"Select/{test.Method.Name}", test);
    private static (string, Func<Task>) TabCase(Func<Task> test) => ($"TabSelect/{test.Method.Name}", test);
    private static (string, Func<Task>) SelectSync(Action test) => Sync($"Select/{test.Method.Name}", test);
    private static (string, Func<Task>) TabSync(Action test) => Sync($"TabSelect/{test.Method.Name}", test);
    private static (string, Func<Task>) Sync(string name, Action test) => (name, () => { test(); return Task.CompletedTask; });

    private static void Demo(IDemo demo, string first, string second)
    {
        using DemoHost host = DemoHost.CreateHeadless(80, 24, 1);
        demo.Run(host);
        string frame = host.Capture().ToPlainText();
        StringAssert.Contains(frame, first);
        StringAssert.Contains(frame, second);
    }
}
