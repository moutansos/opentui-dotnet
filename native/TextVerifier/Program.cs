using Bbt.OpenTui.Tests.Text;

bool report = args.Contains("--report");
TextTests text = new();
StyledTextTests styled = new();
EditEventTests events = new();
TextContextTests context = new();
TextRetirementTests retirement = new();
DocumentStylingTests documentStyling = new();
ExtmarksTests extmarks = new();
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
    styled.EmptyReplacementsClearHighlightsAndKeepTheViewUsable,
    events.CallbacksArePostNativeOrderedAndReentrantAfterCompaction,
    events.DestroyingViewInAnEditHandlerDoesNotStrandSiblingViewsOrDeliverStaleSelectionEvents,
    events.DisposalDuringDeliverySuppressesQueuedEventsAndDoesNotRouteToReusedSlot,
    events.OffOwnerReleaseDuringDeliveryDoesNotStartAnotherSubscriber,
    events.SubscriberErrorsAreReportedAfterAcceptanceAndDoNotPoisonLaterEdits,
    events.AcceptedEditAndReentrySettleBeforeConcurrentContextClose,
    events.ObserverIdentityMismatchCannotUnwindNativeOrPoisonTheNextCapture,
    events.AbandonedSubscribedDocumentViewAndOwnerAreCollectible,
    context.FileAndEditReplacementKeepNativeNewlinesCoordinatesAndHistory,
    context.PlainReplacementClearsNativeHighlightQueriesAndPaintImmediately,
    context.LoadFileClearsHighlightsOnlyAfterAcceptedReplacement,
    context.ClearEmptiesTextAndHighlightsButKeepsTheViewAndSyntaxTableUsable,
    context.EditReplacementsRetainNativeNamedHighlightsOnSurvivingRows,
    context.LocalSelectionOccupancyAndAlignmentUseNativeViewGeometry,
    context.PlaceholderUsesNativeRowsColorsAndVisibility,
    context.BothViewKindsBindOnceAndNativeDocumentDestructionUnbindsAndRetiresOnlyDependents,
    context.SharedStyleUpdateLineRangeQueriesAndDisposalUseNativePaint,
    context.LiveViewKeepsDocumentAndStyleDuringCompaction,
    retirement.RetainedWrappersDropSubscribersAfterIndividualAndDependentRetirement,
    retirement.SharedSyntaxTableStaysLiveUntilLastBorrowerRetiresEvenIfWrappersRemain,
    retirement.SyntaxDefinitionsAreReleasedWhenARetainedTableRetires,
    retirement.BusyCloseRetainsLiveStateButSuccessfulContextRetirementClearsIt,
    retirement.ColorMethodsSupportOriginalMethodGroupsAndNullableReset,
    documentStyling.ThemeUsesExactThenRootScopeAndMergesOverridesInOrder,
    documentStyling.BareUrlsMatchPinnedPunctuationAndPreserveChunkStylingAndExplicitLinks,
    extmarks.TypedRangesAreSharedAndUseDeterministicHalfOpenBoundaries,
    extmarks.UnicodeLengthsAndNoOpEditsKeepNativeHistoryInStep,
    extmarks.SelectionReplacementUsesTwoNativeCheckpointsBeforeAnyObserverRuns,
    extmarks.ClearFollowsNativeHistoryAndLateParticipationDoesNotGuessRanges,
    () => extmarks.VirtualLeftAndVisualUpUseThePrecedingNativeCaretStop("界"),
    () => extmarks.VirtualLeftAndVisualUpUseThePrecedingNativeCaretStop("\t"),
    extmarks.VisualDownChecksProgressAfterWalkingOverlappingRanges,
    .. new[] { "forward", "backward", "range", "selection", "replacement" }.Select<string, Action>(command =>
        () => extmarks.DeletingANewlineRetiresItsMarkWhenAJoinOffsetsTheLostWidth(command)),
    extmarks.SelectedReplacementSavesTheSameWidthDeletedStateBeforeTheInsertionStep,
    () => extmarks.ForwardDeleteUndoRestoresTheNativePreferredColumnWithOrWithoutMarks("x", 6, "abcdefgh\nx12345678"),
    () => extmarks.ForwardDeleteUndoRestoresTheNativePreferredColumnWithOrWithoutMarks("x界y", 2, "abcdefgh\nxy\n12345678"),
    () => extmarks.ReadOnlyCharacterBoundsMatchNativeMovesWithoutDisturbingTheEditor(WidthMethod.Unicode, "\u200B界Z", 0, 2),
    () => extmarks.ReadOnlyCharacterBoundsMatchNativeMovesWithoutDisturbingTheEditor(WidthMethod.Unicode, "\tZ", 0, 8),
    () => extmarks.ReadOnlyCharacterBoundsMatchNativeMovesWithoutDisturbingTheEditor(WidthMethod.Unicode, "\u0085Z", 0, 4),
    () => extmarks.ReadOnlyCharacterBoundsMatchNativeMovesWithoutDisturbingTheEditor(WidthMethod.UnicodeWide, "☺\uFE0FZ", 0, 2),
    () => extmarks.ReadOnlyCharacterBoundsMatchNativeMovesWithoutDisturbingTheEditor(WidthMethod.NoZwj, "👩‍💻Z", 0, 2),
    () => extmarks.ReadOnlyCharacterBoundsMatchNativeMovesWithoutDisturbingTheEditor(WidthMethod.WcWidth, "👩‍💻Z", 0, 2),
    () => extmarks.ReadOnlyCharacterBoundsMatchNativeMovesWithoutDisturbingTheEditor(WidthMethod.WcWidth, "👩‍💻Z", 2, 4),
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
