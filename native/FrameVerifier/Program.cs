using Bbt.OpenTui.Tests.Integration;
using Bbt.OpenTui.Tests.Input;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Tests.Rendering;
using Bbt.OpenTui.Sandbox;
using Bbt.OpenTui.Sandbox.Demos;

if (args is ["--terminal-lifecycle", var mode]) { await TerminalLifecycleCheck.RunAsync(mode); return; }
if (args is ["--terminal-parser-startup", var parserMode]) { await TerminalParserStartupCheck.RunAsync(Enum.Parse<TerminalInputParserMode>(parserMode)); return; }
if (args is ["--diagnostics-env", var overlay]) { await RenderingDiagnosticsTests.CheckEnvironmentAsync(bool.Parse(overlay)); return; }
if (args is ["--diagnostics-dump"]) { await RenderingDiagnosticsTests.CheckPresentedHitDumpAsync(); return; }
if (args is ["--console-overlay", "--verify"]) { Environment.ExitCode = await ConsoleOverlayExample.RunAsync(verify: true); return; }
if (args.Contains("--host-check")) { Environment.ExitCode = await HostedTreeCheck.RunAsync(args.Contains("--interactive"), args.Contains("--fail-handler")); return; }
if (args.Contains("--protocol-check")) { Environment.ExitCode = await ProtocolScreenCheck.RunAsync(args.Contains("--verify")); return; }
if (args.Contains("--palette-check")) { Environment.ExitCode = await TerminalPaletteCheck.RunAsync(args); return; }
if (args is ["--memory-terminal-controls-check"]) { await UninitializedTerminalControlsCheck.RunMemoryAsync(); return; }
if (args is ["--stdout-terminal-controls-check", "baseline" or "controls"])
{ await UninitializedTerminalControlsCheck.RunStdoutAsync(args[1] == "controls"); return; }
if (args.Contains("--input-check")) { Environment.ExitCode = await KeyboardScreenCheck.RunAsync(); return; }
if (args is ["--split-mode"] or ["--streaming-footer"])
{ Environment.ExitCode = await SplitFooterExample.RunAsync(streaming: args[0] == "--streaming-footer"); return; }
if (args is ["--sandbox", .. var sandboxArgs]) { OptionDemoChecks.RunSandbox(sandboxArgs); return; }
if (args is ["--text-demo-snapshot", var demoName])
{
    IDemo demo = demoName switch { "styled-text" => new StyledTextDemo(), "text-nodes" => new TextNodesDemo(), _ => throw new ArgumentException("Unknown text demo.") };
    using DemoHost host = DemoHost.CreateHeadless(80, 24, 1);
    demo.Run(host);
    Console.WriteLine(new FrameSnapshot(host.Capture()).Serialize());
    return;
}
if (args.Contains("--drag-pty"))
{
    using (DemoHost host = DemoHost.CreateTerminal()) new DragDemo().Run(host);
    Console.WriteLine("DRAG-DEMO-RESTORED");
    return;
}
if (args is ["--selection-pty"])
{
    using (DemoHost host = DemoHost.CreateTerminal())
    {
        bool ready = false;
        var runtime = host.Runtime!;
        runtime.FrameRendered += (_, _) =>
        {
            if (ready || runtime.Root.FindDescendantById("selection-badge") is not { } badge) return;
            var bounds = badge.Bounds;
            if (!ReferenceEquals(runtime.Context.HitTest(new(bounds.X + 1, bounds.Y)), badge)) return;
            ready = true;
            Console.Error.WriteLine($"SELECTION-DEMO-READY {bounds.X + 2} {bounds.Y + 1}");
        };
        new TextSelectionDemo().Run(host);
    }
    Console.WriteLine("SELECTION-DEMO-RESTORED");
    return;
}

