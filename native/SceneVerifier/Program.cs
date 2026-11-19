using Bbt.OpenTui.Tests.Rendering;
using Bbt.OpenTui.Tests.Interop;

var tests = new RenderableTests();
var mutation = new SceneLayoutMutationTests();
if (args.Contains("--legacy-text-padding"))
{
    tests.TextPaddingStylesAndResizingUpdateViewport(); // Preserved old oracle; known incompatible on pinned native.
    return;
}
(string Name, Action Run)[] cases =
[
    (nameof(tests.TreeMutationsPreserveIdentityOrderAndOwnership), tests.TreeMutationsPreserveIdentityOrderAndOwnership),
    (nameof(tests.InvalidInsertionsAreAtomicAndMeasuredTextIsALeaf), tests.InvalidInsertionsAreAtomicAndMeasuredTextIsALeaf),
    (nameof(tests.ContextDisposesDetachedNodesAndNativeTextResources), tests.ContextDisposesDetachedNodesAndNativeTextResources),
    (nameof(tests.PercentFlexAbsolutePositionAndRendererResizeUseYoga), tests.PercentFlexAbsolutePositionAndRendererResizeUseYoga),
    (nameof(tests.FlexWrappingGapsPaddingMarginsAndLimits), tests.FlexWrappingGapsPaddingMarginsAndLimits),
    (nameof(tests.FlexBasisGrowthShrinkAndAlignment), tests.FlexBasisGrowthShrinkAndAlignment),
    (nameof(tests.ZIndexChangesPaintButNeverLayoutOrder), tests.ZIndexChangesPaintButNeverLayoutOrder),
    (nameof(tests.VisibilityRemovesSubtreeFromLayoutAndMutationsInvalidate), tests.VisibilityRemovesSubtreeFromLayoutAndMutationsInvalidate),
    (nameof(tests.NestedClippingOpacityAndSignedCoordinatesRestoreDrawingState), tests.NestedClippingOpacityAndSignedCoordinatesRestoreDrawingState),
    (nameof(tests.PlainTextMeasuresWrapsUpdatesAndPreservesNativeGraphemes), tests.PlainTextMeasuresWrapsUpdatesAndPreservesNativeGraphemes),
    (nameof(tests.NativeTextUsesBorderBoxViewportAndBoxPaddingProvidesContentInset), tests.NativeTextUsesBorderBoxViewportAndBoxPaddingProvidesContentInset),
    ("ZeroWidthText/explicit", () => tests.ZeroWidthTextUsesNativeIntrinsicHeight(true)),
    ("ZeroWidthText/auto", () => tests.ZeroWidthTextUsesNativeIntrinsicHeight(false)),
    (nameof(tests.BordersReserveLayoutSpaceAndNativeTitlesRespectAlignment), tests.BordersReserveLayoutSpaceAndNativeTitlesRespectAlignment),
    (nameof(tests.ValueEqualityCannotChangeTreeIdentityOrContextOwnership), tests.ValueEqualityCannotChangeTreeIdentityOrContextOwnership),
    (nameof(tests.WideAndGraphemeClustersWrapAtCellBoundaries), tests.WideAndGraphemeClustersWrapAtCellBoundaries),
    (nameof(tests.PaintingPreservesExistingCallerClipAndOpacity), tests.PaintingPreservesExistingCallerClipAndOpacity),
    (nameof(mutation.BoundedFlushRetainsAcceptedPrefixDiscardsOneRejectedPropertyAndAppliesSuffix), mutation.BoundedFlushRetainsAcceptedPrefixDiscardsOneRejectedPropertyAndAppliesSuffix),
    (nameof(mutation.CompleteReplacementIsValidatedAndResetsAutoAndEdges), mutation.CompleteReplacementIsValidatedAndResetsAutoAndEdges),
    (nameof(mutation.NativeAttachmentOrderDiffersFromSameParentYogaReorderAndDetachRefreshesIt), mutation.NativeAttachmentOrderDiffersFromSameParentYogaReorderAndDetachRefreshesIt),
    (nameof(mutation.NativeModesStaticPositionPhysicalOverridesShorthandsAndCompletedBounds), mutation.NativeModesStaticPositionPhysicalOverridesShorthandsAndCompletedBounds),
    (nameof(mutation.DetachedLifetimeAndAttachmentFocusEventsStayOnOwner), mutation.DetachedLifetimeAndAttachmentFocusEventsStayOnOwner),
    (nameof(mutation.NativeRejectedMovePreservesLogicalTreeAndLaterMovesSucceed), mutation.NativeRejectedMovePreservesLogicalTreeAndLaterMovesSucceed),
    (nameof(mutation.DisposalStillReleasesNativeNodesAfterAttachmentObserverThrows), mutation.DisposalStillReleasesNativeNodesAfterAttachmentObserverThrows),
    (nameof(mutation.FrameAndMeasurePreflushEverySceneThenCallbacksOnlyReadAndRecover), mutation.FrameAndMeasurePreflushEverySceneThenCallbacksOnlyReadAndRecover),
];
bool report = args.Contains("--report");
string? selector = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
int passed = 0;
List<Exception> failures = [];
foreach (var test in cases)
{
    if (selector is not null && !test.Name.Contains(selector, StringComparison.OrdinalIgnoreCase)) continue;
    try { test.Run(); passed++; if (report) Console.WriteLine($"PASS {test.Name}"); }
    catch (Exception failure) { failures.Add(new InvalidOperationException(test.Name, failure)); }
}
if (failures.Count > 0) throw new AggregateException(failures);
if (passed == 0) throw new InvalidOperationException("No cases selected.");
if (report) Console.WriteLine($"{passed} real native scene cases passed.");
Console.WriteLine("OK");
