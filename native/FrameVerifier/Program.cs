using Bbt.OpenTui.Tests.Integration;
using Bbt.OpenTui.Tests.Rendering;

var frames = new FrameSchedulingTests();
var lifecycle = new LifecycleTests();
(string Name, Func<Task> Run)[] cases =
[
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
    Test(nameof(lifecycle.WholeFrameRecordIsExplicitlyRejectedAndCancelled), lifecycle.WholeFrameRecordIsExplicitlyRejectedAndCancelled),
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