var frames = new FrameSchedulingTests();
var animation = new AnimationTests();
var post = new PostProcessingTests();
var headless = new HeadlessDriverTests();
var testing = new TestingPackageTests();
var diagnostics = new RenderingDiagnosticsTests();
var consoleOverlay = new ConsoleOverlayTests();
var box = new NativeBoxTests();
var golden = new GoldenTests();
var styled = new StyledTextRenderableTests();
var documentStyling = new DocumentStylingRenderTests();
var text = new NativeTextRenderableTests();
var lineNumbers = new LineNumberRenderableTests();
var diff = new DiffRenderableTests();
var tables = new TextTableRenderableTests();
var markdown = new MarkdownRenderableTests();
var asciiFonts = new ASCIIFontRenderableTests();
var nativeImages = new NativeImageTests();
var nativeAudio = new NativeAudioEngineTests();
var icy = new IcyStreamDemuxerTests();
var imageRenderables = new ImageRenderableTests();
var videos = new VideoRenderableTests();
var embeddedTerminal = new EmbeddedTerminalTests();
var pluginSlots = new PluginSlotTests();
var kittyImages = new KittyImageTransportTests();
var lifecycle = new LifecycleTests();
var recorded = new RecordedPaintTests();
var drawing = new BufferDrawingTests();
var pointer = new PointerRoutingTests();
var focus = new FocusDispatchTests();
var renderer = new RendererTests();
var protocol = new HostedProtocolTests();
var input = new HostedInputTests();
var terminal = new HostedTerminalLifecycleTests();
var controls = new TerminalControlTests();
var palette = new TerminalPaletteTests();
var clipboard = new ClipboardTests();
var parser = new TerminalInputParserTests();
var protocolParser = new TerminalProtocolParserTests();
var parserHost = new HostedInputParserModeTests();
var editor = new EditBufferRenderableTests();
var field = new InputRenderableTests();
var keymap = new OpenTuiKeymapTests();
var slider = new SliderRenderableTests();
var bar = new ScrollBarRenderableTests();
var scroll = new ScrollBoxRenderableTests();
var scrollLifecycle = new ScrollLifecycleTests();
var selection = new SelectionTests();
var splitFooter = new SplitFooterTests();
(string Name, Func<Task> Run)[] cases =
[
    ($"PluginSlots/{nameof(pluginSlots.ModesAndReorderingUseNativePlacementAndKeepRetainedIdentity)}", pluginSlots.ModesAndReorderingUseNativePlacementAndKeepRetainedIdentity),
    ($"PluginSlots/{nameof(pluginSlots.SetupRollbackBatchReplacementAndDisposeFailuresAreObservable)}", pluginSlots.SetupRollbackBatchReplacementAndDisposeFailuresAreObservable),
    ($"PluginSlots/{nameof(pluginSlots.BatchedSameIdReplacementSetsUpAfterBorrowedNodesDetachAndOldPluginDisposes)}", pluginSlots.BatchedSameIdReplacementSetsUpAfterBorrowedNodesDetachAndOldPluginDisposes),
    ($"PluginSlots/{nameof(pluginSlots.PluginLifecycleCanMeasureDuringBatchedReplacement)}", pluginSlots.PluginLifecycleCanMeasureDuringBatchedReplacement),
    Test($"PluginSlots/{nameof(pluginSlots.SameIdRegistrationsFromSetupAndDisposeRespectTheRetiringRegistration)}", pluginSlots.SameIdRegistrationsFromSetupAndDisposeRespectTheRetiringRegistration),
    ($"PluginSlots/{nameof(pluginSlots.SetupFailureObserverCanRegisterSameIdAfterRollback)}", pluginSlots.SetupFailureObserverCanRegisterSameIdAfterRollback),
    ($"PluginSlots/{nameof(pluginSlots.BrokenWinnerUsesPlaceholderOrFallbackWithoutTryingTheRunnerUp)}", pluginSlots.BrokenWinnerUsesPlaceholderOrFallbackWithoutTryingTheRunnerUp),
    ($"PluginSlots/{nameof(pluginSlots.RepeatedRenderFailureRetainsTheMountedPlaceholder)}", pluginSlots.RepeatedRenderFailureRetainsTheMountedPlaceholder),
    ($"PluginSlots/{nameof(pluginSlots.BorrowedNodesDetachBeforeCleanupAndCanReturnAsWinner)}", pluginSlots.BorrowedNodesDetachBeforeCleanupAndCanReturnAsWinner),
    ($"PluginSlots/{nameof(pluginSlots.ReentrantRegistrationAndRenderDoNotPublishSupersededNodes)}", pluginSlots.ReentrantRegistrationAndRenderDoNotPublishSupersededNodes),
    ($"PluginSlots/{nameof(pluginSlots.RemovingDuringActivationCleansBothMountsBeforePluginDisposal)}", pluginSlots.RemovingDuringActivationCleansBothMountsBeforePluginDisposal),
    ($"PluginSlots/{nameof(pluginSlots.DisposingAncestorProcessesSiblingRemovalsWithoutMountingNewContributions)}", pluginSlots.DisposingAncestorProcessesSiblingRemovalsWithoutMountingNewContributions),
    ($"PluginSlots/{nameof(pluginSlots.MarkdownRetiringSlotProcessesFocusLossRemovalsWithoutRenderingReplacement)}", pluginSlots.MarkdownRetiringSlotProcessesFocusLossRemovalsWithoutRenderingReplacement),
    Test($"PluginSlots/{nameof(pluginSlots.RejectsWrongSourcesAndReleasesEveryAcceptedNodeAfterPartialFailure)}", pluginSlots.RejectsWrongSourcesAndReleasesEveryAcceptedNodeAfterPartialFailure),
    ($"PluginSlots/{nameof(pluginSlots.SceneCloseDisposesUnusedRegistriesAndMountHooksOnTheOwner)}", pluginSlots.SceneCloseDisposesUnusedRegistriesAndMountHooksOnTheOwner),
    ($"PluginSlots/{nameof(pluginSlots.RejectedRecordingRetirementDoesNotLeavePartialIntents)}", pluginSlots.RejectedRecordingRetirementDoesNotLeavePartialIntents),
    Test("PluginSlots/Sandbox/plugin-slots", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(80, 24, 1);
        new PluginSlotsDemo().Run(host);
        StringAssert.Contains(host.Capture().ToPlainText(), "Host ready  Sync on  Count 1  [alerts unavailable]");
    }),
    ($"Console/{nameof(consoleOverlay.TerminalCapturesBothWritersWhileHiddenAndRestoresTheOriginals)}", consoleOverlay.TerminalCapturesBothWritersWhileHiddenAndRestoresTheOriginals),
    ($"Console/{nameof(consoleOverlay.NativeOverlayFollowsPostProcessingAndOwnsOnlyItsPresentedInput)}", consoleOverlay.NativeOverlayFollowsPostProcessingAndOwnsOnlyItsPresentedInput),
    ($"Console/{nameof(consoleOverlay.ScrollAndResizeUseBoundedCapturedHistory)}", consoleOverlay.ScrollAndResizeUseBoundedCapturedHistory),
    ($"Console/{nameof(consoleOverlay.ABlockedRestorationKeepsCaptureAndRejectsASecondTerminalOwner)}", consoleOverlay.ABlockedRestorationKeepsCaptureAndRejectsASecondTerminalOwner),
    ($"Console/{nameof(consoleOverlay.SuspendReleasesWritersAndOnlySuccessfulResumeCanReacquireThem)}", consoleOverlay.SuspendReleasesWritersAndOnlySuccessfulResumeCanReacquireThem),
    ($"Console/{nameof(consoleOverlay.PreCancellationAndSetupTransportFailureRestoreWriters)}", consoleOverlay.PreCancellationAndSetupTransportFailureRestoreWriters),
    ($"Console/{nameof(consoleOverlay.DisabledHostIsInertAndNativeWriterCanLogIntoAVisibleOverlay)}", consoleOverlay.DisabledHostIsInertAndNativeWriterCanLogIntoAVisibleOverlay),
    ($"Console/{nameof(consoleOverlay.OverlayCanExplicitlyCopyThroughTheCheckedClipboard)}", consoleOverlay.OverlayCanExplicitlyCopyThroughTheCheckedClipboard),
    ($"Console/{nameof(consoleOverlay.CopySubscriberThatStopsTheHostCannotDeliverToLaterSubscribers)}", consoleOverlay.CopySubscriberThatStopsTheHostCannotDeliverToLaterSubscribers),
    ($"Console/{nameof(consoleOverlay.ConsoleReflowsAfterALateNativeWidthReply)}", consoleOverlay.ConsoleReflowsAfterALateNativeWidthReply),
    ($"Console/{nameof(consoleOverlay.AnOwnerClosedOutsideTheHostStillReleasesCapture)}", consoleOverlay.AnOwnerClosedOutsideTheHostStillReleasesCapture),
    ($"Console/{nameof(consoleOverlay.SplitFooterKeepsTheConsoleAndExplicitExternalOutputSeparate)}", consoleOverlay.SplitFooterKeepsTheConsoleAndExplicitExternalOutputSeparate),
    ($"Console/{nameof(consoleOverlay.ReopeningAnUnchangedConsoleReturnsFromHomeToTheTail)}", consoleOverlay.ReopeningAnUnchangedConsoleReturnsFromHomeToTheTail),
    ($"Console/{nameof(consoleOverlay.LoggerRetainsOnlyABoundedUnicodePrefixOfItsCategory)}", consoleOverlay.LoggerRetainsOnlyABoundedUnicodePrefixOfItsCategory),
    .. new[] { 1, 2, 7 }.Select(height =>
        ($"Console/{nameof(consoleOverlay.FailureFrameReservesRowsForTheLeadingExceptionBeforeRecentLogs)}/{height}",
            (Func<Task>)(() => consoleOverlay.FailureFrameReservesRowsForTheLeadingExceptionBeforeRecentLogs(height)))),
    .. new[] { false, true }.Select(flag =>
        ($"Console/{nameof(consoleOverlay.CopyUsesThePresentedSelectionWhileAnIncompatibleDraftIsPending)}/{flag}",
            (Func<Task>)(() => consoleOverlay.CopyUsesThePresentedSelectionWhileAnIncompatibleDraftIsPending(flag)))),
    .. new[] { false, true }.Select(flag =>
        ($"Console/{nameof(consoleOverlay.ConcurrentStopObservesAnAcceptedFinishTurnRejectedByContextDestruction)}/{flag}",
            (Func<Task>)(() => consoleOverlay.ConcurrentStopObservesAnAcceptedFinishTurnRejectedByContextDestruction(flag)))),
    .. new[] { false, true }.Select(flag =>
        ($"Console/{nameof(consoleOverlay.OwnerlessShutdownFaultsAdmittedSuspendAndResumeWaiters)}/{flag}",
            (Func<Task>)(() => consoleOverlay.OwnerlessShutdownFaultsAdmittedSuspendAndResumeWaiters(flag)))),
    ($"Console/{nameof(consoleOverlay.UnhandledFailurePresentsAQuietDiagnosticAndPreservesTheRunError)}/Disabled", () => consoleOverlay.UnhandledFailurePresentsAQuietDiagnosticAndPreservesTheRunError("Post", false)),
    .. new[] { "Post", "Presentation", "PostProcessSubscriber", "Measurement" }.Select(site =>
        ($"Console/{nameof(consoleOverlay.UnhandledFailurePresentsAQuietDiagnosticAndPreservesTheRunError)}/{site}",
            (Func<Task>)(() => consoleOverlay.UnhandledFailurePresentsAQuietDiagnosticAndPreservesTheRunError(site, true)))),
    ("PostProcessing/Scanlines", () => post.ColorFiltersPreservePackedIntentAndAlpha("scanlines", 100, 50, 150, 40, 20, 10)),
    ("PostProcessing/Invert", () => post.ColorFiltersPreservePackedIntentAndAlpha("invert", 155, 205, 105, 48, 88, 108)),
    ("PostProcessing/Noise", () => post.ColorFiltersPreservePackedIntentAndAlpha("noise", 75, 37, 112, 60, 30, 15)),
    ("PostProcessing/Brightness", () => post.ColorFiltersPreservePackedIntentAndAlpha("brightness", 164, 114, 214, 112, 72, 52)),
    ("PostProcessing/Gain", () => post.ColorFiltersPreservePackedIntentAndAlpha("gain", 50, 25, 75, 40, 20, 10)),
    ("PostProcessing/Saturation", () => post.ColorFiltersPreservePackedIntentAndAlpha("saturation", 88, 63, 113, 65, 45, 35)),
    ($"PostProcessing/{nameof(post.MatricesUseNativeMaskAndRgbaBlendSemantics)}", post.MatricesUseNativeMaskAndRgbaBlendSemantics),
    ($"PostProcessing/{nameof(post.ChromaticAberrationSamplesTheOriginalRowAndKeepsWideTextIntact)}", post.ChromaticAberrationSamplesTheOriginalRowAndKeepsWideTextIntact),
    ($"PostProcessing/{nameof(post.AsciiArtUsesLuminanceAndCheckedClippingWithoutBreakingUnicode)}", post.AsciiArtUsesLuminanceAndCheckedClippingWithoutBreakingUnicode),
    Test($"PostProcessing/{nameof(post.AsciiArtKeepsNativeImageTagsAndTransformsTheirColorPlanes)}", post.AsciiArtKeepsNativeImageTagsAndTransformsTheirColorPlanes),
    ($"PostProcessing/{nameof(post.VignetteUsesCornerAttenuationAndOneWeightForWideGlyphs)}", post.VignetteUsesCornerAttenuationAndOneWeightForWideGlyphs),
    ($"PostProcessing/{nameof(post.CloudsApplySeededPerlinAttenuationToBackgroundOnly)}", post.CloudsApplySeededPerlinAttenuationToBackgroundOnly),
    ($"PostProcessing/{nameof(post.FlamesBlendThePinnedHeatGradientIntoBackgroundOnly)}", post.FlamesBlendThePinnedHeatGradientIntoBackgroundOnly),
    ($"PostProcessing/{nameof(post.CrtRollingBarUsesManualTimeAndFreshlyPaintedCells)}", post.CrtRollingBarUsesManualTimeAndFreshlyPaintedCells),
    ($"PostProcessing/{nameof(post.CrtRollingBarUsesSignedRemainderWhenSpeedIsNegativeOrReverses)}", post.CrtRollingBarUsesSignedRemainderWhenSpeedIsNegativeOrReverses),
    ($"PostProcessing/{nameof(post.RainbowTextKeepsWideContinuationsAndAdvancesHue)}", post.RainbowTextKeepsWideContinuationsAndAdvancesHue),
    ($"PostProcessing/{nameof(post.BloomUsesOriginalBrightSourcesAndClippedRadius)}", post.BloomUsesOriginalBrightSourcesAndClippedRadius),
    ($"PostProcessing/{nameof(post.DistortionMovesPlainCellsWithTheirPackedColorsButSkipsWideRows)}", post.DistortionMovesPlainCellsWithTheirPackedColorsButSkipsWideRows),
    ($"PostProcessing/{nameof(post.DistortionWrapsLargeShiftsRespectsClipAndPreservesColorIntentOnRecolor)}", post.DistortionWrapsLargeShiftsRespectsClipAndPreservesColorIntentOnRecolor),
    ($"PostProcessing/{nameof(post.CharacterEffectsPreserveRealHyperlinks)}", post.CharacterEffectsPreserveRealHyperlinks),
    ($"PostProcessing/{nameof(post.AThrowInsideTheQualifiedLeaseCancelsTheFrameAndTheSameHostCanRetry)}", post.AThrowInsideTheQualifiedLeaseCancelsTheFrameAndTheSameHostCanRetry),
    ("PostProcessing/SplitRetry/removal", () => post.FailedSplitDraftKeepsTheFifoAndRecoveryRespectsTheResizeFence("remove")),
    ("PostProcessing/SplitRetry/resize", () => post.FailedSplitDraftKeepsTheFifoAndRecoveryRespectsTheResizeFence("resize")),
    ("PostProcessing/SplitRetry/removal-and-resize", () => post.FailedSplitDraftKeepsTheFifoAndRecoveryRespectsTheResizeFence("both")),
    ("PostProcessing/Selection/unchanged", () => post.CancelledDraftKeepsSelectionOnlyForStillPresentedGeometry("none")),
    ("PostProcessing/Selection/content-changed", () => post.CancelledDraftKeepsSelectionOnlyForStillPresentedGeometry("content")),
    ("PostProcessing/Selection/native-measurement", () => post.CancelledDraftKeepsSelectionOnlyForStillPresentedGeometry("measure")),
    ("PostProcessing/Animation/observed-rate", () => post.AFailedDoneDraftEnrollsOnlyCurrentNativeAnimationObservations(false)),
    ("PostProcessing/Animation/rate-superseded", () => post.AFailedDoneDraftEnrollsOnlyCurrentNativeAnimationObservations(true)),
    ($"PostProcessing/{nameof(post.FailedCallbackRequestsDoNotSpinButFailureHandlerRequestsCanRetry)}", post.FailedCallbackRequestsDoNotSpinButFailureHandlerRequestsCanRetry),
    ($"PostProcessing/{nameof(post.OwnerScopedCallbacksSeeNativePlaybackAndRunInStableRegistrationOrder)}", post.OwnerScopedCallbacksSeeNativePlaybackAndRunInStableRegistrationOrder),
    ($"PostProcessing/{nameof(post.LowLevelLeaseCannotCommitUntilReleasedAndRejectsRevokedStorage)}", post.LowLevelLeaseCannotCommitUntilReleasedAndRejectsRevokedStorage),
    ($"Diagnostics/{nameof(diagnostics.InitialResizeReportsDeferredStartupUntilTheSchedulerIsReady)}", diagnostics.InitialResizeReportsDeferredStartupUntilTheSchedulerIsReady),
    ($"Diagnostics/{nameof(diagnostics.RetainedIdleSmallAndForcedFramesReportActualWork)}", diagnostics.RetainedIdleSmallAndForcedFramesReportActualWork),
    ($"Diagnostics/{nameof(diagnostics.PendingStatisticsResetAndMemoryFollowPresentation)}", diagnostics.PendingStatisticsResetAndMemoryFollowPresentation),
    ($"Diagnostics/{nameof(diagnostics.NativeOverlayChangesEncodingWithoutChangingDraftCaptureOrHits)}", diagnostics.NativeOverlayChangesEncodingWithoutChangingDraftCaptureOrHits),
    ($"Diagnostics/{nameof(diagnostics.FirstDrawUsesContextClockAndNativeGraphemeFitting)}", diagnostics.FirstDrawUsesContextClockAndNativeGraphemeFitting),
    Test($"Diagnostics/{nameof(diagnostics.NativeDiagnosticsReadExactPinAndRejectNativeCallbackReentry)}", diagnostics.NativeDiagnosticsReadExactPinAndRejectNativeCallbackReentry),
    Test("PostProcessing/SandboxDemo", () =>
    {
        using DemoHost demoHost = DemoHost.CreateHeadless(80, 24, 1);
        new PostProcessingDemo().Run(demoHost);
        CellFrame frame = demoHost.Capture();
        Assert.IsTrue(frame.ToPlainText().Contains("Rainbow + scanlines", StringComparison.Ordinal));
        Assert.AreEqual("P", frame[1, 1].Text);
        Assert.AreNotEqual(Color.White, frame[1, 1].Foreground);
    }),
    ($"Animation/{nameof(animation.ThreeRatesShareTheFastestFramesAndRemainIdleBetweenTicks)}", animation.ThreeRatesShareTheFastestFramesAndRemainIdleBetweenTicks),
    ($"Animation/{nameof(animation.LateTickCoversExactPinnedToleranceBoundary)}/18", () => animation.LateTickCoversExactPinnedToleranceBoundary(18, 13_750, 248, 84)),
    ($"Animation/{nameof(animation.LateTickCoversExactPinnedToleranceBoundary)}/23", () => animation.LateTickCoversExactPinnedToleranceBoundary(23, 2_500, 58, 66)),
    ($"Animation/{nameof(animation.LateTickCoversExactPinnedToleranceBoundary)}/33", () => animation.LateTickCoversExactPinnedToleranceBoundary(33, 612_500, 20_213, 46)),
    ($"Animation/{nameof(animation.FractionalIntervalCanWakeOnAnExactMillisecondDeadline)}", animation.FractionalIntervalCanWakeOnAnExactMillisecondDeadline),
    ($"Animation/{nameof(animation.AnEarlyWakeDoesNotPaintAndOrdinaryFramesCanRunDueTicks)}", animation.AnEarlyWakeDoesNotPaintAndOrdinaryFramesCanRunDueTicks),
    ($"Animation/{nameof(animation.FrameRequestsAreCancelableOneShotAndNewRegistrationsWaitForTheNextFrame)}", animation.FrameRequestsAreCancelableOneShotAndNewRegistrationsWaitForTheNextFrame),
    ($"Animation/{nameof(animation.TicksRespectBackpressureFrameCapAndHostPause)}", animation.TicksRespectBackpressureFrameCapAndHostPause),
    ($"Animation/{nameof(animation.NodesFollowNativeScrollCullingAndDoNotReplaceLifecycleUpdates)}", animation.NodesFollowNativeScrollCullingAndDoNotReplaceLifecycleUpdates),
    ($"Animation/{nameof(animation.SameRateReplacementCannotUseThePreviouslyObservedTicker)}", animation.SameRateReplacementCannotUseThePreviouslyObservedTicker),
    ($"Animation/{nameof(animation.RateChangedInsideNativeUpdateRequiresANewObservation)}", animation.RateChangedInsideNativeUpdateRequiresANewObservation),
    ($"Animation/{nameof(animation.EqualRenderablesKeepDistinctNativeTickerIdentities)}", animation.EqualRenderablesKeepDistinctNativeTickerIdentities),
    ($"Animation/{nameof(animation.LeasesEndWithTheRunAndAnAnimationExceptionFaultsTheHost)}", animation.LeasesEndWithTheRunAndAnAnimationExceptionFaultsTheHost),
    ($"Animation/{nameof(animation.StopInterruptsTheBatchAndJoinsIdleWithoutRetainingBorrowedHostLeases)}", animation.StopInterruptsTheBatchAndJoinsIdleWithoutRetainingBorrowedHostLeases),
    ($"Timeline/{nameof(animation.TimelineEasingMatchesThePinAndMutatesNativeCellsBeforePaint)}", animation.TimelineEasingMatchesThePinAndMutatesNativeCellsBeforePaint),
    ($"Timeline/{nameof(animation.TimelineSequenceNestedOvershootPauseResumeAndRestart)}", animation.TimelineSequenceNestedOvershootPauseResumeAndRestart),
    ($"Timeline/{nameof(animation.TimelineLoopDelayAlternateOnceAndReentry)}", animation.TimelineLoopDelayAlternateOnceAndReentry),
    ($"Timeline/{nameof(animation.LateTimelineTickReportsOnlyAnObservedLoopBeforeCompletion)}/last", () => animation.LateTimelineTickReportsOnlyAnObservedLoopBeforeCompletion(350, true)),
    ($"Timeline/{nameof(animation.LateTimelineTickReportsOnlyAnObservedLoopBeforeCompletion)}/past-last", () => animation.LateTimelineTickReportsOnlyAnObservedLoopBeforeCompletion(400, false)),
    ($"Timeline/{nameof(animation.LoopCallbackCanInterruptALateCompletingTimelineTick)}/pause", () => animation.LoopCallbackCanInterruptALateCompletingTimelineTick(false)),
    ($"Timeline/{nameof(animation.LoopCallbackCanInterruptALateCompletingTimelineTick)}/restart", () => animation.LoopCallbackCanInterruptALateCompletingTimelineTick(true)),
    ($"Timeline/{nameof(animation.TimelineInterpolatesFiniteExtremeValuesWithExactEndpointsAndOvershoot)}", animation.TimelineInterpolatesFiniteExtremeValuesWithExactEndpointsAndOvershoot),
    ($"Timeline/{nameof(animation.TimelineRejectsInvalidAndUnrepresentablySlowRates)}", animation.TimelineRejectsInvalidAndUnrepresentablySlowRates),
    ($"Timeline/{nameof(animation.SlowTimelineSharesDueFramesButDoesNotInheritAnotherTimelinesRate)}/infinity", () => animation.SlowTimelineSharesDueFramesButDoesNotInheritAnotherTimelinesRate(double.PositiveInfinity)),
    ($"Timeline/{nameof(animation.SlowTimelineSharesDueFramesButDoesNotInheritAnotherTimelinesRate)}/max", () => animation.SlowTimelineSharesDueFramesButDoesNotInheritAnotherTimelinesRate(double.MaxValue)),
    ($"Clipboard/{nameof(clipboard.ZeroHostTimeoutSkipsServiceAndOperationSlots)}", clipboard.ZeroHostTimeoutSkipsServiceAndOperationSlots),
    ($"Clipboard/{nameof(clipboard.ValidationAndUninitializedOutputAreInert)}", clipboard.ValidationAndUninitializedOutputAreInert),
    ($"Clipboard/{nameof(clipboard.FullOrdinaryQueueRejectsWithoutRetryOrUsingRestorationCapacity)}", clipboard.FullOrdinaryQueueRejectsWithoutRetryOrUsingRestorationCapacity),
    .. Enum.GetValues<TerminalInputParserMode>().Select(mode =>
        ($"Clipboard/{nameof(clipboard.PositiveCapabilityAndActivePhaseGateExactPackets)}/{mode}", (Func<Task>)(() => clipboard.PositiveCapabilityAndActivePhaseGateExactPackets(mode)))),
    ($"TerminalControls/{nameof(controls.MemoryControlsProduceNoOutputAndLeaveNativeCursorIntentUnchanged)}", controls.MemoryControlsProduceNoOutputAndLeaveNativeCursorIntentUnchanged),
    ($"TerminalControls/{nameof(controls.ExplicitMemoryFramesRemainByteEquivalentAndKeepLegacyCursor)}", controls.ExplicitMemoryFramesRemainByteEquivalentAndKeepLegacyCursor),
    ($"TerminalControls/{nameof(controls.BorrowedUninitializedSinkFramesAreUnaffectedByTerminalControls)}/writer", () => controls.BorrowedUninitializedSinkFramesAreUnaffectedByTerminalControls(false)),
    ($"TerminalControls/{nameof(controls.BorrowedUninitializedSinkFramesAreUnaffectedByTerminalControls)}/copied", () => controls.BorrowedUninitializedSinkFramesAreUnaffectedByTerminalControls(true)),
    ($"TerminalControls/{nameof(controls.FocusedEditorKeepsNativeCaretAndPointerOwnership)}", controls.FocusedEditorKeepsNativeCaretAndPointerOwnership),
    ($"TerminalControls/{nameof(controls.BooleanAdmissionAndOrderFollowActualOutputCapacity)}", controls.BooleanAdmissionAndOrderFollowActualOutputCapacity),
    ($"TerminalControls/{nameof(controls.ValidationPrecedesTerminalAdmissionAndChecksUtf8Bounds)}", controls.ValidationPrecedesTerminalAdmissionAndChecksUtf8Bounds),
    ($"TerminalControls/{nameof(controls.CursorPositionUsesFooterCellsAndSuspendRestoresTerminalControls)}", controls.CursorPositionUsesFooterCellsAndSuspendRestoresTerminalControls),
    ($"TerminalControls/{nameof(frames.TerminalControlsStayBehindAnUnacknowledgedCopiedPrefix)}", frames.TerminalControlsStayBehindAnUnacknowledgedCopiedPrefix),
    .. Enum.GetValues<TerminalInputParserMode>().Select(mode =>
        ($"TerminalControls/{nameof(controls.OnlyPositiveNativeCapabilitiesEnableReports)}/{mode}", (Func<Task>)(() => controls.OnlyPositiveNativeCapabilitiesEnableReports(mode)))),
    .. Enum.GetValues<TerminalInputParserMode>().SelectMany(mode => new (string, Func<Task>)[]
    {
        ($"TerminalPalette/{nameof(palette.LateCapabilitiesPrecedeBothRawHandlersAndOscSubscriptions)}/{mode}", () => palette.LateCapabilitiesPrecedeBothRawHandlersAndOscSubscriptions(mode)),
        ($"TerminalPalette/{nameof(palette.PaletteCoalescesSizesAndCachesOwnedResultsWithMissingColors)}/{mode}", () => palette.PaletteCoalescesSizesAndCachesOwnedResultsWithMissingColors(mode)),
        ($"TerminalPalette/{nameof(palette.ThemeWaitAndResizeUseFreshReportsAndOwnerEvents)}/{mode}", () => palette.ThemeWaitAndResizeUseFreshReportsAndOwnerEvents(mode)),
        ($"TerminalPalette/{nameof(palette.IssuedQueriesKeepBarePrefixesWithStartupSentinelDisabled)}/{mode}", () => palette.IssuedQueriesKeepBarePrefixesWithStartupSentinelDisabled(mode)),
        ($"TerminalPalette/{nameof(palette.TerminalEofRetiresOnlyIncompleteOutstandingReplies)}/{mode}", () => palette.TerminalEofRetiresOnlyIncompleteOutstandingReplies(mode)),
        ($"TerminalPalette/{nameof(palette.SplitOscTerminatorCompletesOnlyOnAnAdjacentBackslash)}/{mode}", () => palette.SplitOscTerminatorCompletesOnlyOnAnAdjacentBackslash(mode)),
        ($"TerminalPalette/{nameof(palette.SplitOscTerminatorSurvivesUnrelatedQueryExpiry)}/{mode}/pixel", () => palette.SplitOscTerminatorSurvivesUnrelatedQueryExpiry(mode, false)),
        ($"TerminalPalette/{nameof(palette.SplitOscTerminatorSurvivesUnrelatedQueryExpiry)}/{mode}/DA1", () => palette.SplitOscTerminatorSurvivesUnrelatedQueryExpiry(mode, true)),
    }),
    ($"TerminalPalette/{nameof(palette.PalettePublishesNativeAnsiFallbackAndInvalidatesForThemeChanges)}", palette.PalettePublishesNativeAnsiFallbackAndInvalidatesForThemeChanges),
    ($"TerminalPalette/{nameof(palette.PaletteWaitSurvivesPressureAndCancelsAcrossSuspendOrStop)}", palette.PaletteWaitSurvivesPressureAndCancelsAcrossSuspendOrStop),
    ($"TerminalPalette/{nameof(palette.UninitializedAndInvalidRequestsDoNotSendQueries)}", palette.UninitializedAndInvalidRequestsDoNotSendQueries),
    ($"TerminalPalette/{nameof(palette.TransportCancellationInThemeEventCancelsCompletingPalette)}", palette.TransportCancellationInThemeEventCancelsCompletingPalette),
    ($"TerminalPalette/{nameof(palette.CoalescedThemeNotificationStillSupersedesAnAlreadyAdmittedPalette)}", palette.CoalescedThemeNotificationStillSupersedesAnAlreadyAdmittedPalette),
    ($"TerminalPalette/{nameof(palette.MaximumSweepUsesCheckedTmuxRouting)}/legacy", () => palette.MaximumSweepUsesCheckedTmuxRouting("3.5a", true)),
    ($"TerminalPalette/{nameof(palette.MaximumSweepUsesCheckedTmuxRouting)}/direct", () => palette.MaximumSweepUsesCheckedTmuxRouting("3.6", false)),
    ($"TerminalPalette/{nameof(frames.PaletteQueryWaitsBehindCopiedOutputAndTimesOutOnlyAfterDelivery)}", frames.PaletteQueryWaitsBehindCopiedOutputAndTimesOutOnlyAfterDelivery),
    ($"TerminalPalette/{nameof(frames.QueuedTerminalFrameObservesOutputLossBeforeTryingToPaint)}", frames.QueuedTerminalFrameObservesOutputLossBeforeTryingToPaint),
    ($"SplitFooter/{nameof(splitFooter.CapturedAndStructuredSnapshotsShareOrderingWithoutChangingTheFooter)}", splitFooter.CapturedAndStructuredSnapshotsShareOrderingWithoutChangingTheFooter),
    ($"SplitFooter/{nameof(splitFooter.ResizeAndMouseUsePresentedFooterCoordinates)}", splitFooter.ResizeAndMouseUsePresentedFooterCoordinates),
    ($"SplitFooter/{nameof(splitFooter.ResetAndShutdownDrainAcceptedOutputInOrder)}", splitFooter.ResetAndShutdownDrainAcceptedOutputInOrder),
    ($"SplitFooter/{nameof(splitFooter.PassthroughIsExplicitAndOpaque)}", splitFooter.PassthroughIsExplicitAndOpaque),
    ($"SplitFooter/{nameof(splitFooter.ResizeWaitsForSplitPresentationAndNativeBufferOwnershipSurvivesBackpressure)}", splitFooter.ResizeWaitsForSplitPresentationAndNativeBufferOwnershipSurvivesBackpressure),
    ($"SplitFooter/{nameof(splitFooter.EarlyStopDoesNotClearUnclaimedMainScreen)}", splitFooter.EarlyStopDoesNotClearUnclaimedMainScreen),
    ($"SplitFooter/{nameof(splitFooter.GrowingFooterScrollsVisibleOutputBeforeDrawingIntoThoseRows)}", splitFooter.GrowingFooterScrollsVisibleOutputBeforeDrawingIntoThoseRows),
    ($"SplitFooter/{nameof(splitFooter.SuspendClearsTheFooterAndDefersUnadmittedScrollbackUntilResume)}", splitFooter.SuspendClearsTheFooterAndDefersUnadmittedScrollbackUntilResume),
    ($"SplitFooter/{nameof(splitFooter.InitialViewportUsesAcceptedSizeOfBorrowedRenderer)}", splitFooter.InitialViewportUsesAcceptedSizeOfBorrowedRenderer),
    ($"SplitFooter/{nameof(splitFooter.CoalescedResizeWaitsForPriorOutputButLaterFrameWritesCannotStarveIt)}", splitFooter.CoalescedResizeWaitsForPriorOutputButLaterFrameWritesCannotStarveIt),
    ($"SplitFooter/{nameof(splitFooter.CapturedOutputFromFrameCallbacksIsAnnouncedBeforeItsNativeSubmission)}", splitFooter.CapturedOutputFromFrameCallbacksIsAnnouncedBeforeItsNativeSubmission),
    ($"SplitFooter/{nameof(splitFooter.DetachedTransportCancellationRejectsBeforeExplicitAndHostCleanup)}", splitFooter.DetachedTransportCancellationRejectsBeforeExplicitAndHostCleanup),
    Test($"BufferDrawing/{nameof(drawing.ColorValuesKeepPinnedSnapshotsAndIntent)}", drawing.ColorValuesKeepPinnedSnapshotsAndIntent),
    Test($"BufferDrawing/{nameof(drawing.CellsFittedTextAndOwnedSpansFollowNativeGlyphsAndStacks)}", drawing.CellsFittedTextAndOwnedSpansFollowNativeGlyphsAndStacks),
    Test($"BufferDrawing/{nameof(drawing.GridPixelsAndGrayscaleDrawThroughNativeNarrowClips)}", drawing.GridPixelsAndGrayscaleDrawThroughNativeNarrowClips),
    Test($"BufferDrawing/{nameof(drawing.AlphaModeCompositionRegionsAndMatricesObserveExactNativeState)}", drawing.AlphaModeCompositionRegionsAndMatricesObserveExactNativeState),
    Test($"BufferDrawing/{nameof(drawing.RejectedDrawsLeaveCellsAndOwnerUsable)}", drawing.RejectedDrawsLeaveCellsAndOwnerUsable),
    Test($"Selection/{nameof(selection.DirectedRangesUseTreeOrderAndNativeUnicodeExtraction)}", selection.DirectedRangesUseTreeOrderAndNativeUnicodeExtraction),
    Test($"Selection/{nameof(selection.ReflowMutationAndRemovedEndpointsReconcileRanges)}", selection.ReflowMutationAndRemovedEndpointsReconcileRanges),
    Test($"Selection/{nameof(selection.InsertionAndReorderingUseTheExistingTreeNotCachedMembership)}", selection.InsertionAndReorderingUseTheExistingTreeNotCachedMembership),
    Test($"Selection/{nameof(selection.EndpointOwnershipVisibilityAndEditorBoundariesAreExplicit)}", selection.EndpointOwnershipVisibilityAndEditorBoundariesAreExplicit),
    Test($"Selection/{nameof(selection.EditorKeyboardSelectionRetainsOneAnchorAndAdoptsDirectViewChanges)}", selection.EditorKeyboardSelectionRetainsOneAnchorAndAdoptsDirectViewChanges),
    ($"Selection/{nameof(selection.PointerDragCrossesWrappedNodesAndReversesWithoutUtf16Offsets)}", selection.PointerDragCrossesWrappedNodesAndReversesWithoutUtf16Offsets),
    ($"Selection/{nameof(selection.PreventDefaultAndClippingBlockSelectionStarts)}", selection.PreventDefaultAndClippingBlockSelectionStarts),
    ($"Selection/{nameof(selection.EditorPointerUsesItsNativeScrolledViewportAndKeyboardContinuesTheRange)}", selection.EditorPointerUsesItsNativeScrolledViewportAndKeyboardContinuesTheRange),
    ($"Selection/{nameof(selection.BoundedAutoscrollExtendsThroughTheViewportAndStopsAtTheEnd)}", selection.BoundedAutoscrollExtendsThroughTheViewportAndStopsAtTheEnd),
    ($"Selection/{nameof(selection.RemovingEndpointOrStoppingHostReleasesAutoscroll)}", selection.RemovingEndpointOrStoppingHostReleasesAutoscroll),
    ($"Selection/{nameof(selection.StandaloneEditorAutoscrollIsBoundedAndReleaseReturnsTheHostToIdle)}", selection.StandaloneEditorAutoscrollIsBoundedAndReleaseReturnsTheHostToIdle),
    ($"Selection/{nameof(selection.SelectionEnteringAScrollboxCanAutoscrollAndHidingItCancelsTheGesture)}", selection.SelectionEnteringAScrollboxCanAutoscrollAndHidingItCancelsTheGesture),
    ($"Selection/{nameof(selection.HorizontalAutoscrollUsesNativeDisplayColumnsAndClampsAtTheBoundary)}", selection.HorizontalAutoscrollUsesNativeDisplayColumnsAndClampsAtTheBoundary),
    ($"Selection/{nameof(selection.UnicodeContinuationCellsExtractWholeClustersAtTheNativePaintOrigin)}", selection.UnicodeContinuationCellsExtractWholeClustersAtTheNativePaintOrigin),
    Test($"Selection/{nameof(selection.ReparentingSelectedNodesAndShrinkingEditorsPreserveValidEndpoints)}", selection.ReparentingSelectedNodesAndShrinkingEditorsPreserveValidEndpoints),
    ($"Selection/{nameof(selection.FocusAndSelectionObserversCannotResurrectDisposedDragOwners)}", selection.FocusAndSelectionObserversCannotResurrectDisposedDragOwners),
    ($"Selection/{nameof(selection.OtherButtonsDoNotExtendOrEndTheGestureAndPreventedReleaseStillCleansUp)}", selection.OtherButtonsDoNotExtendOrEndTheGestureAndPreventedReleaseStillCleansUp),
    Test($"Selection/{nameof(selection.CollapsedEditorSelectionResetsToTheCaretAfterTypingWithOrWithoutAPaint)}", selection.CollapsedEditorSelectionResetsToTheCaretAfterTypingWithOrWithoutAPaint),
    ($"Selection/{nameof(selection.StationaryClicksAndDragsKeepTheTopmostTextTargetAcrossCaptureFrames)}", selection.StationaryClicksAndDragsKeepTheTopmostTextTargetAcrossCaptureFrames),
    Test($"Selection/{nameof(selection.ScrollboxContentAndSiblingWidgetsParticipateInSelectionTreeOrder)}", selection.ScrollboxContentAndSiblingWidgetsParticipateInSelectionTreeOrder),
    .. new[] { false, true }.Select(keymapDriven =>
        ($"Selection/{nameof(selection.ClickThenTypeThenShiftSelectionStartsAfterTheInsertedText)}/Keymap={keymapDriven}",
            (Func<Task>)(() => selection.ClickThenTypeThenShiftSelectionStartsAfterTheInsertedText(keymapDriven)))),
    Test($"Selection/{nameof(selection.UnchangedEditorProjectionsDoNotReplayNativeSelectionCallbacks)}", selection.UnchangedEditorProjectionsDoNotReplayNativeSelectionCallbacks),
    Test($"Selection/{nameof(selection.TextRebuildsReapplyProjectionsWithoutChangingDocumentEndpoints)}", selection.TextRebuildsReapplyProjectionsWithoutChangingDocumentEndpoints),
    ($"Selection/{nameof(selection.NativeClickRepeatSelectsThePaintedWordAndLogicalLine)}", selection.NativeClickRepeatSelectsThePaintedWordAndLogicalLine),
    ($"Selection/{nameof(selection.BoundOccupancyAndOwnedOffsetRestrictionsAreObservable)}", selection.BoundOccupancyAndOwnedOffsetRestrictionsAreObservable),
    ($"Selection/{nameof(selection.EditorClicksWhitespaceAndSelectsNativeWordAndLine)}", selection.EditorClicksWhitespaceAndSelectsNativeWordAndLine),
    ($"Selection/{nameof(selection.DirectEditorViewResetClearsEvenAStationaryClick)}", selection.DirectEditorViewResetClearsEvenAStationaryClick),
    ($"Selection/{nameof(selection.HostAndContextShareSnapshotsAndNotifyCustomContributorsOnce)}", selection.HostAndContextShareSnapshotsAndNotifyCustomContributorsOnce),
    ($"Selection/{nameof(selection.ReentrantHostNotificationSuppressesSupersededDeliveryAndCapture)}", selection.ReentrantHostNotificationSuppressesSupersededDeliveryAndCapture),
    .. new[] { "extend", "finish", "replace" }.Select(action =>
        ($"Selection/{nameof(selection.ReentrantSelectionStartCapturesOnlyTheOriginalActiveGesture)}/{action}", (Func<Task>)(() => selection.ReentrantSelectionStartCapturesOnlyTheOriginalActiveGesture(action)))),
    ($"Selection/{nameof(selection.NestedAutoscrollUsesTheVisibleNativeViewportEdge)}", selection.NestedAutoscrollUsesTheVisibleNativeViewportEdge),
    .. new[] { "hide", "detach", "dispose" }.Select(action =>
        ($"Selection/{nameof(selection.CustomHooksCanRetireTheGestureWithoutResurrectingCapture)}/{action}", (Func<Task>)(() => selection.CustomHooksCanRetireTheGestureWithoutResurrectingCapture(action)))),
    ($"Selection/{nameof(selection.CustomGestureContinuesOnPresentedGeometryAfterResize)}", selection.CustomGestureContinuesOnPresentedGeometryAfterResize),
    ($"Selection/{nameof(selection.ShouldStartAndRecordingCallbacksCannotStartObsoleteGestures)}", selection.ShouldStartAndRecordingCallbacksCannotStartObsoleteGestures),
    ($"Selection/{nameof(selection.PendingDraftDoesNotUseUnpresentedSelectionGeometry)}", selection.PendingDraftDoesNotUseUnpresentedSelectionGeometry),
    .. new[] { false, true }.Select(finish =>
        ($"Selection/{nameof(selection.ProgrammaticSelectionReplaysTheLatestPendingUpdateAfterPresentation)}/{finish}", (Func<Task>)(() => selection.ProgrammaticSelectionReplaysTheLatestPendingUpdateAfterPresentation(finish)))),
    .. new (bool First, bool Latest)[] { (false, true), (true, true), (true, false) }.Select(finish =>
        ($"Selection/{nameof(selection.ReentrantPresentationCompletesOnlyTheLatestResolvedUpdate)}/{finish.First}/{finish.Latest}", (Func<Task>)(() => selection.ReentrantPresentationCompletesOnlyTheLatestResolvedUpdate(finish.First, finish.Latest)))),
    Test($"Selection/{nameof(selection.ReentrantSameCellUpdateCanSupersedeAnImmediateFinish)}", selection.ReentrantSameCellUpdateCanSupersedeAnImmediateFinish),
    Test($"Selection/{nameof(selection.StandaloneSelectionAppliesAFinalUpdateAfterTheNewFrame)}", selection.StandaloneSelectionAppliesAFinalUpdateAfterTheNewFrame),
    Test($"Selection/{nameof(selection.RejectedNativeMoveDoesNotFinishThePendingUpdateOrTheNextGesture)}", selection.RejectedNativeMoveDoesNotFinishThePendingUpdateOrTheNextGesture),
    ($"Selection/{nameof(selection.EditorWheelRemapsAnActiveSelectionAtTheSameFocusCell)}", selection.EditorWheelRemapsAnActiveSelectionAtTheSameFocusCell),
    Test($"Selection/{nameof(selection.WrappedDocumentProjectionRejectsGapsAtomicallyAndAllowsNativeGraphemeSnapping)}", selection.WrappedDocumentProjectionRejectsGapsAtomicallyAndAllowsNativeGraphemeSnapping),
    .. from scene in new[] { false, true } from independent in new[] { false, true }
        select Test($"Selection/{nameof(selection.BorrowedViewRetirementClearsOnlyTheSceneProjection)}/{scene}/{independent}", () => selection.BorrowedViewRetirementClearsOnlyTheSceneProjection(scene, independent)),
    .. new[] { false, true }.Select(bound =>
        ($"Selection/{nameof(selection.AcceptedTextChangesFenceSelectionUntilTheNewCellsPresent)}/{bound}", (Func<Task>)(() => selection.AcceptedTextChangesFenceSelectionUntilTheNewCellsPresent(bound)))),
    .. new[] { false, true }.Select(direct =>
        ($"Selection/{nameof(selection.AcceptedEditorEditsFenceOldHitsBeforeAnyEditSubscriberCanSelect)}/{direct}", (Func<Task>)(() => selection.AcceptedEditorEditsFenceOldHitsBeforeAnyEditSubscriberCanSelect(direct)))),
    .. new[] { false, true }.Select(replace =>
        ($"Selection/{nameof(selection.DirectBorrowedViewWritesRetireTheIdleSharedSnapshotImmediately)}/{replace}", (Func<Task>)(() => selection.DirectBorrowedViewWritesRetireTheIdleSharedSnapshotImmediately(replace)))),
    .. new[] { "edit", "widget-edit", "viewport", "rejected-viewport", "reattach", "disable", "restyle" }.Select(action =>
        Test($"Selection/{nameof(selection.ReplacementGestureRevalidatesAfterClearingThePreviousParticipant)}/{action}", () => selection.ReplacementGestureRevalidatesAfterClearingThePreviousParticipant(action))),
    .. new[] { false, true }.Select(finish =>
        ($"Selection/{nameof(selection.DirectBorrowedOccupancyAdoptsTheNativeRangeWithoutRetiringTheGesture)}/{finish}", (Func<Task>)(() => selection.DirectBorrowedOccupancyAdoptsTheNativeRangeWithoutRetiringTheGesture(finish)))),
    Test($"Selection/{nameof(selection.DirectBorrowedSelectionWritesRejectBeforeNativeAdmissionInsideSelectionHooks)}", selection.DirectBorrowedSelectionWritesRejectBeforeNativeAdmissionInsideSelectionHooks),
    Test($"Selection/{nameof(selection.BoundEditorSelectionWritesRejectBeforeNativeAdmissionInsideSelectionHooks)}", selection.BoundEditorSelectionWritesRejectBeforeNativeAdmissionInsideSelectionHooks),
    .. new[] { "view-caret", "document-text", "view-viewport", "shared-document-view" }.Select(operation =>
        Test($"Selection/{nameof(selection.ProjectedEditorRejectsRawMutationsBeforeTheyChangeItsSelection)}/{operation}", () => selection.ProjectedEditorRejectsRawMutationsBeforeTheyChangeItsSelection(operation))),
    .. new[] { false, true }.Select(bound => Test($"Selection/{nameof(selection.LocalTextSelectionWritesRelinquishTheSharedGestureImmediately)}/{bound}", () => selection.LocalTextSelectionWritesRelinquishTheSharedGestureImmediately(bound))),
    ($"Selection/{nameof(selection.EditorOccupancyChangesKeepTheActiveNativeGesture)}", selection.EditorOccupancyChangesKeepTheActiveNativeGesture),
    ($"Selection/{nameof(selection.ActiveNativeSelectionUpdatesItsLocalFocusAfterViewportScroll)}", selection.ActiveNativeSelectionUpdatesItsLocalFocusAfterViewportScroll),
    .. new[] { (Width: 80, Height: 24), (Width: 100, Height: 32) }.Select(size => Test($"Selection/Sandbox/{size.Width}x{size.Height}", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(size.Width, size.Height, 1);
        new TextSelectionDemo().Run(host);
        CellFrame frame = host.Capture();
        string hints = frame.GetText(0, 1, size.Width);
        StringAssert.Contains(hints, "Drag to select · Alt+C: copy · Alt+V: paste into focused editor · Esc: menu");
        StringAssert.Contains(frame.ToPlainText(), "Selected: [custom badge]");
        Assert.IsTrue(frame.Cells.Any(cell => cell.Text == "[" && cell.Background == Palette.Selection));
    })),
    .. OptionDemoChecks.Cases(),
    ($"ScrollBox/{nameof(scroll.GeometryUsesRealGuttersAndProgrammaticScrollingMovesContentAndThumbTogether)}", scroll.GeometryUsesRealGuttersAndProgrammaticScrollingMovesContentAndThumbTogether),
    ($"ScrollBox/{nameof(scroll.FractionalWheelAndAccelerationRemainLocalUntilTheNestedBoundary)}", scroll.FractionalWheelAndAccelerationRemainLocalUntilTheNestedBoundary),
    ($"ScrollBox/{nameof(scroll.KeysRouteToOuterScrollboxAtBoundaryAndRespectModifiersCancellationAndReleases)}", scroll.KeysRouteToOuterScrollboxAtBoundaryAndRespectModifiersCancellationAndReleases),
    ($"ScrollBox/{nameof(scroll.TrackPagingAndThumbDraggingUseSharedCaptureEvenOutsideTheBar)}", scroll.TrackPagingAndThumbDraggingUseSharedCaptureEvenOutsideTheBar),
    ($"ScrollBox/{nameof(scroll.StickyBottomFollowsOnlyWhilePinnedAndResumesAfterReturningToEdge)}", scroll.StickyBottomFollowsOnlyWhilePinnedAndResumesAfterReturningToEdge),
    ($"ScrollBox/{nameof(scroll.HorizontalWheelStickyRightAndVisibilityChangesReflowTheViewport)}", scroll.HorizontalWheelStickyRightAndVisibilityChangesReflowTheViewport),
    ($"ScrollBox/{nameof(scroll.VisibleChildHitsAndFocusedEditorCursorUseTheScrolledClippedCoordinates)}", scroll.VisibleChildHitsAndFocusedEditorCursorUseTheScrolledClippedCoordinates),
    Test($"ScrollBox/{nameof(scroll.ContentFacadeForwardsTreeOperationsAndPartsHaveNoSceneIdentity)}", scroll.ContentFacadeForwardsTreeOperationsAndPartsHaveNoSceneIdentity),
    Test($"ScrollBox/{nameof(scroll.StandaloneScrollbarClampsNotifiesAndValidatesPublicOperations)}", scroll.StandaloneScrollbarClampsNotifiesAndValidatesPublicOperations),
    ($"ScrollBox/{nameof(scroll.PressCapturesThumbBeforeFirstMotionAndHidingReleasesItsState)}", scroll.PressCapturesThumbBeforeFirstMotionAndHidingReleasesItsState),
    ($"ScrollBox/{nameof(scroll.ScrollbarCaptureCleanupAndChordedButtonsUseTheSharedRouter)}", scroll.ScrollbarCaptureCleanupAndChordedButtonsUseTheSharedRouter),
    ($"ScrollBox/{nameof(scroll.StickyResizeClampsManualOffsetsAndFollowsOnlyTheConfiguredAxis)}", scroll.StickyResizeClampsManualOffsetsAndFollowsOnlyTheConfiguredAxis),
    ($"ScrollBox/{nameof(scroll.StickyStartEdgesCancelOnManualMovementAndReengageOnReturn)}/top", () => scroll.StickyStartEdgesCancelOnManualMovementAndReengageOnReturn(StickyEdge.Top)),
    ($"ScrollBox/{nameof(scroll.StickyStartEdgesCancelOnManualMovementAndReengageOnReturn)}/left", () => scroll.StickyStartEdgesCancelOnManualMovementAndReengageOnReturn(StickyEdge.Left)),
    ($"ScrollBox/{nameof(scroll.WheelCancellationRawInputAndSuspensionUseTheSharedPipeline)}", scroll.WheelCancellationRawInputAndSuspensionUseTheSharedPipeline),
    ($"ScrollBox/{nameof(scroll.NewRowsAndSameTurnEndRequestsSettleBeforeLayoutCallbacksAndPaint)}", scroll.NewRowsAndSameTurnEndRequestsSettleBeforeLayoutCallbacksAndPaint),
    ($"ScrollBox/{nameof(scroll.AnchorReleaseAndNewChildRevealUseTheNativeContentLayout)}", scroll.AnchorReleaseAndNewChildRevealUseTheNativeContentLayout),
    ($"ScrollBox/{nameof(scroll.ThousandRowStickyAppendUsesOneNativeScrollRequestAndNoPerRowHostBoundsReads)}", scroll.ThousandRowStickyAppendUsesOneNativeScrollRequestAndNoPerRowHostBoundsReads),
    ($"ScrollBox/{nameof(scroll.SameTurnRevealSurvivesUnchangedStickyTopUntilNativeLayout)}", scroll.SameTurnRevealSurvivesUnchangedStickyTopUntilNativeLayout),
    Test($"ScrollBox/{nameof(scroll.PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands)}/reveal", () => scroll.PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands("reveal")),
    Test($"ScrollBox/{nameof(scroll.PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands)}/move", () => scroll.PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands("move")),
    Test($"ScrollBox/{nameof(scroll.PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands)}/replace", () => scroll.PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands("replace")),
    Test($"ScrollBox/{nameof(scroll.PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands)}/remove", () => scroll.PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands("remove")),
    Test($"ScrollBox/{nameof(scroll.AReleasedAnchorDoesNotSuppressTheNextReveal)}/relative-hidden", () => scroll.AReleasedAnchorDoesNotSuppressTheNextReveal(true, true)),
    Test($"ScrollBox/{nameof(scroll.AReleasedAnchorDoesNotSuppressTheNextReveal)}/removed-hidden", () => scroll.AReleasedAnchorDoesNotSuppressTheNextReveal(false, true)),
    Test($"ScrollBox/{nameof(scroll.AReleasedAnchorDoesNotSuppressTheNextReveal)}/relative-visible", () => scroll.AReleasedAnchorDoesNotSuppressTheNextReveal(true, false)),
    Test($"ScrollBox/{nameof(scroll.AReleasedAnchorDoesNotSuppressTheNextReveal)}/removed-visible", () => scroll.AReleasedAnchorDoesNotSuppressTheNextReveal(false, false)),
    Test($"ScrollBox/{nameof(scroll.AStillHeldReplacementAnchorWinsOverReplayUntilReleased)}", scroll.AStillHeldReplacementAnchorWinsOverReplayUntilReleased),
    .. new (bool Horizontal, string Next)[] { (false, "orthogonal-absolute"), (true, "orthogonal-relative"), (false, "zero"),
        (true, "zero"), (false, "no-write"), (true, "same-relative"), (false, "both-absolute"), (true, "after-done"),
        (false, "sticky-satisfied"), (false, "rounds-to-end") }
        .Select(row => Test($"ScrollBox/{nameof(scroll.PendingEndCanReleaseAnAnchorOnlyWhileTheNativeTargetIsStillQueued)}/{(row.Horizontal ? "horizontal" : "vertical")}/{row.Next}",
            () => scroll.PendingEndCanReleaseAnAnchorOnlyWhileTheNativeTargetIsStillQueued(row.Horizontal, row.Next))),
    Test($"ScrollBox/{nameof(scroll.ReparentingKeepsTheOldNativeBoundsUntilTheOrdinaryParentPaints)}", scroll.ReparentingKeepsTheOldNativeBoundsUntilTheOrdinaryParentPaints),
    ($"ScrollBox/{nameof(scroll.HeldOverlayArrowReleasesWhenPaddingOrLayoutRemovesItsRange)}/padding", () => scroll.HeldOverlayArrowReleasesWhenPaddingOrLayoutRemovesItsRange(true)),
    ($"ScrollBox/{nameof(scroll.HeldOverlayArrowReleasesWhenPaddingOrLayoutRemovesItsRange)}/layout", () => scroll.HeldOverlayArrowReleasesWhenPaddingOrLayoutRemovesItsRange(false)),
    ($"ScrollBox/{nameof(scroll.NativeArrowPaintAndRepeatUseTheScrollBoxCaptureAndManualClock)}", scroll.NativeArrowPaintAndRepeatUseTheScrollBoxCaptureAndManualClock),
    Test($"ScrollBox/{nameof(scroll.MacOSPolicyUsesMonotonicBurstsAndResetsWithoutTimers)}", scroll.MacOSPolicyUsesMonotonicBurstsAndResetsWithoutTimers),
    Test($"ScrollBox/{nameof(scroll.PartOptionsAndCullingUseTheNativeViewportAndContentStyles)}", scroll.PartOptionsAndCullingUseTheNativeViewportAndContentStyles),
    Test($"ScrollBox/{nameof(scroll.OrdinaryBoxCanSetAndClearASameSessionCullingViewport)}", scroll.OrdinaryBoxCanSetAndClearASameSessionCullingViewport),
    Test("ScrollBox/Sandbox/scrollbox", () => ScrollDemo(new ScrollBoxDemo(), "Clickable row 05", "Outer scrollbox")),
    Test("ScrollBox/Sandbox/sticky", () => ScrollDemo(new StickyScrollDemo(), "0041  streamed event", "Following · top")),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.DisposingFromProgrammaticScrollEndsTheOperation)}/top", () => scrollLifecycle.DisposingFromProgrammaticScrollEndsTheOperation("top")),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.DisposingFromProgrammaticScrollEndsTheOperation)}/left", () => scrollLifecycle.DisposingFromProgrammaticScrollEndsTheOperation("left")),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.DisposingFromProgrammaticScrollEndsTheOperation)}/to", () => scrollLifecycle.DisposingFromProgrammaticScrollEndsTheOperation("to")),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.DisposingFromProgrammaticScrollEndsTheOperation)}/by", () => scrollLifecycle.DisposingFromProgrammaticScrollEndsTheOperation("by")),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.DisposingFromStickyLayoutNotificationDoesNotFaultTheHost)}", scrollLifecycle.DisposingFromStickyLayoutNotificationDoesNotFaultTheHost),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.DisposingFromLayoutClampWhenScrollbarDisappearsDoesNotFaultTheHost)}", scrollLifecycle.DisposingFromLayoutClampWhenScrollbarDisappearsDoesNotFaultTheHost),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.ThumbFocusHandlersCannotLeaveCaptureOnAnIneligibleWidget)}/hide", () => scrollLifecycle.ThumbFocusHandlersCannotLeaveCaptureOnAnIneligibleWidget("hide")),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.ThumbFocusHandlersCannotLeaveCaptureOnAnIneligibleWidget)}/detach", () => scrollLifecycle.ThumbFocusHandlersCannotLeaveCaptureOnAnIneligibleWidget("detach")),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.ThumbFocusHandlersCannotLeaveCaptureOnAnIneligibleWidget)}/dispose", () => scrollLifecycle.ThumbFocusHandlersCannotLeaveCaptureOnAnIneligibleWidget("dispose")),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.PreLayoutProgrammaticPositionCancelsInitialStickyFollowing)}/bottom-0", () => scrollLifecycle.PreLayoutProgrammaticPositionCancelsInitialStickyFollowing(StickyEdge.Bottom, 0)),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.PreLayoutProgrammaticPositionCancelsInitialStickyFollowing)}/bottom-3", () => scrollLifecycle.PreLayoutProgrammaticPositionCancelsInitialStickyFollowing(StickyEdge.Bottom, 3)),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.PreLayoutProgrammaticPositionCancelsInitialStickyFollowing)}/right-0", () => scrollLifecycle.PreLayoutProgrammaticPositionCancelsInitialStickyFollowing(StickyEdge.Right, 0)),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.PreLayoutProgrammaticPositionCancelsInitialStickyFollowing)}/right-3", () => scrollLifecycle.PreLayoutProgrammaticPositionCancelsInitialStickyFollowing(StickyEdge.Right, 3)),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.RelativeRequestCanReplaceTheExplicitStartBeforeFirstLayout)}", scrollLifecycle.RelativeRequestCanReplaceTheExplicitStartBeforeFirstLayout),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.HookFreePaintWorksBeforeAndAfterScrollSubscriptionsAndLayoutCallbacks)}", scrollLifecycle.HookFreePaintWorksBeforeAndAfterScrollSubscriptionsAndLayoutCallbacks),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.AutomaticGuttersResolveWhenBothAxesFitTheCurrentViewport)}", scrollLifecycle.AutomaticGuttersResolveWhenBothAxesFitTheCurrentViewport),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.WrappedTextShrinkConvergesOnceItFitsTheCurrentInsetViewport)}", scrollLifecycle.WrappedTextShrinkConvergesOnceItFitsTheCurrentInsetViewport),
    ($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.AutomaticGutterMeasurementDoesNotChurnFocusOrCapture)}", scrollLifecycle.AutomaticGutterMeasurementDoesNotChurnFocusOrCapture),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.StandaloneScrollbarAllowsDisposalDuringAutomaticBlur)}", scrollLifecycle.StandaloneScrollbarAllowsDisposalDuringAutomaticBlur),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.FailedNativeMeasurementDoesNotPresentAndCanBeRetried)}", scrollLifecycle.FailedNativeMeasurementDoesNotPresentAndCanBeRetried),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.FailedPreflushKeepsAcceptedPrefixWithoutApplyingScrollAndCallbackWaitsWhileHidden)}", scrollLifecycle.FailedPreflushKeepsAcceptedPrefixWithoutApplyingScrollAndCallbackWaitsWhileHidden),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.ARejectedScrollOptionOrTargetKeepsPreviouslyAcceptedOptionsAndPosition)}", scrollLifecycle.ARejectedScrollOptionOrTargetKeepsPreviouslyAcceptedOptionsAndPosition),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.ReentrantVerticalChangeSupersedesOnlyVerticalNotification)}/normal", () => scrollLifecycle.ReentrantVerticalChangeSupersedesOnlyVerticalNotification(false)),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.ReentrantVerticalChangeSupersedesOnlyVerticalNotification)}/error", () => scrollLifecycle.ReentrantVerticalChangeSupersedesOnlyVerticalNotification(true)),
    Test($"ScrollBox/Lifecycle/{nameof(scrollLifecycle.StickyMovementAndOrthogonalClampPublishDifferentAxisReasons)}", scrollLifecycle.StickyMovementAndOrthogonalClampPublishDifferentAxisReasons),
    Test($"Slider/{nameof(slider.DefaultsValidationAndLeafOwnership)}", slider.DefaultsValidationAndLeafOwnership),
    Test($"Slider/{nameof(slider.ValuesSnapRelativeToMinWithHigherTiesAndAssignableEndpoints)}", slider.ValuesSnapRelativeToMinWithHigherTiesAndAssignableEndpoints),
    Test($"Slider/{nameof(slider.RuntimeRangeAndStepUpdatesResnapOnceAndAllowCollapsedRanges)}", slider.RuntimeRangeAndStepUpdatesResnapOnceAndAllowCollapsedRanges),
    Test($"Slider/{nameof(slider.IntegralIndicesAroundTwoToThe52RemainExactAndCanMoveInEitherDirection)}", slider.IntegralIndicesAroundTwoToThe52RemainExactAndCanMoveInEitherDirection),
    Test($"Slider/{nameof(slider.ReentrantNotificationsKeepSnapshotsAndDisposalStopsLaterListeners)}", slider.ReentrantNotificationsKeepSnapshotsAndDisposalStopsLaterListeners),
    ($"Slider/{nameof(slider.FocusedRawKeysUseStepsPagesEndpointsAliasesAndExactModifiers)}/horizontal", () => slider.FocusedRawKeysUseStepsPagesEndpointsAliasesAndExactModifiers(SliderOrientation.Horizontal)),
    ($"Slider/{nameof(slider.FocusedRawKeysUseStepsPagesEndpointsAliasesAndExactModifiers)}/vertical", () => slider.FocusedRawKeysUseStepsPagesEndpointsAliasesAndExactModifiers(SliderOrientation.Vertical)),
    ($"Slider/{nameof(slider.KeyInterceptionOverridesAndOwnedAliasCopiesUseTheSharedPipeline)}", slider.KeyInterceptionOverridesAndOwnedAliasCopiesUseTheSharedPipeline),
    ($"Slider/{nameof(slider.TrackClicksReachBothEndpointsAndCompleteOnceWithoutDuplicateChanges)}", slider.TrackClicksReachBothEndpointsAndCompleteOnceWithoutDuplicateChanges),
    ($"Slider/{nameof(slider.ThumbGrabOffsetAndOutsideDragReleaseUseSharedCapture)}/horizontal", () => slider.ThumbGrabOffsetAndOutsideDragReleaseUseSharedCapture(SliderOrientation.Horizontal)),
    ($"Slider/{nameof(slider.ThumbGrabOffsetAndOutsideDragReleaseUseSharedCapture)}/vertical", () => slider.ThumbGrabOffsetAndOutsideDragReleaseUseSharedCapture(SliderOrientation.Vertical)),
    ($"Slider/{nameof(slider.AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures)}/hide", () => slider.AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures("hide")),
    ($"Slider/{nameof(slider.AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures)}/detach", () => slider.AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures("detach")),
    ($"Slider/{nameof(slider.AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures)}/dispose", () => slider.AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures("dispose")),
    ($"Slider/{nameof(slider.AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures)}/unfocusable", () => slider.AncestorIneligibilityCancelsCaptureAndDoesNotResumeOrCompleteOldGestures("unfocusable")),
    ($"Slider/{nameof(slider.PointerAndFocusCallbacksCannotRestoreCancelledCaptureOrNotifyAfterDisposal)}", slider.PointerAndFocusCallbacksCannotRestoreCancelledCaptureOrNotifyAfterDisposal),
    ($"Slider/{nameof(slider.PreventedReleaseCancelsTheGestureEvenWhenTheRouterLaterRecapturesThisSlider)}", slider.PreventedReleaseCancelsTheGestureEvenWhenTheRouterLaterRecapturesThisSlider),
    ($"Slider/{nameof(slider.ChordedButtonsDoNotMoveOrCompleteTheLeftDragAndX10ReleaseStillWorks)}", slider.ChordedButtonsDoNotMoveOrCompleteTheLeftDragAndX10ReleaseStillWorks),
    ($"Slider/{nameof(slider.NativeThumbAndTrackColorsHonorInheritedOpacity)}/horizontal", () => slider.NativeThumbAndTrackColorsHonorInheritedOpacity(SliderOrientation.Horizontal)),
    ($"Slider/{nameof(slider.NativeThumbAndTrackColorsHonorInheritedOpacity)}/vertical", () => slider.NativeThumbAndTrackColorsHonorInheritedOpacity(SliderOrientation.Vertical)),
    ($"Slider/{nameof(slider.HalfCellRenderingFocusAndTinyTracksUseProductionBuffers)}/horizontal", () => slider.HalfCellRenderingFocusAndTinyTracksUseProductionBuffers(SliderOrientation.Horizontal, "▌", "▐")),
    ($"Slider/{nameof(slider.HalfCellRenderingFocusAndTinyTracksUseProductionBuffers)}/vertical", () => slider.HalfCellRenderingFocusAndTinyTracksUseProductionBuffers(SliderOrientation.Vertical, "▀", "▄")),
    ($"Slider/{nameof(slider.ResizeRangeAndViewportChangesDuringCaptureStayClampedWithoutLayoutNotifications)}", slider.ResizeRangeAndViewportChangesDuringCaptureStayClampedWithoutLayoutNotifications),
    ($"Slider/{nameof(slider.PaddingClippingOpacityAndOffscreenThumbsStayInsideTheNativeFrame)}", slider.PaddingClippingOpacityAndOffscreenThumbsStayInsideTheNativeFrame),
    ($"Slider/{nameof(slider.PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays)}/horizontal-thin", () => slider.PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays(SliderOrientation.Horizontal, 0, 50, .5, 25, 1, 1)),
    ($"Slider/{nameof(slider.PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays)}/horizontal-thick", () => slider.PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays(SliderOrientation.Horizontal, 0, 200, 5, 100, 50, 3)),
    ($"Slider/{nameof(slider.PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays)}/vertical-thin", () => slider.PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays(SliderOrientation.Vertical, -10, 10, 1, 0, 1, 1)),
    ($"Slider/{nameof(slider.PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays)}/vertical-thick", () => slider.PortedHorizontalAndVerticalExamplesUpdateApplicationOwnedValueDisplays(SliderOrientation.Vertical, -50, 50, 2, 0, 5, 3)),
    ($"Slider/{nameof(slider.RejectedNativeOptionsPreserveRangeValueAndPresentedCells)}", slider.RejectedNativeOptionsPreserveRangeValueAndPresentedCells),
    ($"Slider/{nameof(slider.StopDuringFinalValueChangeCancelsCompletion)}", slider.StopDuringFinalValueChangeCancelsCompletion),
    ($"Slider/{nameof(slider.MeasureOnlyLayoutDoesNotInventANativeThumbObservation)}", slider.MeasureOnlyLayoutDoesNotInventANativeThumbObservation),
    ($"Slider/{nameof(slider.FractionallyTranslatedThumbUsesThePaintedCellsForBoundsAndDrag)}/horizontal", () => slider.FractionallyTranslatedThumbUsesThePaintedCellsForBoundsAndDrag(SliderOrientation.Horizontal)),
    ($"Slider/{nameof(slider.FractionallyTranslatedThumbUsesThePaintedCellsForBoundsAndDrag)}/vertical", () => slider.FractionallyTranslatedThumbUsesThePaintedCellsForBoundsAndDrag(SliderOrientation.Vertical)),
    ($"Slider/{nameof(slider.UnfocusableSliderCannotRecaptureAnOldDrag)}", slider.UnfocusableSliderCannotRecaptureAnOldDrag),
    Test("Slider/Sandbox/slider", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(80, 24, 1);
        new SliderDemo().Run(host);
        var cells = host.Capture();
        string screen = string.Join('\n', Enumerable.Range(0, cells.Height).Select(y => cells.GetText(0, y, cells.Width)));
        StringAssert.Contains(screen, "H1: 25.5 | H2: 50 | V1: 1 | V2: -2");
        StringAssert.Contains(screen, "vertical-2: Programmatic -> -2");
        Assert.IsTrue(screen.Contains('▌') || screen.Contains('▐'));
        Assert.IsTrue(screen.Contains('▀') || screen.Contains('▄'));
        Assert.IsTrue(Enumerable.Range(0, cells.Height).Any(y => cells.GetText(1, y, 78) is ['◀', .., '▶']));
    }),
    ($"ScrollBar/{nameof(bar.NativeTrackAndArrowsPaintHitAndReset)}/vertical", () => bar.NativeTrackAndArrowsPaintHitAndReset(ScrollOrientation.Vertical)),
    ($"ScrollBar/{nameof(bar.NativeTrackAndArrowsPaintHitAndReset)}/horizontal", () => bar.NativeTrackAndArrowsPaintHitAndReset(ScrollOrientation.Horizontal)),
    ($"ScrollBar/{nameof(bar.HeldArrowUsesHostClockAndLatestPositionAndStep)}", bar.HeldArrowUsesHostClockAndLatestPositionAndStep),
    ($"ScrollBar/{nameof(bar.EligibilityAndRepeatSwitchCancelTheOldHold)}/hide", () => bar.EligibilityAndRepeatSwitchCancelTheOldHold("hide")),
    ($"ScrollBar/{nameof(bar.EligibilityAndRepeatSwitchCancelTheOldHold)}/detach", () => bar.EligibilityAndRepeatSwitchCancelTheOldHold("detach")),
    ($"ScrollBar/{nameof(bar.EligibilityAndRepeatSwitchCancelTheOldHold)}/disable", () => bar.EligibilityAndRepeatSwitchCancelTheOldHold("disable")),
    ($"ScrollBar/{nameof(bar.EligibilityAndRepeatSwitchCancelTheOldHold)}/unfocusable", () => bar.EligibilityAndRepeatSwitchCancelTheOldHold("unfocusable")),
    ($"ScrollBar/{nameof(bar.EligibilityAndRepeatSwitchCancelTheOldHold)}/dispose", () => bar.EligibilityAndRepeatSwitchCancelTheOldHold("dispose")),
    ($"ScrollBar/{nameof(bar.EligibilityAndRepeatSwitchCancelTheOldHold)}/arrows", () => bar.EligibilityAndRepeatSwitchCancelTheOldHold("arrows")),
    ($"ScrollBar/{nameof(bar.EligibilityAndRepeatSwitchCancelTheOldHold)}/repeat", () => bar.EligibilityAndRepeatSwitchCancelTheOldHold("repeat")),
    ($"ScrollBar/{nameof(bar.StopDuringRepeatCancelsTimerAndCapture)}", bar.StopDuringRepeatCancelsTimerAndCapture),
    ($"ScrollBar/{nameof(bar.BorrowedSceneRestartsWithOnlyTheNewHostClock)}", bar.BorrowedSceneRestartsWithOnlyTheNewHostClock),
    ($"ScrollBar/{nameof(bar.MouseDisableCancelsTheHeldArrowBeforeAnOutsideRelease)}", bar.MouseDisableCancelsTheHeldArrowBeforeAnOutsideRelease),
    ($"ScrollBar/{nameof(bar.AnInFlightArrowPressCannotOutliveAMouseToggle)}/pointer-off", () => bar.AnInFlightArrowPressCannotOutliveAMouseToggle("pointer", false)),
    ($"ScrollBar/{nameof(bar.AnInFlightArrowPressCannotOutliveAMouseToggle)}/pointer-off-on", () => bar.AnInFlightArrowPressCannotOutliveAMouseToggle("pointer", true)),
    ($"ScrollBar/{nameof(bar.AnInFlightArrowPressCannotOutliveAMouseToggle)}/focus-off", () => bar.AnInFlightArrowPressCannotOutliveAMouseToggle("focus", false)),
    ($"ScrollBar/{nameof(bar.AnInFlightArrowPressCannotOutliveAMouseToggle)}/focus-off-on", () => bar.AnInFlightArrowPressCannotOutliveAMouseToggle("focus", true)),
    ($"ScrollBar/{nameof(bar.AnInFlightArrowPressCannotOutliveAMouseToggle)}/position-off-on", () => bar.AnInFlightArrowPressCannotOutliveAMouseToggle("position", true)),
    ($"ScrollBar/{nameof(bar.AFrameCallbackCanInvalidateTheRawPressWaitingForPresentation)}", bar.AFrameCallbackCanInvalidateTheRawPressWaitingForPresentation),
    ($"ScrollBar/{nameof(bar.NativeThumbCapturesAndUsesHalfCellTravelWithoutStartingARepeat)}", bar.NativeThumbCapturesAndUsesHalfCellTravelWithoutStartingARepeat),
    ($"ScrollBar/{nameof(bar.FractionallyTranslatedTrackCapturesItsPaintedThumb)}/horizontal", () => bar.FractionallyTranslatedTrackCapturesItsPaintedThumb(ScrollOrientation.Horizontal)),
    ($"ScrollBar/{nameof(bar.FractionallyTranslatedTrackCapturesItsPaintedThumb)}/vertical", () => bar.FractionallyTranslatedTrackCapturesItsPaintedThumb(ScrollOrientation.Vertical)),
    ($"ScrollBar/{nameof(bar.ReentrantRevealDoesNotKeepAnAcceptedHiddenHold)}", bar.ReentrantRevealDoesNotKeepAnAcceptedHiddenHold),
    ($"ScrollBar/{nameof(bar.ReentrantVisibilityListenerSeesAcceptedMetricsWithoutAStaleClampEvent)}", bar.ReentrantVisibilityListenerSeesAcceptedMetricsWithoutAStaleClampEvent),
    Test($"Editor/{nameof(editor.LayoutResizeAndFocusShareOneNativeEditor)}", editor.LayoutResizeAndFocusShareOneNativeEditor),
    Test($"Editor/{nameof(editor.TerminalCursorFollowsFocusAndClipping)}", editor.TerminalCursorFollowsFocusAndClipping),
    Test($"Editor/{nameof(editor.ContentChangesDrainNativeEventsAndDisposalReleasesOnce)}", editor.ContentChangesDrainNativeEventsAndDisposalReleasesOnce),
    ($"Editor/{nameof(editor.HostedEditorWrapsScrollsAndPaintsTheCaret)}", editor.HostedEditorWrapsScrollsAndPaintsTheCaret),
    ($"Editor/{nameof(editor.PlaceholderSelectionCannotSurviveTheFirstAcceptedEdit)}", editor.PlaceholderSelectionCannotSurviveTheFirstAcceptedEdit),
    ($"Editor/{nameof(editor.NativeScrollCullingHidesTheFocusedEditorWithoutMovingFocus)}", editor.NativeScrollCullingHidesTheFocusedEditorWithoutMovingFocus),
    ($"Editor/{nameof(editor.TenThousandLinesTypeThroughNativeEditorWithoutManagedPreparation)}", editor.TenThousandLinesTypeThroughNativeEditorWithoutManagedPreparation),
    .. new[] { false, true }.Select(keymapDriven =>
        ($"Editor/{nameof(editor.OptionsEditingHelpersStyledPlaceholderWheelAndKeyPolicyUseNativeCells)}/Keymap={keymapDriven}",
            (Func<Task>)(() => editor.OptionsEditingHelpersStyledPlaceholderWheelAndKeyPolicyUseNativeCells(keymapDriven)))),
    Test($"Editor/{nameof(editor.RejectedConstructorReleasesNativeSlotsWithoutCallingSubclassCleanup)}", editor.RejectedConstructorReleasesNativeSlotsWithoutCallingSubclassCleanup),
    Test("Editor/Sandbox/input", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(80, 24, 1);
        new InputDemo().Run(host);
        var cells = host.Capture();
        string screen = string.Join('\n', Enumerable.Range(0, cells.Height).Select(y => cells.GetText(0, y, cells.Width)));
        StringAssert.Contains(screen, "Ada 界");
        StringAssert.Contains(screen, "ada@example.net");
        StringAssert.Contains(screen, "A multilinepaste 👩‍💻 becomes one line.");
    }),
    Test($"Editor/Input/{nameof(field.DefaultsAndConstraintsApplyThroughBaseReferences)}", field.DefaultsAndConstraintsApplyThroughBaseReferences),
    Test($"Editor/Input/{nameof(field.ValueReplacementPlacesTheNativeCaretAndClearsSelectionAndHistory)}", field.ValueReplacementPlacesTheNativeCaretAndClearsSelectionAndHistory),
    Test($"Editor/Input/{nameof(field.LimitsCountWholeGraphemesAtInclusiveBoundaries)}", field.LimitsCountWholeGraphemesAtInclusiveBoundaries),
    Test($"Editor/Input/{nameof(field.InsertionCountsTheSplicedValueAndKeepsSelectionForRejectedText)}", field.InsertionCountsTheSplicedValueAndKeepsSelectionForRejectedText),
    Test($"Editor/Input/{nameof(field.EverySharedEditingActionReportsOnlyEffectiveInputChanges)}", field.EverySharedEditingActionReportsOnlyEffectiveInputChanges),
    Test($"Editor/Input/{nameof(field.ReducingMaxLengthCannotBeUndoneEvenWhenTheCurrentValueFits)}", field.ReducingMaxLengthCannotBeUndoneEvenWhenTheCurrentValueFits),
    ($"Editor/Input/{nameof(field.RawTypingPasteAndEnterUseTheSharedPipelineAndDistinctTypedEvents)}", field.RawTypingPasteAndEnterUseTheSharedPipelineAndDistinctTypedEvents),
    ($"Editor/Input/{nameof(field.BindingsAliasesRepeatsAndPreventDefaultRemainComposable)}", field.BindingsAliasesRepeatsAndPreventDefaultRemainComposable),
    ($"Editor/Input/{nameof(field.InputPasteStillStripsAnsiControlStringsAndKeepsMalformedPayload)}", field.InputPasteStillStripsAnsiControlStringsAndKeepsMalformedPayload),
    ($"Editor/Input/{nameof(field.MultiFieldFormOwnsTabTraversalAndApplicationValidation)}", field.MultiFieldFormOwnsTabTraversalAndApplicationValidation),
    ($"Editor/Input/{nameof(field.AttachedEditorEditsNotifyIndividuallyBeforeNativeChanges)}", field.AttachedEditorEditsNotifyIndividuallyBeforeNativeChanges),
    Test($"Editor/Input/{nameof(field.BlurCommitUsesTheContextLifecycleAndDoesNotValidateOrRepeat)}", field.BlurCommitUsesTheContextLifecycleAndDoesNotValidateOrRepeat),
    Test($"Editor/Input/{nameof(field.ReentrantHandlersReceiveSnapshotsAndDisposalStopsFurtherNotifications)}", field.ReentrantHandlersReceiveSnapshotsAndDisposalStopsFurtherNotifications),
    ($"Editor/Input/{nameof(field.OneRowRenderingScrollsResizesAndShowsPlaceholderAndFocusColors)}", field.OneRowRenderingScrollsResizesAndShowsPlaceholderAndFocusColors),
    .. new[] { false, true }.Select(keymapDriven =>
        ($"Editor/Input/{nameof(field.TextareaStillSupportsMultilineEditingSelectionPasteUndoAndSubmit)}/Keymap={keymapDriven}",
            (Func<Task>)(() => field.TextareaStillSupportsMultilineEditingSelectionPasteUndoAndSubmit(keymapDriven)))),
    ($"Keymap/{nameof(keymap.NormalizedPressRepeatReleaseAndCancellationReachTheOriginalRendererEvent)}", keymap.NormalizedPressRepeatReleaseAndCancellationReachTheOriginalRendererEvent),
    .. new[] { false, true }.Select(enabled =>
        ($"Keymap/{nameof(keymap.BaseLayoutFallbackPreservesDirectPriorityAndThePinnedDigitAndUnicodeRules)}/{enabled}",
            (Func<Task>)(() => keymap.BaseLayoutFallbackPreservesDirectPriorityAndThePinnedDigitAndUnicodeRules(enabled)))),
    ($"Keymap/{nameof(keymap.ParserAddonsComposeAndFreezeWhenLayersAreCompiled)}", keymap.ParserAddonsComposeAndFreezeWhenLayersAreCompiled),
    ($"Keymap/{nameof(keymap.TypedAliasDestinationsUseTheDefaultParsersCanonicalNames)}", keymap.TypedAliasDestinationsUseTheDefaultParsersCanonicalNames),
    ($"Keymap/{nameof(keymap.ExAliasesArgumentValidationAndEnabledMetadataUseTheCommandCatalog)}", keymap.ExAliasesArgumentValidationAndEnabledMetadataUseTheCommandCatalog),
    ($"Keymap/{nameof(keymap.LastExRegistrationInvalidatesPendingInputAndNotifiesStateObservers)}", keymap.LastExRegistrationInvalidatesPendingInputAndNotifiesStateObservers),
    ($"Keymap/{nameof(keymap.TimedLeaderResolvesLateTokensAndClearsOnOwnerAfterAdvanceFocusDisposalAndShutdown)}", keymap.TimedLeaderResolvesLateTokensAndClearsOnOwnerAfterAdvanceFocusDisposalAndShutdown),
    ($"Keymap/{nameof(keymap.TimedLeaderCanClearFromOnArmWithoutReorderingCoreNotifications)}", keymap.TimedLeaderCanClearFromOnArmWithoutReorderingCoreNotifications),
    ($"Keymap/{nameof(keymap.NeovimTimeoutSelectsTheExactOrContinuationAndIsRetiredWithItsRegistration)}", keymap.NeovimTimeoutSelectsTheExactOrContinuationAndIsRetiredWithItsRegistration),
    ("Keymap/LeaderDeadlineFirst", () => keymap.OverdueLeaderAndAmbiguityTimersUseTheEarlierDeadline(100, 200, 0)),
    ("Keymap/AmbiguityDeadlineFirst", () => keymap.OverdueLeaderAndAmbiguityTimersUseTheEarlierDeadline(200, 100, 1)),
    ($"Keymap/{nameof(keymap.GraphExplainsFocusConditionsResolutionShadowingAndCapturedPath)}", keymap.GraphExplainsFocusConditionsResolutionShadowingAndCapturedPath),
    .. new[] { false, true }.Select(fallthrough =>
        ($"Keymap/{nameof(keymap.GraphReachabilityAgreesWithDispatchWhenAnEarlierExactCanBlockALowerPrefix)}/{fallthrough}",
            (Func<Task>)(() => keymap.GraphReachabilityAgreesWithDispatchWhenAnEarlierExactCanBlockALowerPrefix(fallthrough)))),
    ($"Keymap/{nameof(keymap.AdvisoryWarningsAreDeduplicatedWhenALeaderChangesItsStroke)}", keymap.AdvisoryWarningsAreDeduplicatedWhenALeaderChangesItsStroke),
    ($"Keymap/{nameof(keymap.RendererStopInterruptsFallthroughWithinTheSameLayerAndLaterDelivery)}", keymap.RendererStopInterruptsFallthroughWithinTheSameLayerAndLaterDelivery),
    ($"Keymap/{nameof(keymap.PhysicalFallthroughCannotRetargetAnEditorCommandButProgrammaticDispatchUsesLiveFocus)}", keymap.PhysicalFallthroughCannotRetargetAnEditorCommandButProgrammaticDispatchUsesLiveFocus),
    ($"Keymap/{nameof(keymap.ManagedTextareaOverridesSuspendOnlyItsMappingsAndRestoreDefaultsOnDisposal)}", keymap.ManagedTextareaOverridesSuspendOnlyItsMappingsAndRestoreDefaultsOnDisposal),
    ($"Keymap/{nameof(keymap.EditingCommandsWorkForBareEditBufferAndRejectUnsupportedSubmit)}", keymap.EditingCommandsWorkForBareEditBufferAndRejectUnsupportedSubmit),
    Test($"Editor/Input/{nameof(field.HundredsOfReplacementsReuseNativeStorageAndKeepTheEditorAndViewAlive)}", field.HundredsOfReplacementsReuseNativeStorageAndKeepTheEditorAndViewAlive),
    Test($"Editor/Input/{nameof(field.ZeroColumnCharactersAreIncludedInLengthChecksWithoutBeingLost)}", field.ZeroColumnCharactersAreIncludedInLengthChecksWithoutBeingLost),
    Test($"Editor/Input/{nameof(field.SegmentationChangingDeletesAndHistoryCannotExceedMaximum)}", field.SegmentationChangingDeletesAndHistoryCannotExceedMaximum),
    Test($"Editor/Input/{nameof(field.LargeRejectedPasteAllocationsAreBoundedByAvailableCapacity)}", field.LargeRejectedPasteAllocationsAreBoundedByAvailableCapacity),
    Test($"Editor/Input/{nameof(field.ReentrantNativeChangedHandlersSeeEveryCompletedInputSnapshotInEveryVisibilityState)}", field.ReentrantNativeChangedHandlersSeeEveryCompletedInputSnapshotInEveryVisibilityState),
    Test($"Editor/Input/{nameof(field.PlaceholderBackgroundIsCompositedOnlyOnceUnderInheritedOpacity)}", field.PlaceholderBackgroundIsCompositedOnlyOnceUnderInheritedOpacity),
    Test($"Editor/Input/{nameof(field.SharedEditorReplacementNormalizesMixedNativeLineEndingsWithoutFailingPublication)}", field.SharedEditorReplacementNormalizesMixedNativeLineEndingsWithoutFailingPublication),
    Test($"Editor/Input/{nameof(field.SeparatelyInsertedTrailingZeroColumnChunksPreserveSuffixesAndSafeHistory)}", field.SeparatelyInsertedTrailingZeroColumnChunksPreserveSuffixesAndSafeHistory),
    Test($"Editor/Input/{nameof(field.SelectedAndExplicitSuffixDeletionsKeepUnselectedZeroColumnBytesAndHistory)}", field.SelectedAndExplicitSuffixDeletionsKeepUnselectedZeroColumnBytesAndHistory),
    Test($"Editor/Input/{nameof(field.DeletingOrReplacingTheLastVisibleSelectionKeepsBothUnselectedChunks)}", field.DeletingOrReplacingTheLastVisibleSelectionKeepsBothUnselectedChunks),
    Test($"Editor/Input/{nameof(field.DeletingAtTheCaretProtectsTerminalBytesWithoutDuplicatingAnInteriorTail)}", field.DeletingAtTheCaretProtectsTerminalBytesWithoutDuplicatingAnInteriorTail),
    Test($"Editor/Input/{nameof(field.PartialSuffixDeletesKeepBytesOmittedAtBothDisplayRangeEdges)}", field.PartialSuffixDeletesKeepBytesOmittedAtBothDisplayRangeEdges),
    Test($"Editor/Input/{nameof(field.LimitedReplacementAndCombiningInsertionUseTheProvenTrailingBytes)}", field.LimitedReplacementAndCombiningInsertionUseTheProvenTrailingBytes),
    ($"Editor/Input/{nameof(field.HorizontalWheelBubblesWhenNativeCaretCancelsItAndConsumesPresentedMotion)}", field.HorizontalWheelBubblesWhenNativeCaretCancelsItAndConsumesPresentedMotion),
    Test($"Editor/Input/{nameof(field.InputChangedReentryKeepsOneFacadeNotificationPerEditAndRawOrder)}", field.InputChangedReentryKeepsOneFacadeNotificationPerEditAndRawOrder),
    Test($"Editor/Input/{nameof(field.FocusAppearanceAndIncomingBaselineAreAcceptedBeforeCommitCallbacks)}", field.FocusAppearanceAndIncomingBaselineAreAcceptedBeforeCommitCallbacks),
    Test($"Editor/Input/{nameof(field.InvalidPackedColorCannotBeStoredForALaterFocusTransition)}", field.InvalidPackedColorCannotBeStoredForALaterFocusTransition),
    Test($"Editor/Input/{nameof(field.FocusAndCommitCompareTheSameProjectedInputValue)}", field.FocusAndCommitCompareTheSameProjectedInputValue),
    Test($"Editor/Input/{nameof(field.ProjectedValueGetterCanRejectOrSupersedeFocusBeforeNativeGain)}", field.ProjectedValueGetterCanRejectOrSupersedeFocusBeforeNativeGain),
    Test($"Editor/Input/{nameof(field.NativeChunkBoundariesDoNotRequireManagedDisplayColumnSpliceGuesses)}", field.NativeChunkBoundariesDoNotRequireManagedDisplayColumnSpliceGuesses),
    Test($"Editor/Input/{nameof(field.RejectedTrialsDoNotDestroyValidUndoHistoryOrPublishIntermediateValues)}", field.RejectedTrialsDoNotDestroyValidUndoHistoryOrPublishIntermediateValues),
    Test($"Editor/Input/{nameof(field.CheckedSelectionCannotSplitJoinedGraphemesAndRejectedInsertionHistoryIsSafe)}", field.CheckedSelectionCannotSplitJoinedGraphemesAndRejectedInsertionHistoryIsSafe),
    ($"Text/Styled/{nameof(styled.LaterLifecycleMutationsUploadBeforeLayoutEvenWhenYogaSkipsMeasurement)}", styled.LaterLifecycleMutationsUploadBeforeLayoutEvenWhenYogaSkipsMeasurement),
    ($"Text/Styled/{nameof(styled.InlineInheritanceWrapsAsOneFlowAndMutationsReflowThroughTheHostedRuntime)}", styled.InlineInheritanceWrapsAsOneFlowAndMutationsReflowThroughTheHostedRuntime),
    Test($"Text/Styled/{nameof(styled.InlineTreeMovesDetachesValidatesAndDisposesWithExplicitOwnership)}", styled.InlineTreeMovesDetachesValidatesAndDisposesWithExplicitOwnership),
    ($"Text/Styled/{nameof(styled.StyledAssignmentPlainReplacementInsetsAndTruncationUseNativeMeasurement)}", styled.StyledAssignmentPlainReplacementInsetsAndTruncationUseNativeMeasurement),
    ($"Text/Styled/{nameof(styled.GraphemesSplitAcrossChunksAreNotSplitIntoIndependentLayoutRuns)}", styled.GraphemesSplitAcrossChunksAreNotSplitIntoIndependentLayoutRuns),
    ($"Text/Styled/{nameof(styled.NativeTabsKeepStylesAndHiddenInlineMutationsReflowWhenShown)}", styled.NativeTabsKeepStylesAndHiddenInlineMutationsReflowWhenShown),
    ($"Text/Styled/{nameof(documentStyling.BareAndExplicitLinksUseNativeCellsAndEscapeOscControls)}", documentStyling.BareAndExplicitLinksUseNativeCellsAndEscapeOscControls),
    ($"Editor/{nameof(documentStyling.StyledVirtualRangesPaintAndParticipateInTheNormalEditorCommands)}", documentStyling.StyledVirtualRangesPaintAndParticipateInTheNormalEditorCommands),
    ($"Editor/{nameof(documentStyling.SameWidthDeletionUndoAndRedoKeepTheSurvivingNativeHighlight)}", documentStyling.SameWidthDeletionUndoAndRedoKeepTheSurvivingNativeHighlight),
    ($"Text/{nameof(text.OwnedAndBoundNativeMetadataAlignmentScrollingAndSelection)}", text.OwnedAndBoundNativeMetadataAlignmentScrollingAndSelection),
    ($"Text/{nameof(text.NativeInvalidationDistinguishesPaintIdenticalBytesAndChangedBytes)}", text.NativeInvalidationDistinguishesPaintIdenticalBytesAndChangedBytes),
    ($"Text/{nameof(text.BoundViewOwnershipAndNativeTabWidth)}", text.BoundViewOwnershipAndNativeTabWidth),
    ($"Text/{nameof(text.BoundHorizontalOffsetsKeepNativePaintAndSelectionInAgreement)}", text.BoundHorizontalOffsetsKeepNativePaintAndSelectionInAgreement),
    ($"Text/{nameof(text.RejectedBoundOffsetResetDoesNotPublishTheNewMode)}", text.RejectedBoundOffsetResetDoesNotPublishTheNewMode),
    ($"Text/{nameof(text.RejectedBoundConstructorDoesNotRunSubclassCleanupOrDisturbTheOriginalBinding)}", text.RejectedBoundConstructorDoesNotRunSubclassCleanupOrDisturbTheOriginalBinding),
    ($"Text/{nameof(text.RejectedOwnedConstructorCleansUpWithoutCallingSubclass)}", text.RejectedOwnedConstructorCleansUpWithoutCallingSubclass),
    ($"Text/{nameof(text.RecordingPhasesSurroundNativeTextWithoutLeakingTheScope)}", text.RecordingPhasesSurroundNativeTextWithoutLeakingTheScope),
    ($"Text/{nameof(text.StyledCompositionKeepsTypesColorsLinksAndTransparency)}", text.StyledCompositionKeepsTypesColorsLinksAndTransparency),
    ("Text/Sandbox/styled-text", TextDemoChecks.StyledText),
    ("Text/Sandbox/text-nodes", TextDemoChecks.TextNodes),
    ($"LineNumber/{nameof(lineNumbers.CodeFollowsNativeWrapResizeAndFractionalScrollWithoutChangingHitsOrSelection)}", lineNumbers.CodeFollowsNativeWrapResizeAndFractionalScrollWithoutChangingHitsOrSelection),
    ($"LineNumber/{nameof(lineNumbers.TextareaTracksWheelCaretAndDirectNativeDocumentEdits)}", lineNumbers.TextareaTracksWheelCaretAndDirectNativeDocumentEdits),
    ($"LineNumber/{nameof(lineNumbers.TextareaNumbersTheActivePlaceholderAndResizesOnRealTypingAndClearing)}", lineNumbers.TextareaNumbersTheActivePlaceholderAndResizesOnRealTypingAndClearing),
    ($"LineNumber/{nameof(lineNumbers.DecorationsUseLogicalKeysNativeWidthsAndOwnedSettings)}", lineNumbers.DecorationsUseLogicalKeysNativeWidthsAndOwnedSettings),
    ($"LineNumber/{nameof(lineNumbers.LogicalDigitChangesResizeAndReparentingUsesAcceptedChildren)}", lineNumbers.LogicalDigitChangesResizeAndReparentingUsesAcceptedChildren),
    ("LineNumber/RetirementBeforeGutter", () => lineNumbers.FirstRetirementPresentationDropsOnlyTargetDecorationsInEitherPaintOrder(true)),
    ("LineNumber/RetirementAfterGutter", () => lineNumbers.FirstRetirementPresentationDropsOnlyTargetDecorationsInEitherPaintOrder(false)),
    ($"LineNumber/{nameof(lineNumbers.ClippingUsesBothNativePaintBoxesAndDoesNotExposePartialWideSigns)}", lineNumbers.ClippingUsesBothNativePaintBoxesAndDoesNotExposePartialWideSigns),
    ($"LineNumber/{nameof(lineNumbers.AncestorScrollClipsWrappedRowsAndUpdatesARevealedTarget)}", lineNumbers.AncestorScrollClipsWrappedRowsAndUpdatesARevealedTarget),
    ($"LineNumber/{nameof(lineNumbers.CustomProviderUsesItsAcceptedNativeRowsAndCanExplicitlyRequestRefresh)}", lineNumbers.CustomProviderUsesItsAcceptedNativeRowsAndCanExplicitlyRequestRefresh),
    Test("LineNumber/Sandbox", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(60, 16, 1);
        new LineNumberDemo().Run(host);
        Assert.IsTrue(host.Capture().ToPlainText().Contains("▶ 21 const port = 3000;", StringComparison.Ordinal));
    }),
    ($"Diff/{nameof(diff.UnifiedUsesFirstFileAndRemapsAcrossHunksAndNoNewlineMarkers)}", diff.UnifiedUsesFirstFileAndRemapsAcrossHunksAndNoNewlineMarkers),
    ($"Diff/{nameof(diff.ProducerPreamblesShowFirstFileAndPreserveStrictHunkCounts)}", diff.ProducerPreamblesShowFirstFileAndPreserveStrictHunkCounts),
    ("Diff/GnuOnlyInBeforeFirstFile", () => diff.GnuRecursiveStatusRecordsDoNotConsumeHunkLinesOrMaskGarbage(true)),
    ("Diff/GnuOnlyInBetweenFiles", () => diff.GnuRecursiveStatusRecordsDoNotConsumeHunkLinesOrMaskGarbage(false)),
    ($"Diff/{nameof(diff.MalformedAndMetadataOnlyInputReplaceNativeContentAndHits)}", diff.MalformedAndMetadataOnlyInputReplaceNativeContentAndHits),
    ($"Diff/{nameof(diff.DiffOwnsPaneSourceOptionsViewAndPlacementWhileKeepingNativeSelection)}", diff.DiffOwnsPaneSourceOptionsViewAndPlacementWhileKeepingNativeSelection),
    ($"Diff/{nameof(diff.SplitMeasuresClippedPaneAtNativeMinimumWidthAndScrollsInSync)}", diff.SplitMeasuresClippedPaneAtNativeMinimumWidthAndScrollsInSync),
    ($"Diff/{nameof(diff.SplitAlignsNativeWrappedRowsOnFirstPaintResizeAndWheelScroll)}", diff.SplitAlignsNativeWrappedRowsOnFirstPaintResizeAndWheelScroll),
    ($"Diff/{nameof(diff.SplitSyncsHorizontalNativeOffsetsAndHidingGuttersKeepsColors)}", diff.SplitSyncsHorizontalNativeOffsetsAndHidingGuttersKeepsColors),
    ($"Diff/{nameof(diff.HighlightAndMultilineConcealPreservePatchNumbersAndCancelRetiredPanes)}", diff.HighlightAndMultilineConcealPreservePatchNumbersAndCancelRetiredPanes),
    Test("Diff/Sandbox", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(52, 12, 1);
        new DiffDemo().Run(host);
    }),
    ($"TextTable/{nameof(tables.RendersPinnedNarrowTieAndPaddedHardMinimumFixtures)}", tables.RendersPinnedNarrowTieAndPaddedHardMinimumFixtures),
    ($"TextTable/{nameof(tables.MatchesPinnedProportionalAndBalancedWidthsAndWideFullExpansion)}", tables.MatchesPinnedProportionalAndBalancedWidthsAndWideFullExpansion),
    ($"TextTable/{nameof(tables.NativeWrapMeasuresUnicodeClustersAndKeepsBordersAlignedAfterResize)}", tables.NativeWrapMeasuresUnicodeClustersAndKeepsBordersAlignedAfterResize),
    ($"TextTable/{nameof(tables.BordersColorsPaddingGapAndRaggedReplacementUseNativePlacement)}", tables.BordersColorsPaddingGapAndRaggedReplacementUseNativePlacement),
    ($"TextTable/{nameof(tables.CopyMatchesGridAndColumnLockedFormatAndReportsNativeOffsets)}", tables.CopyMatchesGridAndColumnLockedFormatAndReportsNativeOffsets),
    ($"TextTable/{nameof(tables.InFlightReplacementFencesGesturesAndReentrantChangesKeepLatestContent)}", tables.InFlightReplacementFencesGesturesAndReentrantChangesKeepLatestContent),
    ($"TextTable/{nameof(tables.PendingNativeOutputDefersProjectionUntilItsPresentedHits)}", tables.PendingNativeOutputDefersProjectionUntilItsPresentedHits),
    Test($"TextTable/{nameof(tables.ReplacementObserverCanRenderOnlyTheAcceptedGridOnTheOwner)}", tables.ReplacementObserverCanRenderOnlyTheAcceptedGridOnTheOwner),
    ($"TextTable/{nameof(tables.TableContributesOneFormattedBlockBetweenOrdinaryTextParticipants)}", tables.TableContributesOneFormattedBlockBetweenOrdinaryTextParticipants),
    ($"TextTable/{nameof(tables.ConstrainedSceneClipsCellHitsAndRetiresPrivateNativeSubtree)}", tables.ConstrainedSceneClipsCellHitsAndRetiresPrivateNativeSubtree),
    ($"TextTable/{nameof(tables.ScrollingTheAnchorOutsideTheViewportKeepsItsFullNativeRange)}", tables.ScrollingTheAnchorOutsideTheViewportKeepsItsFullNativeRange),
    ($"TextTable/{nameof(tables.ReturningToAnchorCellAfterReflowUsesTheOriginalNativeOffset)}", tables.ReturningToAnchorCellAfterReflowUsesTheOriginalNativeOffset),
    ($"TextTable/{nameof(tables.RetirementClearObserverSeesNeutralProjectionAndPreviousSnapshotSurvives)}", tables.RetirementClearObserverSeesNeutralProjectionAndPreviousSnapshotSurvives),
    ($"TextTable/{nameof(tables.ReplacingProjectedCellsFromAnotherParticipantHookImmediatelyHidesOldRanges)}", tables.ReplacingProjectedCellsFromAnotherParticipantHookImmediatelyHidesOldRanges),
    ($"TextTable/{nameof(tables.AbsoluteAutoWidthRetainsWrappedRowsWhenOuterBordersConsumeTheBudget)}", tables.AbsoluteAutoWidthRetainsWrappedRowsWhenOuterBordersConsumeTheBudget),
    ($"TextTable/{nameof(tables.FractionalWidthAndOriginUseTheNativeAcceptedWrappingBudget)}", tables.FractionalWidthAndOriginUseTheNativeAcceptedWrappingBudget),
    ($"TextTable/{nameof(tables.MeasureOnlyReflowRevalidatesNativeRowHeightWhenRoundedWidthStaysTheSame)}", tables.MeasureOnlyReflowRevalidatesNativeRowHeightWhenRoundedWidthStaysTheSame),
    ($"TextTable/{nameof(tables.HugePointWidthCapsNativeScrollExtentAtTheGridEdge)}", tables.HugePointWidthCapsNativeScrollExtentAtTheGridEdge),
    Test("TextTable/Sandbox", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(62, 17, 1);
        new TextTableDemo().Run(host);
        StringAssert.Contains(host.Capture().ToPlainText(), "東京 and e\u0301 👩‍💻");
    }),
    .. ASCIIFontRenderableTests.PinnedFaces.Keys.Select(face => ($"ASCIIFont/Reference/{face}", (Func<Task>)(() => asciiFonts.MatchesPinnedReferenceCellsAndBands(face)))),
    Test($"ASCIIFont/{nameof(asciiFonts.BufferDrawClipsSignedOriginsAndFallsBackToFirstBand)}", asciiFonts.BufferDrawClipsSignedOriginsAndFallsBackToFirstBand),
    Test($"ASCIIFont/{nameof(asciiFonts.BufferDrawClipsByInkExtentWithoutChangingAdvance)}", asciiFonts.BufferDrawClipsByInkExtentWithoutChangingAdvance),
    ($"ASCIIFont/{nameof(asciiFonts.NativePointerCopiesSourceAndPaintsWholeGraphemesInBothDirections)}", asciiFonts.NativePointerCopiesSourceAndPaintsWholeGraphemesInBothDirections),
    ($"ASCIIFont/{nameof(asciiFonts.SelectsWordsAndLogicalLinesAndContributesToStructuralCopy)}", asciiFonts.SelectsWordsAndLogicalLinesAndContributesToStructuralCopy),
    .. new[] { false, true }.Select(mouse =>
        ($"ASCIIFont/{nameof(asciiFonts.FinishedBitmapSelectionReprojectsStructuralEdgesWhileNewHitsArePending)}/{mouse}",
            (Func<Task>)(() => asciiFonts.FinishedBitmapSelectionReprojectsStructuralEdgesWhileNewHitsArePending(mouse)))),
    Test("ASCIIFont/EditingNewBitmapExtent/text", () => asciiFonts.EditingNewBitmapExtentBeforeItsFirstProjectionCancelsOnlyThatGesture(false)),
    Test("ASCIIFont/EditingNewBitmapExtent/face", () => asciiFonts.EditingNewBitmapExtentBeforeItsFirstProjectionCancelsOnlyThatGesture(true)),
    ($"ASCIIFont/{nameof(asciiFonts.ChangesFencePendingHitsAndRetirementReleasesTheBoundSurface)}", asciiFonts.ChangesFencePendingHitsAndRetirementReleasesTheBoundSurface),
    ($"ASCIIFont/{nameof(asciiFonts.SelectBitmapNamesMatchPinAndRetainDefaultKeyMouseAndWindowing)}", asciiFonts.SelectBitmapNamesMatchPinAndRetainDefaultKeyMouseAndWindowing),
    ($"ASCIIFont/{nameof(asciiFonts.SelectBoundsOnlyConsumeVisibleBitmapInkEvenForVeryLongLabels)}", asciiFonts.SelectBoundsOnlyConsumeVisibleBitmapInkEvenForVeryLongLabels),
    Test($"Image/{nameof(nativeImages.InspectDecodeTransformCompositeAndExportPng)}", nativeImages.InspectDecodeTransformCompositeAndExportPng),
    Test($"Image/{nameof(nativeImages.PaddedPixelsAndExclusiveLeaseRespectOwnership)}", nativeImages.PaddedPixelsAndExclusiveLeaseRespectOwnership),
    .. new[] { ImageFormat.Png, ImageFormat.Gif }.Select(format =>
        ($"Image/{nameof(imageRenderables.NativeBlocksRespectFitCropClippingAndPresentedHits)}/{format}",
            (Func<Task>)(() => imageRenderables.NativeBlocksRespectFitCropClippingAndPresentedHits(format)))),
    Test("Image/DetachedSourceClear", () => imageRenderables.DetachedImageReleasesSourceOnClearOrDispose(false)),
    Test("Image/DetachedSourceDispose", () => imageRenderables.DetachedImageReleasesSourceOnClearOrDispose(true)),
    ($"Image/{nameof(imageRenderables.GraphicsCaptureIsTheNativeFallbackProjectionAndRemainsAnOwnedSnapshot)}", imageRenderables.GraphicsCaptureIsTheNativeFallbackProjectionAndRemainsAnOwnedSnapshot),
    ($"Image/{nameof(imageRenderables.DeferredNativeUploadsScheduleAnotherFrameWithoutApplicationInvalidation)}", imageRenderables.DeferredNativeUploadsScheduleAnotherFrameWithoutApplicationInvalidation),
    ($"Image/{nameof(kittyImages.SelectingZlibRetransmitsAnUnchangedImageWithTheReportedEncoding)}", kittyImages.SelectingZlibRetransmitsAnUnchangedImageWithTheReportedEncoding),
    .. Enum.GetValues<TerminalInputParserMode>().Select(mode =>
        ($"Image/{nameof(kittyImages.TwoProbeRepliesThenUploadAckRemoveFilesAndTeardownRemovesUnansweredUpload)}/{mode}",
            (Func<Task>)(() => kittyImages.TwoProbeRepliesThenUploadAckRemoveFilesAndTeardownRemovesUnansweredUpload(mode)))),
    .. new[] { false, true }.Select(switchBeforePump =>
        ($"Image/{nameof(kittyImages.FilesExpireOnSessionClockEvenWhenPresentationIsBlockedAndModeBecomesInline)}/BeforePump={switchBeforePump}",
            (Func<Task>)(() => kittyImages.FilesExpireOnSessionClockEvenWhenPresentationIsBlockedAndModeBecomesInline(switchBeforePump)))),
    .. Enum.GetValues<TerminalInputParserMode>().Select(mode =>
        ($"Image/{nameof(kittyImages.PendingFileRepliesSurviveEscapeTimeoutAfterStartup)}/{mode}",
            (Func<Task>)(() => kittyImages.PendingFileRepliesSurviveEscapeTimeoutAfterStartup(mode)))),
    .. Enum.GetValues<TerminalInputParserMode>().Select(mode =>
        ($"Image/{nameof(kittyImages.KittyReplyDeferralPreservesTypingAndCancellationKeys)}/{mode}",
            (Func<Task>)(() => kittyImages.KittyReplyDeferralPreservesTypingAndCancellationKeys(mode)))),
    .. Enum.GetValues<TerminalInputParserMode>().SelectMany(mode => new[] { false, true }.Select(beforeCleanup =>
        ($"Image/{nameof(kittyImages.FreshKittyReplyCannotSwallowCtrlCAfterCancellingTransport)}/{mode}/BeforeCleanup={beforeCleanup}",
            (Func<Task>)(() => kittyImages.FreshKittyReplyCannotSwallowCtrlCAfterCancellingTransport(mode, beforeCleanup))))),
    ($"Image/{nameof(kittyImages.ReassigningFileModeDoesNotConsumeTheRetryAfterExpiry)}", kittyImages.ReassigningFileModeDoesNotConsumeTheRetryAfterExpiry),
    ($"Video/{nameof(videos.PlaysToEndWithMonotonicOwnerEventsAndDifferentPresentedFrames)}", videos.PlaysToEndWithMonotonicOwnerEventsAndDifferentPresentedFrames),
    ($"EmbeddedTerminal/{nameof(embeddedTerminal.LocalPtyChildReceivesInputAndResizeAndItsOutputReflows)}", embeddedTerminal.LocalPtyChildReceivesInputAndResizeAndItsOutputReflows),
    Test($"EmbeddedTerminal/{nameof(embeddedTerminal.CheckedResourceComposesClippedCellsAndCopiesNativeState)}", embeddedTerminal.CheckedResourceComposesClippedCellsAndCopiesNativeState),
    ($"EmbeddedTerminal/{nameof(embeddedTerminal.NativeHitsAndSelectionAndFocusedKeyboardFollowSharedRouting)}", embeddedTerminal.NativeHitsAndSelectionAndFocusedKeyboardFollowSharedRouting),
    Test($"EmbeddedTerminal/{nameof(embeddedTerminal.ScrollbackAndModeAwareEncoderPreserveNativeViewportAndReplyBounds)}", embeddedTerminal.ScrollbackAndModeAwareEncoderPreserveNativeViewportAndReplyBounds),
    Test($"EmbeddedTerminal/{nameof(embeddedTerminal.ResizeAndComposeCallbacksCanWriteAndDisposeOnOwner)}", embeddedTerminal.ResizeAndComposeCallbacksCanWriteAndDisposeOnOwner),
    Test($"EmbeddedTerminal/{nameof(embeddedTerminal.WriteAndScrollInvalidateActiveAndNewSelectionsUntilPresentation)}", embeddedTerminal.WriteAndScrollInvalidateActiveAndNewSelectionsUntilPresentation),
    Test($"EmbeddedTerminal/{nameof(embeddedTerminal.WriteAfterComposeCannotBorrowTheFrameThatIsAboutToPresent)}", embeddedTerminal.WriteAfterComposeCannotBorrowTheFrameThatIsAboutToPresent),
    .. new[] { false, true }.Select(remove => ($"EmbeddedTerminal/{nameof(embeddedTerminal.PendingPresentationCannotAuthorizeALaterViewport)}/{remove}",
        (Func<Task>)(() => embeddedTerminal.PendingPresentationCannotAuthorizeALaterViewport(remove)))),
    ($"EmbeddedTerminal/{nameof(embeddedTerminal.PendingRepaintKeepsExistingSelectionCopyableThroughPointerRelease)}", embeddedTerminal.PendingRepaintKeepsExistingSelectionCopyableThroughPointerRelease),
    .. new[] { (false, false), (false, true), (true, true) }.Select(pair => ($"EmbeddedTerminal/{nameof(embeddedTerminal.ForwardedPressKeepsFirstDragAndReleaseOutsideTheTerminal)}/{pair.Item1}/{pair.Item2}",
        (Func<Task>)(() => embeddedTerminal.ForwardedPressKeepsFirstDragAndReleaseOutsideTheTerminal(pair.Item1, pair.Item2)))),
    .. new[] { false, true }.Select(capture => ($"EmbeddedTerminal/{nameof(embeddedTerminal.ChordedPressesRetainBothButtonsIndependently)}/{capture}",
        (Func<Task>)(() => embeddedTerminal.ChordedPressesRetainBothButtonsIndependently(capture)))),
    Test($"EmbeddedTerminal/{nameof(embeddedTerminal.ReentrantDataDeliversEachBatchInOrderAndStopsOnDisposal)}", embeddedTerminal.ReentrantDataDeliversEachBatchInOrderAndStopsOnDisposal),
    ($"EmbeddedTerminal/{nameof(embeddedTerminal.StoppingInResizeCallbackInterruptsRemainingResizeAndComposeNotifications)}", embeddedTerminal.StoppingInResizeCallbackInterruptsRemainingResizeAndComposeNotifications),
    Test($"EmbeddedTerminal/{nameof(embeddedTerminal.AcceptedResizeStillNotifiesWhenSelectionCleanupHidesTheNode)}", embeddedTerminal.AcceptedResizeStillNotifiesWhenSelectionCleanupHidesTheNode),
    ($"EmbeddedTerminal/{nameof(embeddedTerminal.AcceptedResizeSurvivesPauseFromSelectionCleanup)}", embeddedTerminal.AcceptedResizeSurvivesPauseFromSelectionCleanup),
    .. new[] { false, true }.Select(childQuery => ($"EmbeddedTerminal/{nameof(embeddedTerminal.StoppingInDataCallbackDropsReentrantOutputAndRemainingListeners)}/{childQuery}",
        (Func<Task>)(() => embeddedTerminal.StoppingInDataCallbackDropsReentrantOutputAndRemainingListeners(childQuery)))),
    ($"EmbeddedTerminal/{nameof(embeddedTerminal.LegacyChildDoesNotReceiveTextSynthesizedForKittySuperShortcut)}", embeddedTerminal.LegacyChildDoesNotReceiveTextSynthesizedForKittySuperShortcut),
    ($"EmbeddedTerminal/{nameof(embeddedTerminal.LegacyControlCaretAndUnderscoreReachTheChild)}", embeddedTerminal.LegacyControlCaretAndUnderscoreReachTheChild),
    Test("EmbeddedTerminal/ScriptedDemo", () => ScrollDemo(new EmbeddedTerminalDemo(), "Response: 1B5B306E", "Wide cells: 界")),
    ($"Video/{nameof(videos.PausedSeekProducesPreviewSynchronouslyAndFailedReplacementClearsIt)}", videos.PausedSeekProducesPreviewSynchronouslyAndFailedReplacementClearsIt),
    ($"Video/{nameof(videos.DestroyDuringPendingPlaybackKeepsTheFenceAndRetiresFrameDemand)}", videos.DestroyDuringPendingPlaybackKeepsTheFenceAndRetiresFrameDemand),
    ($"Video/{nameof(videos.ADecodeFailureIsReportedFromPausedSeekAndCanBeRetried)}", videos.ADecodeFailureIsReportedFromPausedSeekAndCanBeRetried),
    ($"Video/{nameof(videos.AnUnpaintedSeekCanFailLaterInNativePaintAndRaisesOneError)}", videos.AnUnpaintedSeekCanFailLaterInNativePaintAndRaisesOneError),
    .. new[] { false, true }.SelectMany(pauseInPresented => new[] { false, true }.Select(resumeInListener =>
        ($"Video/{nameof(videos.PausingInFrameListenersKeepsTheCompletedPaintObservation)}/{pauseInPresented}/{resumeInListener}",
            (Func<Task>)(() => videos.PausingInFrameListenersKeepsTheCompletedPaintObservation(pauseInPresented, resumeInListener))))),
    ($"Video/{nameof(videos.PausingInAVideoListenerKeepsTheOtherPaintObservations)}", videos.PausingInAVideoListenerKeepsTheOtherPaintObservations),
    .. new[] { false, true }.Select(reenterOnSeeked =>
        ($"Video/{nameof(videos.ReentrantSeekSupersedesOlderNotificationsBetweenSubscribers)}/{reenterOnSeeked}",
            (Func<Task>)(() => videos.ReentrantSeekSupersedesOlderNotificationsBetweenSubscribers(reenterOnSeeked)))),
    ($"Video/{nameof(videos.ReentrantSeekToTheSamePositionStillNotifiesLaterTimeSubscribersOnce)}", videos.ReentrantSeekToTheSamePositionStillNotifiesLaterTimeSubscribersOnce),
    ($"Video/{nameof(videos.SeekedCanReturnToTheTimeBeingReportedWithoutCancelingItsRemainingListeners)}", videos.SeekedCanReturnToTheTimeBeingReportedWithoutCancelingItsRemainingListeners),
    .. new[] { false, true }.Select(seekToEnd =>
        ($"Video/{nameof(videos.ReentrantUnhostedRenderKeepsEndAfterAllFinalTimeListeners)}/{seekToEnd}",
            (Func<Task>)(() => videos.ReentrantUnhostedRenderKeepsEndAfterAllFinalTimeListeners(seekToEnd)))),
    ($"Video/{nameof(videos.ReentrantEndObservationFollowsTheTimeUpdateThatSupersededAnOlderOne)}", videos.ReentrantEndObservationFollowsTheTimeUpdateThatSupersededAnOlderOne),
    .. new[] { "resume", "stop", "seek", "replace" }.Select(interruption =>
        ($"Video/{nameof(videos.FinalTimeListenerCanInterruptEndDelivery)}/{interruption}",
            (Func<Task>)(() => videos.FinalTimeListenerCanInterruptEndDelivery(interruption)))),
    ($"Video/{nameof(videos.ReadyThatSeeksThenThrowsClearsAutoplayForThatPlayer)}", videos.ReadyThatSeeksThenThrowsClearsAutoplayForThatPlayer),
    ($"Video/{nameof(videos.ThrowingReadyForAnOldPlayerLeavesTheReplacementPlaying)}", videos.ThrowingReadyForAnOldPlayerLeavesTheReplacementPlaying),
    ($"Video/{nameof(videos.HiddenVideoLoopsAndReadyHandlersCanReplaceOrCancelAutoplay)}", videos.HiddenVideoLoopsAndReadyHandlersCanReplaceOrCancelAutoplay),
    ($"Video/{nameof(videos.BorrowedSceneKeepsPlayingAcrossHostsAndSuccessfulReplacement)}", videos.BorrowedSceneKeepsPlayingAcrossHostsAndSuccessfulReplacement),
    ($"Audio/{nameof(nativeAudio.NoDeviceMixUsesNativeVoicesAndGainsAndPreservesTheCursorAcrossStop)}", nativeAudio.NoDeviceMixUsesNativeVoicesAndGainsAndPreservesTheCursorAcrossStop),
    ($"Audio/{nameof(nativeAudio.DecodeFailureAndVoiceExhaustionReportCheckedStatusesAndAllowRecovery)}", nativeAudio.DecodeFailureAndVoiceExhaustionReportCheckedStatusesAndAllowRecovery),
    ($"Audio/{nameof(nativeAudio.TokensAreEngineScopedAndOwnerCloseRetiresLiveEngines)}", nativeAudio.TokensAreEngineScopedAndOwnerCloseRetiresLiveEngines),
    Test($"Audio/{nameof(icy.IcyFramingPreservesAudioAndMetadataOrderAtEverySplit)}", icy.IcyFramingPreservesAudioAndMetadataOrderAtEverySplit),
    Test($"Audio/{nameof(icy.IcyResponseHeadersAreCopiedAndOnlyExplicitIntervalsEnableFraming)}", icy.IcyResponseHeadersAreCopiedAndOnlyExplicitIntervalsEnableFraming),
    Test($"Audio/{nameof(icy.IcyIntervalUsesEcmaScriptTrimCharacters)}", icy.IcyIntervalUsesEcmaScriptTrimCharacters),
    Test($"Audio/{nameof(icy.IcyUtf8MetadataSurvivesSingleByteReadsWithReusedMemoryAndMaximumPadding)}", icy.IcyUtf8MetadataSurvivesSingleByteReadsWithReusedMemoryAndMaximumPadding),
    Test($"Audio/{nameof(icy.IcyStripsOneMatchingUnicodeBomPerMetadataBlock)}", icy.IcyStripsOneMatchingUnicodeBomPerMetadataBlock),
    Test($"Audio/{nameof(icy.IcyFlushReportsTruncatedMetadataAndAcceptsPartialAudioInterval)}", icy.IcyFlushReportsTruncatedMetadataAndAcceptsPartialAudioInterval),
    Test("ASCIIFont/Sandbox", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(80, 24, 1);
        new ASCIIFontDemo().Run(host);
        string frame = host.Capture().ToPlainText();
        StringAssert.Contains(frame, "Bitmap fonts: Block");
        StringAssert.Contains(frame, "██████╗  ██████╗  ███████╗");
    }),
    ($"Markdown/{nameof(markdown.MatchesPinnedDocumentTreeAndCharacterFrame)}", markdown.MatchesPinnedDocumentTreeAndCharacterFrame),
    ($"Markdown/{nameof(markdown.MatchesPinnedNestedListAndVisibleMarkersSnapshots)}", markdown.MatchesPinnedNestedListAndVisibleMarkersSnapshots),
    ($"Markdown/{nameof(markdown.LongStreamBuildsOnlyTheChangingTailAndKeepsPresentedPrefixNodes)}", markdown.LongStreamBuildsOnlyTheChangingTailAndKeepsPresentedPrefixNodes),
    ($"Markdown/{nameof(markdown.EveryStreamingBoundaryMatchesAFullRenderAndRepairsEarlyReferences)}", markdown.EveryStreamingBoundaryMatchesAFullRenderAndRepairsEarlyReferences),
    ($"Markdown/{nameof(markdown.HookTransfersOnlyValidNodesAndClosesTheDefaultFactory)}", markdown.HookTransfersOnlyValidNodesAndClosesTheDefaultFactory),
    ($"Markdown/{nameof(markdown.RecordingAndMeasurementRejectBeforeAnyMarkdownHookOrTreeChange)}", markdown.RecordingAndMeasurementRejectBeforeAnyMarkdownHookOrTreeChange),
    ($"Markdown/{nameof(markdown.TablePresetsAndSafeLinksUseNativeCellsWithoutLoadingMarkup)}", markdown.TablePresetsAndSafeLinksUseNativeCellsWithoutLoadingMarkup),
    ($"Markdown/{nameof(markdown.AttachmentFailureReportsAfterTheNewDocumentIsAccepted)}", markdown.AttachmentFailureReportsAfterTheNewDocumentIsAccepted),
    ($"Markdown/{nameof(markdown.HtmlBlocksAndTagsStayLiteralWithoutSuppressingAdjacentMarkdown)}", markdown.HtmlBlocksAndTagsStayLiteralWithoutSuppressingAdjacentMarkdown),
    ($"Markdown/{nameof(markdown.MatchesPinnedGfmRaggedRowsEscapedPipesAndLonePipes)}", markdown.MatchesPinnedGfmRaggedRowsEscapedPipesAndLonePipes),
    ("Markdown/LonePipeBeforeIndentedCode", () => markdown.MatchesPinnedLonePipeBlockBoundaries(true)),
    ("Markdown/LonePipeBeforeRule", () => markdown.MatchesPinnedLonePipeBlockBoundaries(false)),
    ($"Markdown/{nameof(markdown.LinkedImageAltCellsUseEnclosingTargetWithoutPromotingBlockedLinks)}", markdown.LinkedImageAltCellsUseEnclosingTargetWithoutPromotingBlockedLinks),
    ($"Markdown/{nameof(markdown.ReplacementPublishesSelectionAndAllNotificationsOnlyAfterCommit)}", markdown.ReplacementPublishesSelectionAndAllNotificationsOnlyAfterCommit),
    ($"Markdown/{nameof(markdown.CompletedIndentedCodeAndWrappedDefaultsKeepOwnedNativeContent)}", markdown.CompletedIndentedCodeAndWrappedDefaultsKeepOwnedNativeContent),
    ("Markdown/NestedDefaultWrappers/Dispose", () => markdown.NestedDefaultWrappersCannotLeaveOrRetireIndependently(false)),
    ("Markdown/NestedDefaultWrappers/Recording", () => markdown.NestedDefaultWrappersCannotLeaveOrRetireIndependently(true)),
    ("Markdown/NestedMarkdownOwnership/Direct", () => markdown.NestedMarkdownCannotOwnAnotherDocumentsDefault(false)),
    ("Markdown/NestedMarkdownOwnership/Box", () => markdown.NestedMarkdownCannotOwnAnotherDocumentsDefault(true)),
    .. new[] { false, true }.SelectMany(outerThrows => new[] { false, true }.Select(wrapped =>
        ($"Markdown/AttachedMarkdownOwnership/Throws={outerThrows}/Wrapped={wrapped}",
            (Func<Task>)(() => markdown.AttachedMarkdownCannotAdoptAnotherAttemptsDefault(outerThrows, wrapped))))),
    ($"Markdown/{nameof(markdown.ProvisionalDefaultCanBeAssembledButNotPublishedOrDisposedOutsideItsAttempt)}",
        markdown.ProvisionalDefaultCanBeAssembledButNotPublishedOrDisposedOutsideItsAttempt),
    ($"Markdown/{nameof(markdown.NestedHookCannotPublishOrDisposeTheDefaultContainerWhileItIsBeingBuilt)}",
        markdown.NestedHookCannotPublishOrDisposeTheDefaultContainerWhileItIsBeingBuilt),
    .. new[] { false, true }.SelectMany(cleanupThrows => new[] { false, true }.Select(useComposite =>
        ($"Markdown/CleanupCandidateOwnership/Throws={cleanupThrows}/Composite={useComposite}",
            (Func<Task>)(() => markdown.CandidateAcceptedDuringUnusedDefaultCleanupStaysWithItsNewParent(cleanupThrows, useComposite))))),
    ($"Markdown/{nameof(markdown.NativeStageRollbackKeepsOtherClaimedRootsPrivateDuringCleanup)}",
        markdown.NativeStageRollbackKeepsOtherClaimedRootsPrivateDuringCleanup),
    Test("Markdown/Sandbox", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(60, 24, 1);
        new MarkdownDemo().Run(host);
        var frame = host.Capture().ToPlainText();
        StringAssert.Contains(frame, "Build report");
        StringAssert.Contains(frame, "Console.WriteLine");
    }),
    ($"Box/{nameof(box.FocusRepaintsRetainedBoxAndInheritedTitleWithoutManagedDrawing)}", box.FocusRepaintsRetainedBoxAndInheritedTitleWithoutManagedDrawing),
    ($"Box/{nameof(box.CustomGlyphsAndClearingRepaintBandsWithoutLosingTitlesOrSides)}", box.CustomGlyphsAndClearingRepaintBandsWithoutLosingTitlesOrSides),
    ($"Box/{nameof(box.TitleFitsByNativeColumnsAndCanBeClearedIndependently)}", box.TitleFitsByNativeColumnsAndCanBeClearedIndependently),
    ($"Box/{nameof(box.RejectedBoxDetailsAndPaintLeavePublishedStateAndAcceptedCellsIntact)}", box.RejectedBoxDetailsAndPaintLeavePublishedStateAndAcceptedCellsIntact),
    ($"Box/Golden/{nameof(golden.TransparentNativeBoxBorderComposesOverVisibleGlyphs)}", golden.TransparentNativeBoxBorderComposesOverVisibleGlyphs),
    .. new[] { (Width: 74, Height: 22), (Width: 80, Height: 24), (Width: 120, Height: 40) }.Select(size =>
        Test($"Box/Sandbox/{size.Width}x{size.Height}", () =>
        {
            using DemoHost host = DemoHost.CreateHeadless(size.Width, size.Height, 1);
            new BoxGalleryDemo().Run(host);
            string frame = host.Capture().ToPlainText();
            foreach (string label in new[] { "1. Standard box", "2. Title", "3. Colored title", "4. Transparent border", "5. Background fill",
                "6. Padding", "7. Margin", "8. Horizontal center", "9. Vertical center", "10. Nested box" })
                StringAssert.Contains(frame, label);
        })),
    Test("Box/Sandbox/styles", () =>
    {
        using DemoHost host = DemoHost.CreateHeadless(80, 24, 1);
        new BoxGalleryDemo().Run(host);
        CellFrame frame = host.Capture();
        Color red = Color.Rgb(255, 0, 0), blue = Color.Rgb(0, 0, 255);
        Assert.AreEqual("┌─Title", frame.GetText(27, 1, 7));
        Assert.AreEqual("C", frame[56, 1].Text);
        Assert.AreEqual(red, frame[56, 1].Foreground);
        Assert.AreEqual("  Colorful title ", frame.GetText(0, 7, 17)); // The transparent border keeps its title.
        Assert.AreEqual(red, frame[2, 7].Foreground);
        Assert.AreEqual(blue, frame[40, 10].Background);
        Assert.AreEqual("│ 6. Padding", frame.GetText(54, 9, 12));
        Assert.AreEqual(" ┌", frame.GetText(0, 14, 2)); // One cell of margin on the left and top.
        Assert.AreEqual("│  8. Horizontal center", frame.GetText(27, 14, 23));
        Assert.AreEqual("│9. Vertical center", frame.GetText(54, 15, 19));
        Assert.AreEqual("│┌", frame.GetText(0, 19, 2));
        Assert.AreEqual(red, frame[40, 22].Background);
        Assert.AreEqual(blue, frame[40, 20].Background);
    }),
    .. new[] { (Width: 74, Height: 22), (Width: 80, Height: 24), (Width: 120, Height: 40) }.Select(size =>
        Test($"Border/Sandbox/{size.Width}x{size.Height}", () =>
        {
            using DemoHost host = DemoHost.CreateHeadless(size.Width, size.Height, 1);
            new BorderGalleryDemo().Run(host);
            CellFrame frame = host.Capture();
            // Every glyph is one cell wide, so string indexes are cell columns.
            string[] rows = frame.ToPlainText().Split('\n');
            Color fill = Palette.Selection, empty = Palette.Background;

            int styles = Array.FindIndex(rows, row => row.StartsWith("Styles", StringComparison.Ordinal)) + 1;
            int sides = Array.FindIndex(rows, row => row.StartsWith("Sides", StringComparison.Ordinal)) + 1;
            int titles = Array.FindIndex(rows, row => row.StartsWith("Titles", StringComparison.Ordinal)) + 1;
            int[] lefts = [.. "┌╔╭┏".Select(corner => rows[styles].IndexOf(corner))];
            int[] rights = [.. "┐╗╮┓".Select(corner => rows[styles].IndexOf(corner))];
            Assert.AreEqual(0, lefts[0]);
            Assert.AreEqual(size.Width - 1, rights[3]);

            string[] names = ["Single", "Double", "Rounded", "Heavy"];
            string horizontal = "─═─━", vertical = "│║│┃", bottomLeft = "└╚╰┗", bottomRight = "┘╝╯┛";
            for (int i = 0; i < names.Length; i++)
            {
                int width = rights[i] - lefts[i] + 1;
                Assert.AreEqual(new string(horizontal[i], width - 2), frame.GetText(lefts[i] + 1, styles, width - 2));
                Assert.AreEqual(vertical[i] + names[i], frame.GetText(lefts[i], styles + 1, names[i].Length + 1));
                Assert.AreEqual(vertical[i].ToString(), frame[rights[i], styles + 1].Text);
                Assert.AreEqual(bottomLeft[i].ToString(), frame[lefts[i], sides - 2].Text);
                Assert.AreEqual(bottomRight[i].ToString(), frame[rights[i], sides - 2].Text);
            }

            // Only enabled sides are drawn, and each one moves the filled content in by one cell.
            (string Label, int Left, int Top, int Bottom)[] cases = [("None", 0, 0, 0), ("Left", 1, 0, 0), ("Top, bottom", 0, 1, 1), ("Top, left", 1, 1, 0)];
            for (int i = 0; i < cases.Length; i++)
            {
                var (label, left, top, bottom) = cases[i];
                Assert.AreEqual(label, frame.GetText(lefts[i] + left, sides + top, label.Length));
                string position = $"content at {left},{top}";
                Assert.AreEqual(position, frame.GetText(lefts[i] + left, sides + top + 1, position.Length));
                int middle = sides + 2, last = titles - 2;
                Assert.AreEqual(left == 0 ? fill : empty, frame[lefts[i], middle].Background);
                Assert.AreEqual(left == 0 ? " " : "│", frame[lefts[i], last - bottom].Text);
                Assert.AreEqual(fill, frame[lefts[i] + left, middle].Background);
                Assert.AreEqual(fill, frame[rights[i], middle].Background);
                Assert.AreEqual(top == 0 ? fill : empty, frame[rights[i], sides].Background);
                Assert.AreEqual(top == 0 ? " " : "─", frame[rights[i], sides].Text);
                Assert.AreEqual(bottom == 0 ? fill : empty, frame[rights[i], last].Background);
                Assert.AreEqual(bottom == 0 ? " " : "─", frame[rights[i], last].Text);
            }
            Assert.AreEqual("┌", frame[lefts[3], sides].Text);

            int end = size.Height - 1;
            Assert.AreEqual("┌─Top left─", frame.GetText(lefts[0], titles, 11));
            Assert.AreEqual("─Bottom right─┘", frame.GetText(rights[0] - 14, end, 15));
            Centered("Top center", titles);
            Centered("Bottom center", end);
            Assert.AreEqual("─Top right─┐", frame.GetText(rights[2] - 11, titles, 12));
            Assert.AreEqual("└─Bottom left─", frame.GetText(lefts[2], end, 14));
            Assert.AreEqual("┌─Title color─", frame.GetText(lefts[3], titles, 14));
            Assert.AreEqual("└─Both titles─", frame.GetText(lefts[3], end, 14));
            foreach (int row in new[] { titles, end })
            {
                Assert.AreEqual(Palette.Warning, frame[lefts[3] + 2, row].Foreground);
                Assert.AreEqual(Color.White, frame[lefts[3], row].Foreground);
                Assert.AreEqual(Color.White, frame[lefts[0] + 2, row].Foreground);
            }

            void Centered(string title, int row)
            {
                int start = rows[row].IndexOf(title, StringComparison.Ordinal);
                Assert.AreEqual(start - lefts[1], rights[1] - (start + title.Length - 1), 1);
            }
        })),
    .. new[] { (Width: 74, Height: 22), (Width: 80, Height: 24), (Width: 117, Height: 37) }.Select(size =>
        Test($"RelativePositioning/Sandbox/{size.Width}x{size.Height}", () =>
        {
            HashSet<(int X, int Y)> positionsA = [], positionsB = [];
            for (int frames = 1; frames <= 24; frames++)
            {
                using DemoHost host = DemoHost.CreateHeadless(size.Width, size.Height, frames);
                new RelativePositioningDemo().Run(host);
                CellFrame frame = host.Capture();
                string[] rows = frame.ToPlainText().Split('\n');
                // Every glyph is one cell wide, so string indexes are cell columns.
                (int X, int Y) Find(string text)
                {
                    int y = Array.FindIndex(rows, row => row.Contains(text, StringComparison.Ordinal));
                    Assert.IsTrue(y >= 0, $"Frame {frames} does not show '{text}'.");
                    return (rows[y].IndexOf(text, StringComparison.Ordinal), y);
                }

                // Fractional insets must not change the size or the relative placement of any descendant.
                (int X, int Y) a = Find("╔═"), b = Find("╭─Parent B (moves vertically)──╮");
                Assert.AreEqual("║┌─Child 1─┐┌─Child 2─┐┌─Child 3─┐║", frame.GetText(a.X, a.Y + 1, 35));
                Assert.AreEqual("║│grow 1   ││grow 1   ││grow 1   │║", frame.GetText(a.X, a.Y + 2, 35));
                Assert.AreEqual("║│min 8    ││min 8    ││min 8    │║", frame.GetText(a.X, a.Y + 3, 35));
                Assert.AreEqual("║└─────────┘└─────────┘└─────────┘║", frame.GetText(a.X, a.Y + 4, 35));
                Assert.AreEqual("╚═════════════════════════════════╝", frame.GetText(a.X, a.Y + 5, 35));
                StringAssert.StartsWith(frame.GetText(b.X, b.Y + 2, 32), "│ Parent inset: top ");
                Assert.AreEqual("│ Child at (2,3) in parent     │", frame.GetText(b.X, b.Y + 3, 32));
                Assert.AreEqual("│ Child at (2,4) in parent     │", frame.GetText(b.X, b.Y + 4, 32));
                Assert.AreEqual("╰──────────────────────────────╯", frame.GetText(b.X, b.Y + 6, 32));
                Assert.AreEqual((0, size.Height - 7), Find("┌──Static parent (doesn't move)"));
                Assert.AreEqual("│Child at (1,2) clips at the paren│", frame.GetText(0, size.Height - 5, 35));
                Find(frames < 3 ? "speed: 4000 ms" : "speed: 3700 ms");
                positionsA.Add(a);
                positionsB.Add(b);
            }

            Assert.IsTrue(positionsA.Select(position => position.X).Distinct().Count() > 2);
            Assert.IsTrue(positionsA.Select(position => position.Y).Distinct().Count() > 2);
            Assert.IsTrue(positionsB.Select(position => position.Y).Distinct().Count() > 2);
            Assert.AreEqual(1, positionsB.Select(position => position.X).Distinct().Count());
        })),
    .. new[] { (Width: 76, Height: 20), (Width: 80, Height: 24), (Width: 150, Height: 40) }.Select(size =>
        Test($"LayoutSwitching/Sandbox/{size.Width}x{size.Height}", () =>
        {
            (string Header, string[] Labels)[] modes =
            [
                ("Horizontal (1/4)", ["LEFT SIDEBAR", "MAIN CONTENT"]),
                ("Vertical (2/4)", ["TOP BAR", "MAIN CONTENT"]),
                ("Centered (3/4)", ["CENTERED CONTENT"]),
                ("Three column (4/4)", ["LEFT", "CENTER", "RIGHT"])
            ];
            string[] labels = ["LEFT", "LEFT SIDEBAR", "TOP BAR", "MAIN CONTENT", "CENTERED CONTENT", "CENTER", "RIGHT"];
            (int X, int Y) start = default;
            for (int frames = 1; frames <= 5; frames++)
            {
                using DemoHost host = DemoHost.CreateHeadless(size.Width, size.Height, frames);
                new LayoutSwitchingDemo().Run(host);
                CellFrame frame = host.Capture();
                string[] rows = frame.ToPlainText().Split('\n');
                // Every glyph is one cell wide, so string indexes are cell columns.
                (int X, int Y) Find(string text)
                {
                    int y = Array.FindIndex(rows, row => row.Contains(text, StringComparison.Ordinal));
                    Assert.IsTrue(y >= 0, $"Frame {frames} does not show '{text}'.");
                    return (rows[y].IndexOf(text, StringComparison.Ordinal), y);
                }

                var mode = modes[(frames - 1) % modes.Length];
                Find($"{mode.Header} · ");
                // Only this layout's panels are visible. The anchor's own label also contains RIGHT.
                string panels = string.Join('\n', rows[3..^3]).Replace("BOTTOM RIGHT", "", StringComparison.Ordinal);
                CollectionAssert.AreEquivalent(mode.Labels,
                    labels.Where(label => System.Text.RegularExpressions.Regex.IsMatch(panels, $@"│ *{label} *│")).ToArray());

                Assert.AreEqual((size.Width - 21, size.Height - 7), Find("┌──────────────────┐"));
                Assert.AreEqual("│   BOTTOM RIGHT   │", frame.GetText(size.Width - 21, size.Height - 6, 20));
                Find($"V overlay {(frames == 3 ? "off" : "on")}");
                Assert.AreEqual(frames != 3, frame.ToPlainText().Contains("│ MOVE │", StringComparison.Ordinal));
                if (frames == 1) start = Find("│ MOVE │");
                else if (frames == 2) Assert.AreEqual((start.X + 1, start.Y + 1), Find("│ MOVE │"));
                // The scripted moves run past the left and bottom edges, then the right one, and step back up.
                else if (frames == 4) Assert.AreEqual((0, size.Height - 3 - 4 + 1), Find("│ MOVE │"));
                else if (frames == 5) Assert.AreEqual((size.Width - 8, size.Height - 3 - 9 + 1), Find("│ MOVE │"));

                // Percentages resolve against the viewport until a minimum or maximum takes over.
                int content = size.Height - 6, last = size.Height - 4;
                switch ((frames - 1) % modes.Length)
                {
                    case 0:
                        Assert.AreEqual("┐┌", frame.GetText(Math.Max(15, (int)Math.Round(size.Width * .2)) - 1, 3, 2));
                        Assert.AreEqual("└", frame[0, last].Text);
                        Assert.AreEqual("┘", frame[size.Width - 1, last].Text);
                        break;
                    case 1:
                        Assert.AreEqual("└", frame[0, 3 + Math.Max(4, (int)Math.Round(content * .2)) - 1].Text);
                        Assert.AreEqual("┘", frame[size.Width - 1, last].Text);
                        break;
                    case 2:
                        int top = Array.FindIndex(rows, 3, row => row.Contains('┌')), bottom = Array.FindIndex(rows, 3, row => row.Contains('└'));
                        int left = rows[top].IndexOf('┌'), right = rows[top].IndexOf('┐');
                        Assert.AreEqual(Math.Min(80, size.Width * .6), right - left + 1, 1);
                        Assert.AreEqual(content * .8, bottom - top + 1, 1);
                        // The space around the panel is equal on opposite sides, within a cell of rounding.
                        Assert.AreEqual(left, size.Width - 1 - right, 1);
                        Assert.AreEqual(top - 3, last - bottom, 1);
                        break;
                    case 3:
                        // A 22.5-cell share may round either way; the 12-cell minimum is exact.
                        double side = Math.Max(12, size.Width * .15), rounding = side > 12 ? 1 : 0;
                        Assert.AreEqual(side - 1, rows[3].IndexOf("┐┌", StringComparison.Ordinal), rounding);
                        Assert.AreEqual(size.Width - side - 1, rows[3].LastIndexOf("┐┌", StringComparison.Ordinal), rounding);
                        Assert.AreEqual("└", frame[0, last].Text);
                        Assert.AreEqual("┘", frame[size.Width - 1, last].Text);
                        break;
                }
            }
        })),
    .. new[] { (Width: 76, Height: 22), (Width: 80, Height: 24), (Width: 121, Height: 41) }.Select(size =>
        Test($"NestedZIndex/Sandbox/{size.Width}x{size.Height}", () =>
        {
            Color a1 = Color.Rgb(34, 0, 68), a2 = Color.Rgb(68, 0, 68), b1 = Color.Rgb(0, 68, 34), b2 = Color.Rgb(0, 68, 0),
                c1 = Color.Rgb(68, 34, 0), c2 = Color.Rgb(68, 68, 0);
            // The colors are the topmost boxes where A1/B1, A2/B1, A2/B1/B2, B2/C1 and A2/B1/C1 overlap.
            (string Name, int A, int B, int C, Color[] Top)[] phases =
            [
                ("Original hierarchy", 100, 50, 20, [a1, a2, a2, b2, a2]),
                ("C on top", 50, 20, 100, [a1, a2, a2, c1, c1]),
                ("B on top", 20, 100, 50, [b1, b1, b1, b2, b1]),
                ("Equal parents", 60, 60, 60, [b1, b1, b1, c1, c1])
            ];
            for (int frames = 1; frames <= 5; frames++)
            {
                using DemoHost host = DemoHost.CreateHeadless(size.Width, size.Height, frames);
                new NestedZIndexDemo().Run(host);
                CellFrame frame = host.Capture();
                string screen = frame.ToPlainText();
                int number = (frames - 1) % phases.Length;
                var phase = phases[number];
                StringAssert.Contains(screen, $"Phase {number + 1}/4: {phase.Name} · parent z-indices A={phase.A} B={phase.B} C={phase.C}");
                StringAssert.Contains(screen, frames < 3 ? "speed: 2000 ms" : "speed: 1800 ms");
                // Every label stays readable, whichever group is on top.
                foreach (string label in new[] { $"Parent A (z={phase.A})", $"Parent B (z={phase.B})", $"Parent C (z={phase.C})",
                    "A1 z=10", "A2 z=5", "B1 z=20", "B2 z=15", "C1 z=30", "C2 z=25" })
                    StringAssert.Contains(screen, label);

                // Every glyph is one cell wide, so string indexes are cell columns.
                string[] rows = screen.Split('\n');
                int top = Array.FindIndex(rows, row => row.Contains("Parent A", StringComparison.Ordinal)), left = rows[top].IndexOf('┌');
                Assert.AreEqual((size.Width - 74) / 2.0, left, 1);
                Color At(int x, int y) => frame[left + x, top + y].Background;
                (int X, int Y)[] overlaps = [(22, 3), (25, 7), (34, 8), (48, 9), (36, 6)];
                CollectionAssert.AreEqual(phase.Top, overlaps.Select(cell => At(cell.X, cell.Y)).ToArray(), $"Frame {frames}");
                // Inside a parent the first child always covers the second, which was added later.
                Assert.AreEqual(a1, At(16, 4));
                Assert.AreEqual(c1, At(60, 10));
                Assert.AreEqual(c2, At(60, 12));
            }
        })),
    .. new[] { (Width: 60, Height: 18), (Width: 80, Height: 24), (Width: 121, Height: 41) }.Select(size =>
        Test($"CustomRenderable/Sandbox/{size.Width}x{size.Height}", () =>
        {
            (string Label, double Progress, string[] Small)[] states =
            [
                ("Build", 0.25, ["   Build    ", "Build ", "B…"]),
                ("Publishing the new packages", 0.6, ["Publishing …", "Publi…", "P…"]),
                ("Done", 1, ["    Done    ", " Done ", "D…"])
            ];
            for (int frames = 1; frames <= 4; frames++)
            {
                using DemoHost host = DemoHost.CreateHeadless(size.Width, size.Height, frames);
                new CustomRenderableDemo().Run(host);
                CellFrame frame = host.Capture();
                // Every glyph is one cell wide, so string indexes are cell columns.
                string[] rows = frame.ToPlainText().Split('\n');
                int number = (frames - 1) % states.Length;
                var (label, progress, small) = states[number];
                StringAssert.Contains(rows[^1], $"State {number + 1}/3 · Label \"{label}\" · Value {progress:0.00}");

                // The label is centered over the native fill, and the native border stays intact.
                int top = Array.FindIndex(rows, row => row.StartsWith('┌')), bottom = Array.FindIndex(rows, row => row.StartsWith('└'));
                int middle = top + 1 + (bottom - top - 2) / 2;
                int left = rows[top].IndexOf('┌', 1), right = rows[top].IndexOf('┐', left), inner = right - left - 1;
                string shown = frame.GetText(left + 1, middle, inner);
                Assert.AreEqual(label.Length <= inner ? label : label[..(inner - 1)] + "…", shown.Trim());
                Assert.AreEqual(shown.Length - shown.TrimEnd().Length, shown.Length - shown.TrimStart().Length, 1);
                Assert.AreEqual("│", frame[left, middle].Text);
                Assert.AreEqual("│", frame[right, middle].Text);
                Assert.AreEqual(Palette.Selection, frame[left + 1 + inner / 2, middle].Background);

                // Small boxes shorten the label, and draw none without interior cells.
                int fixedTop = Array.FindIndex(rows, bottom + 1, row => row.StartsWith('┌'));
                Assert.AreEqual("┌────────────┐ ┌──────┐ ┌──┐ ┌┐ ┌────────────┐", rows[fixedTop].TrimEnd());
                Assert.AreEqual($"│{small[0]}│ │{small[1]}│ │{small[2]}│ └┘ └────────────┘", rows[fixedTop + 1].TrimEnd());
                Assert.AreEqual("└────────────┘ └──────┘ └──┘", rows[fixedTop + 2].TrimEnd());

                int meter = size.Height - 2, filled = (int)Math.Round(size.Width * progress);
                for (int x = 0; x < size.Width; x++)
                    Assert.AreEqual(x < filled ? Palette.Success : Palette.Panel, frame[x, meter].Background, $"Meter cell {x}");
            }
        })),
    Test($"Golden/{nameof(golden.UnicodeFrameMatchesReviewedGolden)}", golden.UnicodeFrameMatchesReviewedGolden),
    Test($"Golden/{nameof(golden.ReviewedNativeUnicodeCellBoundaries)}", golden.ReviewedNativeUnicodeCellBoundaries),
    Test($"Testing/{nameof(testing.ManualTimeCoalescesPeriodsAndUsesRegistrationOrder)}", testing.ManualTimeCoalescesPeriodsAndUsesRegistrationOrder),
    Test("Testing/ManualTimeCallbackFailure", () => testing.ManualTimeRunsTheWholeDueBatchBeforeReportingFailures(false)),
    Test("Testing/ManualTimeMultipleCallbackFailures", () => testing.ManualTimeRunsTheWholeDueBatchBeforeReportingFailures(true)),
    ("Testing/PacedFrameAfterTimerFailure/Advance", () => testing.ThrowingTimerDoesNotStrandAPacedNativeFrame(false)),
    ("Testing/PacedFrameAfterTimerFailure/Flush", () => testing.ThrowingTimerDoesNotStrandAPacedNativeFrame(true)),
    ($"Testing/{nameof(testing.PresentationAndRecorderOwnTheDeliveredFrames)}", testing.PresentationAndRecorderOwnTheDeliveredFrames),
    ("Testing/LegacyKeys", () => testing.NamedKeysTypeAndPasteThroughTheRealInputSource(TestKeyboardMode.Legacy)),
    ("Testing/LegacyControlChords/Managed", () => testing.LegacyControlChordsStayDistinctFromNamedControlKeys(TerminalInputParserMode.Managed)),
    ("Testing/LegacyControlChords/Native", () => testing.LegacyControlChordsStayDistinctFromNamedControlKeys(TerminalInputParserMode.Native)),
    ("Testing/LegacyControlChords/Shadow", () => testing.LegacyControlChordsStayDistinctFromNamedControlKeys(TerminalInputParserMode.Shadow)),
    ("Testing/ModifyOtherKeys", () => testing.NamedKeysTypeAndPasteThroughTheRealInputSource(TestKeyboardMode.ModifyOtherKeys)),
    ("Testing/KittyManaged", () => testing.KittyReportsHaveRealModifiersAndEventKindsWithoutNegotiating(TerminalInputParserMode.Managed)),
    ("Testing/KittyNative", () => testing.KittyReportsHaveRealModifiersAndEventKindsWithoutNegotiating(TerminalInputParserMode.Native)),
    ("Testing/KittyShadow", () => testing.KittyReportsHaveRealModifiersAndEventKindsWithoutNegotiating(TerminalInputParserMode.Shadow)),
    ($"Testing/{nameof(testing.MouseRoutesClickDragAndHorizontalScrollAgainstPresentedHits)}", testing.MouseRoutesClickDragAndHorizontalScrollAgainstPresentedHits),
    ($"Testing/{nameof(testing.WaitsDriveManualDeadlinesAndDistinguishVisualAndSchedulerIdle)}", testing.WaitsDriveManualDeadlinesAndDistinguishVisualAndSchedulerIdle),
    ($"Headless/{nameof(headless.StatefulUiMountsChangesRendersInspectsAndDisposesDeterministically)}", headless.StatefulUiMountsChangesRendersInspectsAndDisposesDeterministically),
    ($"Headless/{nameof(headless.RunUntilIdleDistinguishesNoPendingWorkFromABoundedLiveLoop)}", headless.RunUntilIdleDistinguishesNoPendingWorkFromABoundedLiveLoop),
    ($"Headless/{nameof(headless.WorkAlreadyDueRunsWithinTheOperationThatCausedIt)}", headless.WorkAlreadyDueRunsWithinTheOperationThatCausedIt),
    ($"Headless/{nameof(headless.BoundedBusyLoopsThatAreNotLiveAreReported)}", headless.BoundedBusyLoopsThatAreNotLiveAreReported),
    ($"Headless/{nameof(headless.RunUntilIdleResolvesInputAndCapabilityTimersAtTheirDueTime)}", headless.RunUntilIdleResolvesInputAndCapabilityTimersAtTheirDueTime),
    ($"Headless/{nameof(headless.RunUntilIdleDrivesNativeSuspendDeadlinesWithoutProbingOutput)}", headless.RunUntilIdleDrivesNativeSuspendDeadlinesWithoutProbingOutput),
    ("Headless/RestoreDeadlinesStayPassiveWhenCaptureAdmissionIsRejected", () => headless.StateAndCaptureDuringStopDoNotDriveNativeRestoreDeadlines(false)),
    ("Headless/RestoreDeadlinesStayPassiveWhenQueuedCaptureIsCancelled", () => headless.StateAndCaptureDuringStopDoNotDriveNativeRestoreDeadlines(true)),
    ($"Headless/{nameof(headless.IdleObservesFinalRunCompletionAfterTheOwnerSample)}", headless.IdleObservesFinalRunCompletionAfterTheOwnerSample),
    ($"Headless/{nameof(headless.IdlePropagatesWriterFailureInsteadOfReportingBackpressureDuringTeardown)}", headless.IdlePropagatesWriterFailureInsteadOfReportingBackpressureDuringTeardown),
    ($"Headless/{nameof(headless.CaptureObservesOnlyDeliveredFramesEvenWithLaterOutputBlocked)}", headless.CaptureObservesOnlyDeliveredFramesEvenWithLaterOutputBlocked),
    ($"Headless/{nameof(headless.InFlightFlushWithoutPendingFramePreventsIdle)}", headless.InFlightFlushWithoutPendingFramePreventsIdle),
    ($"Headless/{nameof(headless.IdleDoesNotPollAnAcceptedFlushAfterTerminalStop)}", headless.IdleDoesNotPollAnAcceptedFlushAfterTerminalStop),
    ($"Headless/{nameof(headless.FailedEncodeNeverReplacesTheRememberedPresentation)}", headless.FailedEncodeNeverReplacesTheRememberedPresentation),
    ($"Headless/{nameof(headless.NativeVerifyDefaultUsesRetainedBandsAndSkipsNotForcedFullPath)}", headless.NativeVerifyDefaultUsesRetainedBandsAndSkipsNotForcedFullPath),
    ($"Headless/{nameof(headless.CaptureDoesNotDrainOrAdvanceQueuedLiveWork)}", headless.CaptureDoesNotDrainOrAdvanceQueuedLiveWork),
    ($"Headless/{nameof(headless.IdleIncludesQueuedLeaseReleaseButNotAnUnchangedOffscreenLease)}", headless.IdleIncludesQueuedLeaseReleaseButNotAnUnchangedOffscreenLease),
    ("Headless/RawInputFailure", () => headless.InputFailureFaultsTheRunAfterCleanupWhileDispatchFailuresAreObserved(false)),
    ("Headless/NormalizedInputFailure", () => headless.InputFailureFaultsTheRunAfterCleanupWhileDispatchFailuresAreObserved(true)),
    ($"Headless/{nameof(headless.PaintFrameCallbackAndResizeFailuresSurfaceTheRunFailure)}", headless.PaintFrameCallbackAndResizeFailuresSurfaceTheRunFailure),
    ($"Headless/{nameof(headless.EndOfInputFlushesPendingInputThenStopsThroughTheInputSource)}", headless.EndOfInputFlushesPendingInputThenStopsThroughTheInputSource),
    ($"Headless/{nameof(headless.HandlerStopCompletesTheTriggeringInputAndLaterOperationsFail)}", headless.HandlerStopCompletesTheTriggeringInputAndLaterOperationsFail),
    ($"Headless/{nameof(headless.DisposalJoinsTheRunAndReleasesTheOwnedTreeLeasesAndTimers)}", headless.DisposalJoinsTheRunAndReleasesTheOwnedTreeLeasesAndTimers),
    ($"Headless/{nameof(headless.DisposalRethrowsAnUnobservedRunFailureOnce)}", headless.DisposalRethrowsAnUnobservedRunFailureOnce),
    .. new[] { TerminalInputParserMode.Managed, TerminalInputParserMode.Native }.SelectMany(mode => new[]
    {
        Test($"Parser/{mode}/EverySplitAndSingleByteReads", () => parser.EverySplitAndSingleByteReadsProduceIdenticalKeysAndPaste(mode)),
        Test($"Parser/{mode}/LegacyKeys", () => parser.LegacyKeysAndModifiersAreNormalizedWithoutInventingReleases(mode)),
        Test($"Parser/{mode}/RxvtAndDa1", () => parser.RxvtShiftArrowsRemainKeysAlongsideDeviceAttributeRepliesAtEverySplit(mode)),
        Test($"Parser/{mode}/TimeoutAndEof", () => parser.TimeoutAndEofResolveEscapeAndIncompleteSequencesDeterministically(mode)),
        Test($"Parser/{mode}/IncompleteUtf8", () => parser.IncompleteUtf8DoesNotTimeOutOrSplitAndEofReplacesIt(mode)),
        Test($"Parser/{mode}/MalformedUtf8AndTruncatedPaste", () => parser.MalformedUtf8AndTruncatedPastePreserveRawBytesWithoutSyntheticKeys(mode)),
        Test($"Parser/{mode}/BoundsAndCancellation", () => parser.BufferLimitsFailExplicitlyAndCancellationDiscardsPartialInput(mode)),
        Test($"Parser/{mode}/EmptyPasteAndReplies", () => parser.EmptyPasteRepeatedDelimitersAndProtocolRepliesAreNotKeys(mode)),
        Test($"Parser/{mode}/InterleavedAtEverySplit", () => protocolParser.InterleavedKeyMouseFocusPasteAndRepliesRouteIdenticallyAtEverySplit(mode)),
        Test($"Parser/{mode}/ModifyOtherKeys", () => protocolParser.TraditionalTerminalsKeepLegacyKeysAndOnlyDecodeModifyOtherKeys(mode)),
        Test($"Parser/{mode}/Kitty", () => protocolParser.KittyKeysReportEventKindsModifiersAndText(mode)),
        Test($"Parser/{mode}/LateCprModifierLimit", () => protocolParser.LateRowOneCursorReportsKeepTheLegacyModifierLimit(mode)),
        Test($"Parser/{mode}/Mouse", () => protocolParser.MouseReportsTrackButtonsAndDropUnsupportedOrMalformedReports(mode)),
        Test($"Parser/{mode}/CursorExpectations", () => protocolParser.CursorReportsAreRepliesOnlyWhileExpected(mode)),
    }),
    Test(nameof(parser.PayloadsOwnBytesAndCancellationFlagsAreIndependent), parser.PayloadsOwnBytesAndCancellationFlagsAreIndependent),
    Test("Parser/Native/UnitLimitsAndOwnedDrains", parser.NativeUnitExhaustionFaultsAndBoundedDrainsOwnTheirBytes),
    .. new[] { TerminalInputParserMode.Managed, TerminalInputParserMode.Native }.SelectMany(mode => new (string, Func<Task>)[]
    {
        ($"ParserHost/{mode}/EscapeTimer", () => input.EscapeTimerUsesManualClockAndIgnoresStaleQueuedTimeouts(mode)),
        ($"ParserHost/{mode}/OutputFailsBeforeQueuedInput", () => pointer.OwnerFifoOutputInterruptionPrecedesInput(false, false, mode)),
        ($"ParserHost/{mode}/DeliveredFrameBeforeLaterFailureAndQueuedInput", () => pointer.OwnerFifoOutputInterruptionPrecedesInput(true, false, mode)),
        ($"ParserHost/{mode}/DeliveredFrameBeforeCancelAndQueuedInput", () => pointer.OwnerFifoOutputInterruptionPrecedesInput(true, true, mode)),
    }),
    .. Enum.GetValues<TerminalInputParserMode>().SelectMany(mode => new (string, Func<Task>)[]
    {
        ($"ParserHost/{mode}/Da1SlowAndCombined", () => parserHost.Da1EndsSlowStartupBeforeTheNextSequenceInTheSameRead(mode)),
        ($"ParserHost/{mode}/Da1FreshTyping", () => parserHost.DelayedStartupContinuationsDoNotConsumeFreshTyping(mode)),
        ($"ParserHost/{mode}/Da1BackstopCoDue", () => protocol.StartupCursorReportsAreConsumedUntilAnsweredOrTimedOut(mode)),
        ($"ParserHost/{mode}/Da1BackstopNotYetDue", () => protocol.StartupBackstopDoesNotExpireAJustReceivedPrefix(mode)),
        ($"ParserHost/{mode}/OptionAndKittyUnicode", () => parserHost.LegacyOptionAndKittyUnicodeCompatibilityIsObservable(mode)),
        ($"ParserHost/{mode}/PixelExtendedAndHits", () => parserHost.PixelAndExtendedMouseReportsUsePresentedCellHits(mode)),
        ($"ParserHost/{mode}/SuspendReset", () => parserHost.SuspendAndResumeClearPartialParserUnitsAndStaleTimers(mode)),
        ($"ParserHost/{mode}/StartupEof", () => input.EofFlushesQueuedBytesBeforeStoppingEvenDuringStartup(mode)),
        ($"ParserHost/{mode}/RecoveredReplyEof", () => parserHost.EofDoesNotTypeAReplyRecoveredAfterALoneEscape(mode)),
        ($"ParserHost/{mode}/CancellationResets", () => input.CancellationDiscardsPartialPasteAndCancelsEscapeTimer(mode)),
        ($"ParserHost/{mode}/StopBeforeOverflow", () => input.StopOrCancellationDuringFirstKeyDiscardsRemainingBatchBeforeOverflow(mode)),
        ($"ParserHost/{mode}/ControlBackpressure", () => protocol.LateReplyAndFocusRestoreRetryInOrderOnlyAfterOutputProgress(mode)),
        ($"ParserHost/{mode}/TransportLossInBatch", () => pointer.TransportLossDuringInputAbortsRemainingReports(mode)),
    }),
    ("ParserHost/Shadow/CompareOrderedOnly", parserHost.ShadowComparesOrderedEventsWithoutADuplicateApplicationOrControlLane),
    ("ParserHost/NativeAndShadow/AssociatedTextLimit", parserHost.NativeAssociatedTextLimitFaultsButShadowDoesNotChangeManagedDelivery),
    ("ParserHost/NativeAndShadow/BorrowedSessionRehost", parserHost.BorrowedSessionResetsAFailedShadowBeforeNativeRehosting),
    ("ParserHost/Native/EarlyTimerAndRehost", parserHost.EarlyNativeTimerRearmsWithoutAdvancingBorrowedSessionClock),
    ("ParserHost/Native/EarlyTimerAndEof", parserHost.EarlyNativeTimerDoesNotReplaceRealEof),
    ("ParserHost/Managed/EarlyTimerDeadline", () => parserHost.EarlyManagedTimerPreservesTheOriginalEscapeDeadline(TerminalInputParserMode.Managed)),
    ("ParserHost/Shadow/EarlyTimerDeadline", () => parserHost.EarlyManagedTimerPreservesTheOriginalEscapeDeadline(TerminalInputParserMode.Shadow)),
    ("ParserHost/Shadow/EofStopDiscardsSpeculation", parserHost.ShadowEofStopDoesNotReportSpeculativeSuffix),
    (nameof(protocol.CapabilityRepliesNegotiateKittyKeyboardThroughNativeDetection), protocol.CapabilityRepliesNegotiateKittyKeyboardThroughNativeDetection),
    (nameof(protocol.MouseAndTerminalFocusReachHostListenersAndMouseCanBeDisabled), protocol.MouseAndTerminalFocusReachHostListenersAndMouseCanBeDisabled),
    (nameof(protocol.MouseSettingIsConfigurableBeforeRunAndUiThreadOnlyWhileRunning), protocol.MouseSettingIsConfigurableBeforeRunAndUiThreadOnlyWhileRunning),
    (nameof(protocol.StartupRepliesSplitBySlowDeliveryAreNotTyping), protocol.StartupRepliesSplitBySlowDeliveryAreNotTyping),
    (nameof(protocol.LateRepliesAreAppliedOnceAndInvalidRepliesDoNotDropFollowingInput), protocol.LateRepliesAreAppliedOnceAndInvalidRepliesDoNotDropFollowingInput),
    (nameof(protocol.ReentrantKittyChangeSuppressesSupersededCapabilityNotification), protocol.ReentrantKittyChangeSuppressesSupersededCapabilityNotification),
    (nameof(protocol.ReentrantCapabilityListenerFailureStopsWithOriginalError), protocol.ReentrantCapabilityListenerFailureStopsWithOriginalError),
    (nameof(protocol.SynchronizedOutputUsesNativePolicyAndForwardedEnvironment), protocol.SynchronizedOutputUsesNativePolicyAndForwardedEnvironment),
    (nameof(protocol.BorrowedTerminalRendererIsNotReprobedAndStopReleasesTimers), protocol.BorrowedTerminalRendererIsNotReprobedAndStopReleasesTimers),
    Test(nameof(protocol.MouseEventPayloadValidatesScrollDirectionAndCoordinates), protocol.MouseEventPayloadValidatesScrollDirectionAndCoordinates),
    (nameof(input.RawAndNormalizedInjectionDriveTheSameProductionTree), input.RawAndNormalizedInjectionDriveTheSameProductionTree),
    (nameof(input.ListenerSnapshotsAndIndependentFlagsApplyToKeysReleasesAndPaste), input.ListenerSnapshotsAndIndependentFlagsApplyToKeysReleasesAndPaste),
    (nameof(input.RuntimeEventFailureFaultsRunAfterReaderAndBackendCleanup), input.RuntimeEventFailureFaultsRunAfterReaderAndBackendCleanup),
    (nameof(terminal.SuspensionWaitsForDeliveryAndQuiescesInputAndFrames), terminal.SuspensionWaitsForDeliveryAndQuiescesInputAndFrames),
    (nameof(terminal.StopRevokesUnsentSetupAndDoesNotReleaseAcceptedStreamFlush), terminal.StopRevokesUnsentSetupAndDoesNotReleaseAcceptedStreamFlush),
    (nameof(terminal.OwnerCallbackCanQueueSuspendAndStopWinsWithoutReacquiringInput), terminal.OwnerCallbackCanQueueSuspendAndStopWinsWithoutReacquiringInput),
    (nameof(terminal.ResumeFencesMouseCorrectionAndCancellationDoesNotReleaseTheFence), terminal.ResumeFencesMouseCorrectionAndCancellationDoesNotReleaseTheFence),
    (nameof(terminal.SuspendEndsCaptureAndHoverUntilFreshPointerInput), terminal.SuspendEndsCaptureAndHoverUntilFreshPointerInput),
    (nameof(terminal.RevocationFromFrameCallbackAbandonsAttemptWithoutFaultingRun), terminal.RevocationFromFrameCallbackAbandonsAttemptWithoutFaultingRun),
    (nameof(terminal.RevocationDoesNotSwallowAnApplicationHandlerFailure), terminal.RevocationDoesNotSwallowAnApplicationHandlerFailure),
    (nameof(terminal.CancelledBeforeSetupOwnedTerminalStillRejectsBorrowersWithOwnerParked), terminal.CancelledBeforeSetupOwnedTerminalStillRejectsBorrowersWithOwnerParked),
    Test(nameof(terminal.SessionAdmissionOnlyReleasesTheMatchingRunAndNeverCallerClose), terminal.SessionAdmissionOnlyReleasesTheMatchingRunAndNeverCallerClose),
    (nameof(terminal.ResumeFencesModeChangesMadeByTheResizeCallback), terminal.ResumeFencesModeChangesMadeByTheResizeCallback),
    (nameof(KeyboardDiagnosticWaitsForSubmittedPresentation), KeyboardDiagnosticWaitsForSubmittedPresentation),
    (nameof(pointer.OverlayWinsAndClippedChildrenMiss), pointer.OverlayWinsAndClippedChildrenMiss),
    (nameof(pointer.DragStaysOnTheCaptureOwnerOutsideItsBounds), pointer.DragStaysOnTheCaptureOwnerOutsideItsBounds),
    (nameof(pointer.OtherButtonReleasesDoNotEndLeftCaptureButUnidentifiedReleasesDo), pointer.OtherButtonReleasesDoNotEndLeftCaptureButUnidentifiedReleasesDo),
    (nameof(pointer.RemovingTheCaptureOwnerEndsTheDrag), pointer.RemovingTheCaptureOwnerEndsTheDrag),
    (nameof(pointer.HidingTheCaptureOwnerReleasesHover), pointer.HidingTheCaptureOwnerReleasesHover),
    (nameof(pointer.ScrollHitsTheNodeOrFallsBackToFocus), pointer.ScrollHitsTheNodeOrFallsBackToFocus),
    (nameof(pointer.ResizeRepublishesHitsAndASkippedCommitKeepsThePreviousHits), pointer.ResizeRepublishesHitsAndASkippedCommitKeepsThePreviousHits),
    (nameof(pointer.HostMouseSenderIsTheRenderer), pointer.HostMouseSenderIsTheRenderer),
    (nameof(pointer.AncestorStopAndDefaultAreIndependent), pointer.AncestorStopAndDefaultAreIndependent),
    ("DeliveredHoverAndFocusPrecedeQueuedMouse", () => pointer.DeliveredHoverAndFocusPrecedeQueuedMouseAndResize(false)),
    ("DeliveredHoverAndFocusPrecedeQueuedMouseAndResize", () => pointer.DeliveredHoverAndFocusPrecedeQueuedMouseAndResize(true)),
    ("CancelDuringDueHover", () => pointer.HoverInterruptionDuringDuePublication(false)),
    ("HandlerErrorDuringDueHover", () => pointer.HoverInterruptionDuringDuePublication(true)),
    ("PostEncodeSkipAdvancesLinks", () => pointer.PostEncodeRejectionAdvancesLinksButNotDeliveredHitsOrCapture(false)),
    ("OversizeFailedEncodeAdvancesLinks", () => pointer.PostEncodeRejectionAdvancesLinksButNotDeliveredHitsOrCapture(true)),
    (nameof(pointer.PreventedDragAndSelfHidingDoNotCaptureAndDetachReleasesOnce), pointer.PreventedDragAndSelfHidingDoNotCaptureAndDetachReleasesOnce),
    (nameof(pointer.EncoderLinksCanLeadPresentedHitsAndCopiesOutliveTheLink), pointer.EncoderLinksCanLeadPresentedHitsAndCopiesOutliveTheLink),
    Test(nameof(pointer.HitFiltersDetachedHiddenAndUnmappedTargetsWithoutFallingThrough), pointer.HitFiltersDetachedHiddenAndUnmappedTargetsWithoutFallingThrough),
    (nameof(focus.OnlyTheFocusedControlReceivesKeyAndPasteDefaults), focus.OnlyTheFocusedControlReceivesKeyAndPasteDefaults),
    (nameof(focus.GlobalAndWidgetHandlersCancelDefaultAndPropagationIndependently), focus.GlobalAndWidgetHandlersCancelDefaultAndPropagationIndependently),
    (nameof(focus.FocusChangeDuringDispatchDoesNotDeliverTheSameKeyTwice), focus.FocusChangeDuringDispatchDoesNotDeliverTheSameKeyTwice),
    (nameof(focus.HidingDetachingOrDisposingTheFocusedSubtreeLeavesNoFocus), focus.HidingDetachingOrDisposingTheFocusedSubtreeLeavesNoFocus),
    (nameof(focus.FocusRequestsDuringNotificationsAreQueuedAndRevalidated), focus.FocusRequestsDuringNotificationsAreQueuedAndRevalidated),
    (nameof(focus.ReparentingKeepsFocusAndAncestorFlags), focus.ReparentingKeepsFocusAndAncestorFlags),
    (nameof(focus.HostFocusSubscribersDoNotSeeASupersededGain), focus.HostFocusSubscribersDoNotSeeASupersededGain),
    Test(nameof(focus.RemovingOrDisposingClearsAncestorFocusFlags), focus.RemovingOrDisposingClearsAncestorFocusFlags),
    Test(nameof(focus.DisposingTheNewTargetDuringLostFocusDoesNotStickFocus), focus.DisposingTheNewTargetDuringLostFocusDoesNotStickFocus),
    Test(nameof(focus.BlurInvalidatesEvenWithoutAnAncestorFlagChange), focus.BlurInvalidatesEvenWithoutAnAncestorFlagChange),
    Test(nameof(focus.IneligibleFocusIsANoOpBeforeTheHostStarts), focus.IneligibleFocusIsANoOpBeforeTheHostStarts),
    Test(nameof(focus.AncestorHidingSuspendsDescendantCleanup), focus.AncestorHidingSuspendsDescendantCleanup),
    Test(nameof(focus.NativeEditorPlacesCursorAndPointerAndReleasesFocusOnTreeChanges), focus.NativeEditorPlacesCursorAndPointerAndReleasesFocusOnTreeChanges),
    Test(nameof(focus.QueuedHiddenLossClearsNativeFocusBeforeReentrantPaint), focus.QueuedHiddenLossClearsNativeFocusBeforeReentrantPaint),
    Test("AncestorCleanupCannotRestoreSupersededEditorFocus", () => focus.AncestorCleanupCannotRestoreSupersededEditorFocus(false)),
    Test("ThrowingAncestorCleanupCannotRestoreSupersededEditorFocus", () => focus.AncestorCleanupCannotRestoreSupersededEditorFocus(true)),
    Test("OrdinaryDisposalPreservesLatchedLoss", () => focus.DisposalDuringAncestorCleanupPreservesLatchedLoss(false, false)),
    Test("RecordedDisposalPreservesLatchedLoss", () => focus.DisposalDuringAncestorCleanupPreservesLatchedLoss(true, false)),
    Test("ThrowingOrdinaryDisposalPreservesLatchedLoss", () => focus.DisposalDuringAncestorCleanupPreservesLatchedLoss(false, true)),
    Test("ThrowingRecordedDisposalPreservesLatchedLoss", () => focus.DisposalDuringAncestorCleanupPreservesLatchedLoss(true, true)),
    Test(nameof(focus.TransportFailureDuringLossSuppressesRemainingAndQueuedGainsButAllowsBlur), focus.TransportFailureDuringLossSuppressesRemainingAndQueuedGainsButAllowsBlur),
    Test(nameof(focus.RecordedEditorRetirementClearsCursorBeforeQueuedRefocus), focus.RecordedEditorRetirementClearsCursorBeforeQueuedRefocus),
    Test(nameof(focus.BorrowedContextSurvivesQueuedFocusAndSessionRetirement), focus.BorrowedContextSurvivesQueuedFocusAndSessionRetirement),
    Test(nameof(renderer.CurrentFrameCommitResetAndResize), renderer.CurrentFrameCommitResetAndResize),
    Test(nameof(renderer.DoubleDisposeOwnerInvalidatesLiveAndStaleBorrowers), renderer.DoubleDisposeOwnerInvalidatesLiveAndStaleBorrowers),
    Test(nameof(renderer.CommitReportsFrameStatus), renderer.CommitReportsFrameStatus),
    Test(nameof(renderer.NativeHitsArePresentedWithFrame), renderer.NativeHitsArePresentedWithFrame),
    (nameof(recorded.SlotsUseNativeOrderAndResetStacksPerPhase), recorded.SlotsUseNativeOrderAndResetStacksPerPhase),
    Test(nameof(recorded.OptedInSelfReplacesNativeBodyAndDisablingRestoresIt), recorded.OptedInSelfReplacesNativeBodyAndDisablingRestoresIt),
    (nameof(recorded.RenderRequestsSurviveRecordedPhaseAndFrameReadsAreUnavailable), recorded.RenderRequestsSurviveRecordedPhaseAndFrameReadsAreUnavailable),
    Test(nameof(recorded.DrawRecordsPlaybackAndNativeValidationRecover), recorded.DrawRecordsPlaybackAndNativeValidationRecover),
    (nameof(recorded.RecordedPrimitivesFollowFocusAndOwnTheirPayloads), recorded.RecordedPrimitivesFollowFocusAndOwnTheirPayloads),
    Test(nameof(recorded.RejectedRecordedPixelDrawKeepsPresentedFrameAndCanRecover), recorded.RejectedRecordedPixelDrawKeepsPresentedFrameAndCanRecover),
    Test(nameof(recorded.IndexedAndDefaultColorIntentsRoundTripThroughCaptureAndAnsiEncoder), recorded.IndexedAndDefaultColorIntentsRoundTripThroughCaptureAndAnsiEncoder),
    Test(nameof(recorded.RecordSizesAndRealBoundedOverflow), recorded.RecordSizesAndRealBoundedOverflow),
    Test(nameof(recorded.ManagedDisposalCancelsIfUncaughtAndRootedResourcesDraw), recorded.ManagedDisposalCancelsIfUncaughtAndRootedResourcesDraw),
    Test(nameof(recorded.QueuedRetirementSkipsSubtreeAndEarlierCompositionButPresentsSurvivor), recorded.QueuedRetirementSkipsSubtreeAndEarlierCompositionButPresentsSurvivor),
    Test(nameof(recorded.RetirementAbortDropsIntentsButPlaybackAndNotificationFailuresKeepAcceptedState), recorded.RetirementAbortDropsIntentsButPlaybackAndNotificationFailuresKeepAcceptedState),
    Test(nameof(recorded.BorrowedRendererDisposalRejectsDuringRecordingAndMeasure), recorded.BorrowedRendererDisposalRejectsDuringRecordingAndMeasure),
    Test(nameof(recorded.PostCommitCleanupFailureDoesNotUndoSubmissionOrRetirement), recorded.PostCommitCleanupFailureDoesNotUndoSubmissionOrRetirement),
    (nameof(recorded.RetirementResizePreservesHostedAttemptAndDeliveredSurvivor), recorded.RetirementResizePreservesHostedAttemptAndDeliveredSurvivor),
    (nameof(recorded.HostedRetirementFailureReportsAfterAcceptedPresentation), recorded.HostedRetirementFailureReportsAfterAcceptedPresentation),
    Test(nameof(recorded.RetirementAllowsLowLevelResizeOnceTheDraftIsConsumed), recorded.RetirementAllowsLowLevelResizeOnceTheDraftIsConsumed),
    Test("RetirementFocusLossPrecedesAttachmentRefocus", () => recorded.RetirementFocusLossPrecedesRefocus(false)),
    Test("RetirementFocusLossPrecedesLostFocusRefocus", () => recorded.RetirementFocusLossPrecedesRefocus(true)),
    Test(nameof(recorded.QueuedSurfaceReleaseDoesNotLetEarlierCompositionDraw), recorded.QueuedSurfaceReleaseDoesNotLetEarlierCompositionDraw),
    Test(nameof(recorded.PinnedPlaybackSkipsRawDestroyedMemberAndSource), recorded.PinnedPlaybackSkipsRawDestroyedMemberAndSource),
    (nameof(recorded.BufferedSandboxSurfaceReadsItsOwnCellsAndResizesNatively), recorded.BufferedSandboxSurfaceReadsItsOwnCellsAndResizesNatively),
    Test(nameof(recorded.CustomMeasurementPreflushesSiblingAndRecoversAfterNativeReturns), recorded.CustomMeasurementPreflushesSiblingAndRecoversAfterNativeReturns),
    Test(nameof(MigratedSandboxHeadlessDemos), MigratedSandboxHeadlessDemos),
    (nameof(frames.CaptureReleasedInUpdateUsesLatestExclusionWithoutExtraFrame), frames.CaptureReleasedInUpdateUsesLatestExclusionWithoutExtraFrame),
    ("FailureAfterEndpoint", () => frames.FailureOnlySuppressesUndeliveredFrames(true)),
    ("FailureBeforeEndpoint", () => frames.FailureOnlySuppressesUndeliveredFrames(false)),
    ("CoalesceResizeWhilePaused", () => frames.PendingResizeCoalescesAndAppliesWhilePausedOrIsDiscardedOnStop(false)),
    ("DiscardResizeOnStop", () => frames.PendingResizeCoalescesAndAppliesWhilePausedOrIsDiscardedOnStop(true)),
    (nameof(frames.ResizeWaitsForHostedPresentationPublication), frames.ResizeWaitsForHostedPresentationPublication),
    (nameof(frames.ResizeBehindAnExternalFrameAppliesBeforeTheFirstHostedAttempt), frames.ResizeBehindAnExternalFrameAppliesBeforeTheFirstHostedAttempt),
    ("ResizeDuringNativeUpdate", () => frames.ResizeDuringNativeUpdateWaitsForPreparation(false, false)),
    ("ResizeDuringNativeUpdateThenPause", () => frames.ResizeDuringNativeUpdateWaitsForPreparation(true, false)),
    ("ResizeDuringNativeUpdateThenStop", () => frames.ResizeDuringNativeUpdateWaitsForPreparation(false, true)),
    (nameof(frames.RetainedDraftRejectsStartupAndCannotCommitThroughHostReservation), frames.RetainedDraftRejectsStartupAndCannotCommitThroughHostReservation),
    (nameof(frames.HostScopedDemandAndCallbacksBelongOnlyToTheirRun), frames.HostScopedDemandAndCallbacksBelongOnlyToTheirRun),
    ("DisposeTerminalDeadlines", () => frames.TerminalShutdownDrivesExactNativeDeadlines(false)),
    ("EofTerminalDeadlines", () => frames.TerminalShutdownDrivesExactNativeDeadlines(true)),
    (nameof(frames.TerminalWriterTimeoutCancelsBeforeReleasingInputAndNeverReplaysRestoration), frames.TerminalWriterTimeoutCancelsBeforeReleasingInputAndNeverReplaysRestoration),
    (nameof(frames.TerminalStreamTimeoutKeepsInputUntilAcceptedWriteSettles), frames.TerminalStreamTimeoutKeepsInputUntilAcceptedWriteSettles),
    Test("GeometryDetachedSibling", () => lifecycle.GeometryBatchDoesNotPublishSupersededPlacement(false)),
    Test("GeometryReparentedSibling", () => lifecycle.GeometryBatchDoesNotPublishSupersededPlacement(true)),
    Test("GeometryDelegatesLayoutDetach", () => lifecycle.GeometryDelegatesStopAfterPlacementChanges(false, false)),
    Test("GeometryDelegatesLayoutReparent", () => lifecycle.GeometryDelegatesStopAfterPlacementChanges(false, true)),
    Test("GeometryDelegatesResizeDetach", () => lifecycle.GeometryDelegatesStopAfterPlacementChanges(true, false)),
    Test("GeometryDelegatesResizeReparent", () => lifecycle.GeometryDelegatesStopAfterPlacementChanges(true, true)),
    Test(nameof(lifecycle.CaptureReleasedAtDoneDirtiesPaintForHitRepair), lifecycle.CaptureReleasedAtDoneDirtiesPaintForHitRepair),
    Test(nameof(lifecycle.WholeFrameRecordInstalledInPreparationPlaysAndIsBounded), lifecycle.WholeFrameRecordInstalledInPreparationPlaysAndIsBounded),
    Test(nameof(lifecycle.FeedbackPreflushFailureKeepsAcceptedPrefixAndCancelsOutstandingTicket), lifecycle.FeedbackPreflushFailureKeepsAcceptedPrefixAndCancelsOutstandingTicket),
    (nameof(frames.MutationsCoalesceAtTargetRateAndStaticSceneHasNoTimer), frames.MutationsCoalesceAtTargetRateAndStaticSceneHasNoTimer),
    (nameof(frames.CallbacksMutateBeforeLayoutAndRemovalReturnsToIdle), frames.CallbacksMutateBeforeLayoutAndRemovalReturnsToIdle),
    (nameof(frames.PauseRetainsDirtyStateAndResumeExcludesPausedTime), frames.PauseRetainsDirtyStateAndResumeExcludesPausedTime),
    ("PauseResumeInsidePreparation", () => frames.PauseResumeInsideActiveFrameResetsNextCallbackElapsedTime(false)),
    ("PauseResumeAtPresentation", () => frames.PauseResumeInsideActiveFrameResetsNextCallbackElapsedTime(true)),
    (nameof(frames.StartKeepsFramesLiveAndStopEndsRunWithoutDisposingTree), frames.StartKeepsFramesLiveAndStopEndsRunWithoutDisposingTree),
    (nameof(frames.NodeLeasesSuspendForHiddenDetachedAncestorsAndReleaseOnDisposal), frames.NodeLeasesSuspendForHiddenDetachedAncestorsAndReleaseOnDisposal),
    (nameof(frames.CallbackRemovalAndNodeDisposalDuringCallbacksSkipLaterDelivery), frames.CallbackRemovalAndNodeDisposalDuringCallbacksSkipLaterDelivery),
    (nameof(frames.SkippedCommitRetainsDirtyStateAndRetriesOnDeliveryAtTargetRate), frames.SkippedCommitRetainsDirtyStateAndRetriesOnDeliveryAtTargetRate),
    (nameof(frames.InvalidationDuringPreparationAndAfterPresentationSurvivesToNextFrame), frames.InvalidationDuringPreparationAndAfterPresentationSurvivesToNextFrame),
    (nameof(frames.OneShotAndLiveTransitionsDoNotLoseDirtyWorkOrDuplicateQueuedTicks), frames.OneShotAndLiveTransitionsDoNotLoseDirtyWorkOrDuplicateQueuedTicks),
    (nameof(frames.NativePreparationAndPostedMutationsShareTheResourceOwner), frames.NativePreparationAndPostedMutationsShareTheResourceOwner),
    (nameof(frames.CallbackFailureStopsHostAndReleasesTimersAndHostLeases), frames.CallbackFailureStopsHostAndReleasesTimersAndHostLeases),
    (nameof(frames.SkippedInitialCommitAndInvalidationDuringAttemptObservationScheduleRetries), frames.SkippedInitialCommitAndInvalidationDuringAttemptObservationScheduleRetries),
    (nameof(frames.PauseCancelsAlreadyQueuedTickWithoutLosingDirtyState), frames.PauseCancelsAlreadyQueuedTickWithoutLosingDirtyState),
    (nameof(frames.HostLeasesEndWithRunWhileBorrowedNodeLeasesSurviveForNextHost), frames.HostLeasesEndWithRunWhileBorrowedNodeLeasesSurviveForNextHost),
    (nameof(frames.SameBorderedTreePresentsHelloThenReadyAndUnchangedFrameEmitsNoBytes), frames.SameBorderedTreePresentsHelloThenReadyAndUnchangedFrameEmitsNoBytes),
    (nameof(frames.PendingPresentationKeepsDirtyWorkAndDoesNotWaitForLaterOutput), frames.PendingPresentationKeepsDirtyWorkAndDoesNotWaitForLaterOutput),
    ("PauseNativeUpdate", () => frames.PauseOrStopDuringNativeUpdateCancelsAndRetainsMutation(false)),
    ("StopNativeUpdate", () => frames.PauseOrStopDuringNativeUpdateCancelsAndRetainsMutation(true)),
    (nameof(frames.FailedCommitIsObservedButNotPresentedOrRetried), frames.FailedCommitIsObservedButNotPresentedOrRetried),
    (nameof(frames.NativeRequestLimitStopsAndReleasesHostForRecovery), frames.NativeRequestLimitStopsAndReleasesHostForRecovery),
    (nameof(frames.StreamFlushIsOffOwnerAndPresentationIsOnOwner), frames.StreamFlushIsOffOwnerAndPresentationIsOnOwner),
    (nameof(frames.StopDiscardsQueuedInvocationsWithoutRecursivelyPumpingTheOwner), frames.StopDiscardsQueuedInvocationsWithoutRecursivelyPumpingTheOwner),
    Test(nameof(lifecycle.AttachmentVisibilityAndDisposalFollowTheTreeMutation), lifecycle.AttachmentVisibilityAndDisposalFollowTheTreeMutation),
    Test(nameof(lifecycle.NativePreparationPublishesGeometryAndUpdatesOncePerAttempt), lifecycle.NativePreparationPublishesGeometryAndUpdatesOncePerAttempt),
    Test(nameof(lifecycle.GeometryFollowUpIsBoundedAndViewportAgreesBeforePaint), lifecycle.GeometryFollowUpIsBoundedAndViewportAgreesBeforePaint),
    Test(nameof(lifecycle.RegistrationsCleanUpOnceAcrossHideDetachAndDispose), lifecycle.RegistrationsCleanUpOnceAcrossHideDetachAndDispose),
    Test(nameof(lifecycle.HiddenAncestorsAndReattachmentKeepVisibilityAndCleanupHonest), lifecycle.HiddenAncestorsAndReattachmentKeepVisibilityAndCleanupHonest),
    Test(nameof(lifecycle.OwnerJoinDuringGeometryRejectsAndNativeBoxPaddingRefreshesTheViewport), lifecycle.OwnerJoinDuringGeometryRejectsAndNativeBoxPaddingRefreshesTheViewport),
    Test(nameof(lifecycle.NativeLayoutLoopFailsWithLimitAndRecoversWithoutReplacingTheTree), lifecycle.NativeLayoutLoopFailsWithLimitAndRecoversWithoutReplacingTheTree),
    Test(nameof(lifecycle.FeedbackStepPreflushesSiblingBeforeRepeatedNativeMeasurement), lifecycle.FeedbackStepPreflushesSiblingBeforeRepeatedNativeMeasurement),
];
bool report = args.Contains("--report");
string? selector = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
int passed = 0;
List<Exception> errors = [];
foreach (var test in cases)
{
    if (selector is not null && !test.Name.Contains(selector, StringComparison.OrdinalIgnoreCase)) continue;
    try
    {
        await test.Run();
        passed++;
        if (report) Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception error) { errors.Add(new InvalidOperationException(test.Name, error)); }
}
if (errors.Count != 0) throw new AggregateException(errors);
if (passed == 0) throw new InvalidOperationException("No cases selected.");
if (report) Console.WriteLine($"{passed} real native frame cases passed.");
Console.WriteLine("OK");

