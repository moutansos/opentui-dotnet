using Bbt.OpenTui.Tests.Text;

bool report = args.Contains("--report");
TextTests text = new();
StyledTextTests styled = new();
EditEventTests events = new();
TextContextTests context = new();
Action[] tests =
[
    text.CopiedTextBytesSurviveCompactingCollections,
    text.StyledWrappedTextSelectionAndViewport,
    text.CursorMovementStepsOverGraphemesNotColumns,
    text.DisposedEditorRejectsTextAndStyleAccess,
    text.EditsUndoRedoAndNativeEditorRendering,
    text.LogicalAndVisualPositionsMapWideAndWrappedText,
    text.NativeTextRangeAndHistoryWrappersUseDisplayColumnsAndWholeGraphemes,
    text.NativeEditBufferReplacementSurvivesCollectionsAndHundredsOfUpdates,
    styled.RegistryFlatteningAndReplacementPreserveLiveViewEllipses,
    styled.StyledChunksCopyUnicodeColorsAttributesAndLinksAndReplaceWithoutRegistryExhaustion,
    styled.SharedHighlightsHaveTableOwnershipAndNativeColumnConventions,
    styled.NativeTruncationTabsAndCopiedLineInformation,
    styled.StringByteAndGraphemeBoundariesNeverPretendToBeDisplayColumns,
    styled.ZeroWidthBoundariesCollapseWithoutRejectingDocumentEndsOrSplittingVisibleClusters,
    styled.RepeatedLargePlainReplacementReclaimsNativeRopeMemoryWithALiveView,
    styled.RepeatedEmptyReplacementDoesNotAllocateNativeRopesAndStillClearsHighlights,
    events.CallbacksArePostNativeOrderedAndReentrantAfterCompaction,
    events.DestroyingViewInAnEditHandlerDoesNotStrandSiblingViewsOrDeliverStaleSelectionEvents,
    events.DisposalDuringDeliverySuppressesQueuedEventsAndDoesNotRouteToReusedSlot,
    events.OffOwnerReleaseDuringDeliveryDoesNotStartAnotherSubscriber,
    events.SubscriberErrorsAreReportedAfterAcceptanceAndDoNotPoisonLaterEdits,
    events.AcceptedEditAndReentrySettleBeforeConcurrentContextClose,
    events.ObserverIdentityMismatchCannotUnwindNativeOrPoisonTheNextCapture,
    events.AbandonedSubscribedDocumentViewAndOwnerAreCollectible,
    context.FileAndEditReplacementKeepNativeNewlinesCoordinatesAndHistory,
    context.LocalSelectionOccupancyAndAlignmentUseNativeViewGeometry,
    context.PlaceholderUsesNativeRowsColorsAndVisibility,
    context.BothViewKindsBindOnceAndNativeDocumentDestructionUnbindsAndRetiresOnlyDependents,
    context.SharedStyleUpdateLineRangeQueriesAndDisposalUseNativePaint,
    context.LiveViewKeepsDocumentAndStyleDuringCompaction,
];
int failures = 0;
foreach (Action test in tests)
{
    try { test(); if (report) Console.WriteLine($"PASS {test.Method.Name}"); }
    catch (Exception error) { failures++; Console.Error.WriteLine($"FAIL {test.Method.Name}: {error}"); }
}
if (failures != 0) return 1;
Console.WriteLine(report ? $"{tests.Length} native Context text cases passed." : "OK");
return 0;