static (string, Func<Task>) Test(string name, Action action) => (name, () => { action(); return Task.CompletedTask; });

static void ScrollDemo(IDemo demo, string body, string heading)
{
    using DemoHost host = DemoHost.CreateHeadless(90, 24, 2);
    demo.Run(host);
    var cells = host.Capture();
    string screen = string.Join('\n', Enumerable.Range(0, cells.Height).Select(y => cells.GetText(0, y, cells.Width)));
    StringAssert.Contains(screen, body);
    StringAssert.Contains(screen, heading);
}

static async Task KeyboardDiagnosticWaitsForSubmittedPresentation()
{
    TimeSpan timeout = TimeSpan.FromSeconds(10);
    var clock = new ManualTimeProvider();
    bool writable = false;
    TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    using RenderContext scene = new(new NativeSession(40, 3, SessionOutput.ToWriter(bytes =>
    {
        if (!writable) { blocked.TrySetResult(); return 0; }
        return bytes.Length;
    }), timeProvider: clock));
    using Renderer renderer = new(scene.Session);
    await using CliRenderer host = new(renderer, scene, new() { TimeProvider = clock });
    TaskCompletionSource stale = new(TaskCreationOptions.RunContinuationsAsynchronously);
    host.FrameRendered += (_, frame) =>
    {
        if (frame.FrameId != 1) return;
        Assert.IsFalse(host.CaptureFrame().ToPlainText().Contains("paste", StringComparison.Ordinal));
        stale.TrySetResult();
    };
    Task<int> diagnostic = KeyboardScreenCheck.RunAsync(host);
    await blocked.Task.WaitAsync(timeout);
    await host.InvokeAsync(() =>
    {
        host.InjectInput("A界\x1b[1;2B\x1b[200~paste😀\x1b[201~\r"u8.ToArray());
        writable = true;
        scene.Session.NotifyWritable();
    }).WaitAsync(timeout);
    await stale.Task.WaitAsync(timeout);
    // The first delivery cannot verify the submission. Advancing the pacing clock
    // releases the actual submitted frame; the real diagnostic must then succeed.
    await host.InvokeAsync(() => clock.Advance(TimeSpan.FromMilliseconds(100))).WaitAsync(timeout);
    Assert.AreEqual(0, await diagnostic.WaitAsync(timeout));
}

static void MigratedSandboxHeadlessDemos()
{
    using DemoHost host = DemoHost.CreateHeadless(60, 16, 2);
    new DragDemo().Run(host);
    StringAssert.Contains(host.Capture().GetText(0, 0, 60), "Pointer drag");
    StringAssert.Contains(host.Capture().GetText(4, 3, 16), "drag");
    new RenderablesDemo().Run(host);
    StringAssert.Contains(host.Capture().ToPlainText(), "Property update #2");
    Assert.AreEqual(60, host.Capture().Width);
    Assert.AreEqual(16, host.Capture().Height);
}
