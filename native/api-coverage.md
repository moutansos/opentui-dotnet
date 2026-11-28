# Native export inventory — OpenTUI 0.8.4

Exact commit `d4a2af24ba50636da5f222367f91746a1bf89644`; generated from the hashed ELF, matching header and source.

This is the binary/signature inventory. See [managed parity](../Bbt.OpenTui/Renderables/README.md#upstream-parity) for supported behavior and [generated ABI](GENERATED-ABI.md) for declaration coverage. A declared native function or surviving legacy name does not establish a supported managed operation.

Checked functions are exported through header-driven `@export` in context-abi.zig, not necessarily `export fn`. Return types are recorded individually: clipboard domain codes and ABI-version queries are not ot_status. Standalone Yoga uses a separate reviewed bridge; neither YG nor yoga/otYoga exports are covered by Context ABI v2. Span feeds remain inventoried even though their wrapper is excluded by ADR004. Transitive linker symbols are not OpenTUI operations.

| Export | Classification | Return / declaration provenance |
| --- | --- | --- |
| `YGAlignToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGBoxSizingToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigFree` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigGetContext` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigGetDefault` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigGetErrata` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigGetPointScaleFactor` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigGetUseWebDefaults` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigIsExperimentalFeatureEnabled` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigNew` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigSetCloneNodeFunc` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigSetContext` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigSetErrata` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigSetExperimentalFeatureEnabled` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigSetLogger` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigSetPointScaleFactor` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGConfigSetUseWebDefaults` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGDimensionToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGDirectionToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGDisplayToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGEdgeToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGErrataToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGExperimentalFeatureToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGFlexDirectionToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGFloatIsUndefined` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGGutterToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGJustifyToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGLogLevelToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGMeasureModeToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeCalculateLayout` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeCanUseCachedMeasurement` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeClone` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeCopyStyle` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeFinalize` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeFree` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeFreeRecursive` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetAlwaysFormsContainingBlock` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetChild` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetChildCount` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetConfig` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetContext` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetDirtiedFunc` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetHasNewLayout` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetNodeType` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetOwner` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeGetParent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeHasBaselineFunc` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeHasMeasureFunc` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeInsertChild` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeIsDirty` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeIsReferenceBaseline` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetBorder` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetBottom` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetDirection` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetHadOverflow` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetHeight` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetLeft` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetMargin` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetPadding` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetRight` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetTop` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeLayoutGetWidth` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeMarkDirty` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeNew` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeNewWithConfig` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeRemoveAllChildren` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeRemoveChild` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeReset` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetAlwaysFormsContainingBlock` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetBaselineFunc` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetChildren` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetConfig` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetContext` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetDirtiedFunc` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetHasNewLayout` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetIsReferenceBaseline` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetMeasureFunc` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSetNodeType` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetAlignContent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetAlignItems` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetAlignSelf` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetAspectRatio` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetBorder` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetBoxSizing` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetDirection` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetDisplay` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetFlex` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetFlexBasis` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetFlexDirection` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetFlexGrow` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetFlexShrink` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetFlexWrap` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetGap` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetHeight` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetJustifyContent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetMargin` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetMaxHeight` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetMaxWidth` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetMinHeight` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetMinWidth` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetOverflow` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetPadding` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetPosition` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetPositionType` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleGetWidth` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetAlignContent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetAlignItems` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetAlignSelf` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetAspectRatio` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetBorder` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetBoxSizing` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetDirection` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetDisplay` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetFlex` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetFlexBasis` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetFlexBasisAuto` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetFlexBasisPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetFlexDirection` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetFlexGrow` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetFlexShrink` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetFlexWrap` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetGap` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetGapPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetHeight` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetHeightAuto` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetHeightPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetJustifyContent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMargin` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMarginAuto` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMarginPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMaxHeight` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMaxHeightPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMaxWidth` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMaxWidthPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMinHeight` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMinHeightPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMinWidth` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetMinWidthPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetOverflow` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetPadding` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetPaddingPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetPosition` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetPositionAuto` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetPositionPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetPositionType` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetWidth` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetWidthAuto` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeStyleSetWidthPercent` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeSwapChild` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGNodeTypeToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGOverflowToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGPositionTypeToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGRoundValueToPixelGrid` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGUnitToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGValueAuto` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGValueUndefined` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGValueZero` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `YGWrapToString` | upstream Yoga C API | outside opentui.h; separate signature/ownership audit required |
| `_ZN8facebook4yoga11assertFatalEbPKc` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga14StyleValuePool10storeValueERNS0_16StyleValueHandleEfNS2_4TypeE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga15calculateLayoutEPNS0_4NodeEffNS0_9DirectionE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga16SmallValueBufferILm4EE8OverflowC2ERKS3_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga16SmallValueBufferILm4EEaSERKS2_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga16fatalWithMessageEPKc` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga16getDefaultLoggerEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga16isBaselineLayoutEPKNS0_4NodeE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga17calculateBaselineEPKNS0_4NodeE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga17calculateFlexLineEPNS0_4NodeENS0_9DirectionEffffRNS0_18LayoutableChildrenIS1_E8IteratorEm` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga18LayoutableChildrenINS0_4NodeEE8Iterator17skipContentsNodesEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga18LayoutableChildrenINS0_4NodeEE8Iterator4nextEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga18LayoutableChildrenINS0_4NodeEE8IteratorppEi` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga19assertFatalWithNodeEPKNS0_4NodeEbPKc` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga19layoutAbsoluteChildEPKNS0_4NodeES3_PS1_ffNS0_10SizingModeENS0_9DirectionERNS0_10LayoutDataEjj` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga21assertFatalWithConfigEPKNS0_6ConfigEbPKc` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga21roundValueToPixelGridEddbb` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga23calculateLayoutInternalEPNS0_4NodeEffNS0_9DirectionENS0_10SizingModeES4_ffbNS0_16LayoutPassReasonERNS0_10LayoutDataEjj` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga23canUseCachedMeasurementENS0_10SizingModeEfS1_fS1_fS1_fffffPKNS0_6ConfigE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga23gCurrentGenerationCountE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga24LayoutPassReasonToStringENS0_16LayoutPassReasonE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga24boundAxisWithinMinAndMaxEPKNS0_4NodeENS0_9DirectionENS0_13FlexDirectionENS0_13FloatOptionalEff` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga25layoutAbsoluteDescendantsEPNS0_4NodeES2_NS0_10SizingModeENS0_9DirectionERNS0_10LayoutDataEjjffff` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga29configUpdateInvalidatesLayoutERKNS0_6ConfigES3_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga29roundLayoutResultsToPixelGridEPNS0_4NodeEdd` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga35canUseMeasurementForLargerHeightCapENS0_10SizingModeEfS1_fRKNS0_17CachedMeasurementEf` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga3logENS0_8LogLevelEPKcz` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga3logEPKNS0_4NodeENS0_8LogLevelEPKcz` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga3logEPKNS0_6ConfigENS0_8LogLevelEPKcz` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node11insertChildEPS1_m` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node11removeChildEPS1_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node11removeChildEm` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node11setPositionENS0_9DirectionEff` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node12replaceChildEPS1_S2_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node12replaceChildEPS1_m` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node13clearChildrenEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node14isNodeFlexibleEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node14setMeasureFuncEPF6YGSizePK6YGNodef13YGMeasureModefS6_E` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node15setLayoutBorderEfNS0_12PhysicalEdgeE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node15setLayoutMarginEfNS0_12PhysicalEdgeE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node16resolveDirectionENS0_9DirectionE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node16setLayoutPaddingEfNS0_12PhysicalEdgeE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node17processDimensionsEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node17setLayoutPositionEfNS0_12PhysicalEdgeE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node18setLayoutDimensionEfNS0_9DimensionE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node18setLayoutDirectionENS0_9DirectionE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node19dimensionWithMarginENS0_13FlexDirectionEf` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node20setLayoutHadOverflowEb` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node21cloneChildrenIfNeededEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node21markDirtyAndPropagateEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node24isLayoutDimensionDefinedENS0_13FlexDirectionE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node26setLayoutComputedFlexBasisENS0_13FloatOptionalE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node26setLayoutMeasuredDimensionEfNS0_9DimensionE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node27setLayoutLastOwnerDirectionENS0_9DirectionE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node36setLayoutComputedFlexBasisGenerationEj` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node5resetEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node7measureEfNS0_11MeasureModeEfS2_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node8setDirtyEb` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4Node9setConfigEPNS0_6ConfigE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4NodeC1EOS1_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4NodeC1EPKNS0_6ConfigE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4NodeC1Ev` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4NodeC2EOS1_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4NodeC2EPKNS0_6ConfigE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4NodeC2ERKS1_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4NodeC2Ev` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga4NodeaSEOS1_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga5Event5resetEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga5Event7publishEPK6YGNodeNS1_4TypeERKNS1_4DataE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga5Event9subscribeEONSt3__18functionIFvPK6YGNodeNS1_4TypeENS1_4DataEEEE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga5Style12lengthsEqualERKNS0_16StyleValueHandleERKNS0_14StyleValuePoolES4_S7_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga5Style12numbersEqualERKNS0_16StyleValueHandleERKNS0_14StyleValuePoolES4_S7_` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga5StyleD2Ev` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config10getDefaultEv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config10setContextEPv` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config12removeErrataENS0_6ErrataE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config17setUseWebDefaultsEb` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config19setPointScaleFactorEf` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config20setCloneNodeCallbackEPFP6YGNodePKS2_S5_mE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config29setExperimentalFeatureEnabledENS0_19ExperimentalFeatureEb` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config9addErrataENS0_6ErrataE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config9setErrataENS0_6ErrataE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga6Config9setLoggerEPFiPK8YGConfigPK6YGNode10YGLogLevelPKcP13__va_list_tagE` | transitive implementation | internal; not binding scope |
| `_ZN8facebook4yoga9dimensionENS0_13FlexDirectionE` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga13LayoutResultseqES1_` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga17CachedMeasurementeqES1_` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga4Node15resolveFlexGrowEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga4Node16processFlexBasisEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga4Node16relativePositionENS0_13FlexDirectionENS0_9DirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga4Node16resolveFlexBasisENS0_9DirectionENS0_13FlexDirectionEff` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga4Node17resolveFlexShrinkEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga4Node19getLayoutChildCountEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga4Node20getResolvedDimensionENS0_9DirectionENS0_9DimensionEff` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga4Node8baselineEff` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style13computeRowGapEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style14computeTopEdgeERKNSt3__15arrayINS0_16StyleValueHandleELm9EEE` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style15computeLeftEdgeERKNSt3__15arrayINS0_16StyleValueHandleELm9EEENS0_9DirectionE` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style16computeColumnGapEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style16computeRightEdgeERKNSt3__15arrayINS0_16StyleValueHandleELm9EEENS0_9DirectionE` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style17computeBottomEdgeERKNSt3__15arrayINS0_16StyleValueHandleELm9EEE` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style20computeFlexEndBorderENS0_13FlexDirectionENS0_9DirectionE` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style20computeFlexEndMarginENS0_13FlexDirectionENS0_9DirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style20computeMarginForAxisENS0_13FlexDirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style20resolvedMaxDimensionENS0_9DirectionENS0_9DimensionEff` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style20resolvedMinDimensionENS0_9DirectionENS0_9DimensionEff` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style21computeFlexEndPaddingENS0_13FlexDirectionENS0_9DirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style22computeFlexStartBorderENS0_13FlexDirectionENS0_9DirectionE` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style22computeFlexStartMarginENS0_13FlexDirectionENS0_9DirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style23computeFlexStartPaddingENS0_13FlexDirectionENS0_9DirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style24computeFlexStartPositionENS0_13FlexDirectionENS0_9DirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style32computeInlineEndPaddingAndBorderENS0_13FlexDirectionENS0_9DirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5Style34computeInlineStartPaddingAndBorderENS0_13FlexDirectionENS0_9DirectionEf` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga5StyleeqERKS1_` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config10getContextEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config10getVersionEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config14useWebDefaultsEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config19getPointScaleFactorEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config21getEnabledExperimentsEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config28isExperimentalFeatureEnabledENS0_19ExperimentalFeatureE` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config3logEPKNS0_4NodeENS0_8LogLevelEPKcP13__va_list_tag` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config9cloneNodeEPK6YGNodeS4_m` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config9getErrataEv` | transitive implementation | internal; not binding scope |
| `_ZNK8facebook4yoga6Config9hasErrataENS0_6ErrataE` | transitive implementation | internal; not binding scope |
| `_ZNKSt3__114default_deleteIN8facebook4yoga4NodeEEclB9nie220108EPS3_` | transitive implementation | internal; not binding scope |
| `_ZNSt12length_errorC2B9nie220108EPKc` | transitive implementation | internal; not binding scope |
| `_ZNSt12out_of_rangeC2B9nie220108EPKc` | transitive implementation | internal; not binding scope |
| `_ZNSt3__110unique_ptrIN8facebook4yoga16SmallValueBufferILm4EE8OverflowENS_14default_deleteIS5_EEED2B9nie220108Ev` | transitive implementation | internal; not binding scope |
| `_ZNSt3__112forward_listINS_4pairIPKN8facebook4yoga4NodeEmEENS_9allocatorIS7_EEE22__assign_with_sentinelB9nie220108INS_29__forward_list_const_iteratorIPNS_19__forward_list_nodeIS7_PvEEEESH_EEvT_T0_` | transitive implementation | internal; not binding scope |
| `_ZNSt3__112forward_listINS_4pairIPKN8facebook4yoga4NodeEmEENS_9allocatorIS7_EEEC2ERKSA_` | transitive implementation | internal; not binding scope |
| `_ZNSt3__120__throw_length_errorB9nie220108EPKc` | transitive implementation | internal; not binding scope |
| `_ZNSt3__120__throw_out_of_rangeB9nie220108EPKc` | transitive implementation | internal; not binding scope |
| `_ZNSt3__125__throw_bad_function_callB9nie220108Ev` | transitive implementation | internal; not binding scope |
| `_ZNSt3__128__exception_guard_exceptionsIZNS_12forward_listINS_4pairIPKN8facebook4yoga4NodeEmEENS_9allocatorIS8_EEE28__insert_after_with_sentinelB9nie220108INS_29__forward_list_const_iteratorIPNS_19__forward_list_nodeIS8_PvEEEESI_EENS_23__forward_list_iteratorISH_EESI_T_T0_EUlvE_ED2B9nie220108Ev` | transitive implementation | internal; not binding scope |
| `_ZNSt3__16vectorIPN8facebook4yoga4NodeENS_9allocatorIS4_EEE18__assign_with_sizeB9nie220108INS_17_ClassicAlgPolicyEPS4_SA_EEvT0_T1_l` | transitive implementation | internal; not binding scope |
| `_ZNSt3__16vectorIPN8facebook4yoga4NodeENS_9allocatorIS4_EEE20__throw_length_errorB9nie220108Ev` | transitive implementation | internal; not binding scope |
| `_ZNSt3__16vectorIPN8facebook4yoga4NodeENS_9allocatorIS4_EEE20__throw_out_of_rangeB9nie220108Ev` | transitive implementation | internal; not binding scope |
| `_ZNSt3__16vectorIPN8facebook4yoga4NodeENS_9allocatorIS4_EEE6insertENS_11__wrap_iterIPKS4_EERS9_` | transitive implementation | internal; not binding scope |
| `_ZNSt3__16vectorIbNS_9allocatorIbEEE20__throw_length_errorB9nie220108Ev` | transitive implementation | internal; not binding scope |
| `_ZNSt3__16vectorIbNS_9allocatorIbEEE9push_backERKb` | transitive implementation | internal; not binding scope |
| `_ZNSt3__16vectorIjNS_9allocatorIjEEE20__throw_length_errorB9nie220108Ev` | transitive implementation | internal; not binding scope |
| `_ZNSt3__16vectorIjNS_9allocatorIjEEE20__throw_out_of_rangeB9nie220108Ev` | transitive implementation | internal; not binding scope |
| `_ZSt28__throw_bad_array_new_lengthB9nie220108v` | transitive implementation | internal; not binding scope |
| `_ZZNSt3__16vectorIPN8facebook4yoga4NodeENS_9allocatorIS4_EEE12emplace_backIJRKS4_EEERS4_DpOT_ENKUlvE0_clEv` | transitive implementation | internal; not binding scope |
| `_ZZNSt3__16vectorIPN8facebook4yoga4NodeENS_9allocatorIS4_EEE12emplace_backIJS4_EEERS4_DpOT_ENKUlvE0_clEv` | transitive implementation | internal; not binding scope |
| `_ZZNSt3__16vectorIjNS_9allocatorIjEEE12emplace_backIJRKjEEERjDpOT_ENKUlvE0_clEv` | transitive implementation | internal; not binding scope |
| `_ZdaPv` | transitive implementation | internal; not binding scope |
| `_ZdaPvSt11align_val_t` | transitive implementation | internal; not binding scope |
| `_ZdaPvm` | transitive implementation | internal; not binding scope |
| `_ZdaPvmSt11align_val_t` | transitive implementation | internal; not binding scope |
| `_ZdlPv` | transitive implementation | internal; not binding scope |
| `_ZdlPvSt11align_val_t` | transitive implementation | internal; not binding scope |
| `_ZdlPvm` | transitive implementation | internal; not binding scope |
| `_ZdlPvmSt11align_val_t` | transitive implementation | internal; not binding scope |
| `_Znam` | transitive implementation | internal; not binding scope |
| `_ZnamSt11align_val_t` | transitive implementation | internal; not binding scope |
| `_Znwm` | transitive implementation | internal; not binding scope |
| `_ZnwmSt11align_val_t` | transitive implementation | internal; not binding scope |
| `attachNativeSpanFeed` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioClearCaptureDeviceSelection` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioClearPlaybackDeviceSelection` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioCloseStream` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioCreateGroup` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioCreateStream` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioEnableTap` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioEndStream` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioGetCaptureDeviceCount` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioGetCaptureDeviceName` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioGetCaptureStats` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioGetPlaybackDeviceCount` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioGetPlaybackDeviceName` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioGetStats` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioGetStreamStats` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioIsCaptureDeviceDefault` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioIsCaptureRunning` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioIsPlaybackDeviceDefault` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioLoad` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioMixToBuffer` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioPlay` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioReadCapture` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioReadTap` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioRefreshCaptureDevices` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioRefreshPlaybackDevices` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioRestartStream` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioSelectCaptureDevice` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioSelectPlaybackDevice` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioSetGroupVolume` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioSetMasterVolume` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioSetStreamGroup` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioSetStreamPan` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioSetStreamVolume` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioSetVoiceGroup` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioStart` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioStartCapture` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioStartMixer` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioStop` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioStopCapture` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioStopVoice` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioUnload` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `audioWriteStream` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `createAudioEngine` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `createNativeSpanFeed` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `destroyNativeSpanFeed` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `getAllocatorStats` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `getArenaAllocatedBytes` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `getBuildOptions` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `imageReleaseIccCache` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `imageRetainIccCache` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `imageTestFailIccProfileCopyAllocationOnce` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `ma_aligned_free` | transitive implementation | internal; not binding scope |
| `ma_aligned_malloc` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_f32` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_pcm_frames_s24` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_pcm_frames_u8` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_s16` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_s24` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_s32` | transitive implementation | internal; not binding scope |
| `ma_apply_volume_factor_u8` | transitive implementation | internal; not binding scope |
| `ma_async_notification_event_init` | transitive implementation | internal; not binding scope |
| `ma_async_notification_event_signal` | transitive implementation | internal; not binding scope |
| `ma_async_notification_event_uninit` | transitive implementation | internal; not binding scope |
| `ma_async_notification_event_wait` | transitive implementation | internal; not binding scope |
| `ma_async_notification_poll_init` | transitive implementation | internal; not binding scope |
| `ma_async_notification_poll_is_signalled` | transitive implementation | internal; not binding scope |
| `ma_async_notification_signal` | transitive implementation | internal; not binding scope |
| `ma_atomic_vec3f_get` | transitive implementation | internal; not binding scope |
| `ma_atomic_vec3f_init` | transitive implementation | internal; not binding scope |
| `ma_atomic_vec3f_set` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_alloc_and_init` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_at_end` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_config_init` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_get_available_frames` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_init` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_init_copy` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_map` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_at_end` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_get_available_frames` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_init` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_map` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_set_data` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_uninit` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_ref_unmap` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_uninit` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_uninit_and_free` | transitive implementation | internal; not binding scope |
| `ma_audio_buffer_unmap` | transitive implementation | internal; not binding scope |
| `ma_biquad_clear_cache` | transitive implementation | internal; not binding scope |
| `ma_biquad_config_init` | transitive implementation | internal; not binding scope |
| `ma_biquad_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_biquad_get_latency` | transitive implementation | internal; not binding scope |
| `ma_biquad_init` | transitive implementation | internal; not binding scope |
| `ma_biquad_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_biquad_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_biquad_node_init` | transitive implementation | internal; not binding scope |
| `ma_biquad_node_reinit` | transitive implementation | internal; not binding scope |
| `ma_biquad_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_biquad_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_biquad_reinit` | transitive implementation | internal; not binding scope |
| `ma_biquad_uninit` | transitive implementation | internal; not binding scope |
| `ma_blend_f32` | transitive implementation | internal; not binding scope |
| `ma_bpf2_config_init` | transitive implementation | internal; not binding scope |
| `ma_bpf2_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_bpf2_get_latency` | transitive implementation | internal; not binding scope |
| `ma_bpf2_init` | transitive implementation | internal; not binding scope |
| `ma_bpf2_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_bpf2_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_bpf2_reinit` | transitive implementation | internal; not binding scope |
| `ma_bpf2_uninit` | transitive implementation | internal; not binding scope |
| `ma_bpf_config_init` | transitive implementation | internal; not binding scope |
| `ma_bpf_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_bpf_get_latency` | transitive implementation | internal; not binding scope |
| `ma_bpf_init` | transitive implementation | internal; not binding scope |
| `ma_bpf_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_bpf_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_bpf_node_init` | transitive implementation | internal; not binding scope |
| `ma_bpf_node_reinit` | transitive implementation | internal; not binding scope |
| `ma_bpf_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_bpf_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_bpf_reinit` | transitive implementation | internal; not binding scope |
| `ma_bpf_uninit` | transitive implementation | internal; not binding scope |
| `ma_calculate_buffer_size_in_frames_from_descriptor` | transitive implementation | internal; not binding scope |
| `ma_calculate_buffer_size_in_frames_from_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_calculate_buffer_size_in_milliseconds_from_frames` | transitive implementation | internal; not binding scope |
| `ma_calculate_frame_count_after_resampling` | transitive implementation | internal; not binding scope |
| `ma_calloc` | transitive implementation | internal; not binding scope |
| `ma_channel_converter_config_init` | transitive implementation | internal; not binding scope |
| `ma_channel_converter_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_channel_converter_get_input_channel_map` | transitive implementation | internal; not binding scope |
| `ma_channel_converter_get_output_channel_map` | transitive implementation | internal; not binding scope |
| `ma_channel_converter_init` | transitive implementation | internal; not binding scope |
| `ma_channel_converter_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_channel_converter_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_channel_converter_uninit` | transitive implementation | internal; not binding scope |
| `ma_channel_map_contains_channel_position` | transitive implementation | internal; not binding scope |
| `ma_channel_map_copy` | transitive implementation | internal; not binding scope |
| `ma_channel_map_copy_or_default` | transitive implementation | internal; not binding scope |
| `ma_channel_map_find_channel_position` | transitive implementation | internal; not binding scope |
| `ma_channel_map_get_channel` | transitive implementation | internal; not binding scope |
| `ma_channel_map_init_blank` | transitive implementation | internal; not binding scope |
| `ma_channel_map_init_standard` | transitive implementation | internal; not binding scope |
| `ma_channel_map_is_blank` | transitive implementation | internal; not binding scope |
| `ma_channel_map_is_equal` | transitive implementation | internal; not binding scope |
| `ma_channel_map_is_valid` | transitive implementation | internal; not binding scope |
| `ma_channel_map_to_string` | transitive implementation | internal; not binding scope |
| `ma_channel_position_to_string` | transitive implementation | internal; not binding scope |
| `ma_clip_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_clip_samples_f32` | transitive implementation | internal; not binding scope |
| `ma_clip_samples_s16` | transitive implementation | internal; not binding scope |
| `ma_clip_samples_s24` | transitive implementation | internal; not binding scope |
| `ma_clip_samples_s32` | transitive implementation | internal; not binding scope |
| `ma_clip_samples_u8` | transitive implementation | internal; not binding scope |
| `ma_context_config_init` | transitive implementation | internal; not binding scope |
| `ma_context_enumerate_devices` | transitive implementation | internal; not binding scope |
| `ma_context_get_device_info` | transitive implementation | internal; not binding scope |
| `ma_context_get_devices` | transitive implementation | internal; not binding scope |
| `ma_context_get_log` | transitive implementation | internal; not binding scope |
| `ma_context_init` | transitive implementation | internal; not binding scope |
| `ma_context_is_loopback_supported` | transitive implementation | internal; not binding scope |
| `ma_context_sizeof` | transitive implementation | internal; not binding scope |
| `ma_context_uninit` | transitive implementation | internal; not binding scope |
| `ma_convert_frames` | transitive implementation | internal; not binding scope |
| `ma_convert_frames_ex` | transitive implementation | internal; not binding scope |
| `ma_convert_pcm_frames_format` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_and_clip_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_and_clip_samples_f32` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_and_clip_samples_s16` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_and_clip_samples_s24` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_and_clip_samples_s32` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_and_clip_samples_u8` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_f32` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_pcm_frames_s24` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_pcm_frames_u8` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_per_channel_f32` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_s16` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_s24` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_s32` | transitive implementation | internal; not binding scope |
| `ma_copy_and_apply_volume_factor_u8` | transitive implementation | internal; not binding scope |
| `ma_copy_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_copy_string` | transitive implementation | internal; not binding scope |
| `ma_copy_string_w` | transitive implementation | internal; not binding scope |
| `ma_data_converter_config_init` | transitive implementation | internal; not binding scope |
| `ma_data_converter_config_init_default` | transitive implementation | internal; not binding scope |
| `ma_data_converter_get_expected_output_frame_count` | transitive implementation | internal; not binding scope |
| `ma_data_converter_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_data_converter_get_input_channel_map` | transitive implementation | internal; not binding scope |
| `ma_data_converter_get_input_latency` | transitive implementation | internal; not binding scope |
| `ma_data_converter_get_output_channel_map` | transitive implementation | internal; not binding scope |
| `ma_data_converter_get_output_latency` | transitive implementation | internal; not binding scope |
| `ma_data_converter_get_required_input_frame_count` | transitive implementation | internal; not binding scope |
| `ma_data_converter_init` | transitive implementation | internal; not binding scope |
| `ma_data_converter_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_data_converter_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_converter_reset` | transitive implementation | internal; not binding scope |
| `ma_data_converter_set_rate` | transitive implementation | internal; not binding scope |
| `ma_data_converter_set_rate_ratio` | transitive implementation | internal; not binding scope |
| `ma_data_converter_uninit` | transitive implementation | internal; not binding scope |
| `ma_data_source_config_init` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_current` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_cursor_in_seconds` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_length_in_seconds` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_loop_point_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_next` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_next_callback` | transitive implementation | internal; not binding scope |
| `ma_data_source_get_range_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_source_init` | transitive implementation | internal; not binding scope |
| `ma_data_source_is_looping` | transitive implementation | internal; not binding scope |
| `ma_data_source_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_data_source_node_init` | transitive implementation | internal; not binding scope |
| `ma_data_source_node_is_looping` | transitive implementation | internal; not binding scope |
| `ma_data_source_node_set_looping` | transitive implementation | internal; not binding scope |
| `ma_data_source_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_data_source_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_source_seek_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_source_seek_seconds` | transitive implementation | internal; not binding scope |
| `ma_data_source_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_data_source_seek_to_second` | transitive implementation | internal; not binding scope |
| `ma_data_source_set_current` | transitive implementation | internal; not binding scope |
| `ma_data_source_set_loop_point_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_source_set_looping` | transitive implementation | internal; not binding scope |
| `ma_data_source_set_next` | transitive implementation | internal; not binding scope |
| `ma_data_source_set_next_callback` | transitive implementation | internal; not binding scope |
| `ma_data_source_set_range_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_data_source_uninit` | transitive implementation | internal; not binding scope |
| `ma_debug_fill_pcm_frames_with_sine_wave` | transitive implementation | internal; not binding scope |
| `ma_decode_file` | transitive implementation | internal; not binding scope |
| `ma_decode_from_vfs` | transitive implementation | internal; not binding scope |
| `ma_decode_memory` | transitive implementation | internal; not binding scope |
| `ma_decoder_config_init` | transitive implementation | internal; not binding scope |
| `ma_decoder_config_init_copy` | transitive implementation | internal; not binding scope |
| `ma_decoder_config_init_default` | transitive implementation | internal; not binding scope |
| `ma_decoder_get_available_frames` | transitive implementation | internal; not binding scope |
| `ma_decoder_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_decoder_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_decoder_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_decoder_init` | transitive implementation | internal; not binding scope |
| `ma_decoder_init_file` | transitive implementation | internal; not binding scope |
| `ma_decoder_init_file_w` | transitive implementation | internal; not binding scope |
| `ma_decoder_init_memory` | transitive implementation | internal; not binding scope |
| `ma_decoder_init_vfs` | transitive implementation | internal; not binding scope |
| `ma_decoder_init_vfs_w` | transitive implementation | internal; not binding scope |
| `ma_decoder_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_decoder_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_decoder_uninit` | transitive implementation | internal; not binding scope |
| `ma_decoding_backend_config_init` | transitive implementation | internal; not binding scope |
| `ma_default_vfs_init` | transitive implementation | internal; not binding scope |
| `ma_deinterleave_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_delay_config_init` | transitive implementation | internal; not binding scope |
| `ma_delay_get_decay` | transitive implementation | internal; not binding scope |
| `ma_delay_get_dry` | transitive implementation | internal; not binding scope |
| `ma_delay_get_wet` | transitive implementation | internal; not binding scope |
| `ma_delay_init` | transitive implementation | internal; not binding scope |
| `ma_delay_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_delay_node_get_decay` | transitive implementation | internal; not binding scope |
| `ma_delay_node_get_dry` | transitive implementation | internal; not binding scope |
| `ma_delay_node_get_wet` | transitive implementation | internal; not binding scope |
| `ma_delay_node_init` | transitive implementation | internal; not binding scope |
| `ma_delay_node_set_decay` | transitive implementation | internal; not binding scope |
| `ma_delay_node_set_dry` | transitive implementation | internal; not binding scope |
| `ma_delay_node_set_wet` | transitive implementation | internal; not binding scope |
| `ma_delay_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_delay_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_delay_set_decay` | transitive implementation | internal; not binding scope |
| `ma_delay_set_dry` | transitive implementation | internal; not binding scope |
| `ma_delay_set_wet` | transitive implementation | internal; not binding scope |
| `ma_delay_uninit` | transitive implementation | internal; not binding scope |
| `ma_device_config_init` | transitive implementation | internal; not binding scope |
| `ma_device_get_context` | transitive implementation | internal; not binding scope |
| `ma_device_get_info` | transitive implementation | internal; not binding scope |
| `ma_device_get_log` | transitive implementation | internal; not binding scope |
| `ma_device_get_master_volume` | transitive implementation | internal; not binding scope |
| `ma_device_get_master_volume_db` | transitive implementation | internal; not binding scope |
| `ma_device_get_name` | transitive implementation | internal; not binding scope |
| `ma_device_get_state` | transitive implementation | internal; not binding scope |
| `ma_device_handle_backend_data_callback` | transitive implementation | internal; not binding scope |
| `ma_device_id_equal` | transitive implementation | internal; not binding scope |
| `ma_device_info_add_native_data_format` | transitive implementation | internal; not binding scope |
| `ma_device_init` | transitive implementation | internal; not binding scope |
| `ma_device_init_ex` | transitive implementation | internal; not binding scope |
| `ma_device_is_started` | transitive implementation | internal; not binding scope |
| `ma_device_job_thread_config_init` | transitive implementation | internal; not binding scope |
| `ma_device_job_thread_init` | transitive implementation | internal; not binding scope |
| `ma_device_job_thread_next` | transitive implementation | internal; not binding scope |
| `ma_device_job_thread_post` | transitive implementation | internal; not binding scope |
| `ma_device_job_thread_uninit` | transitive implementation | internal; not binding scope |
| `ma_device_post_init` | transitive implementation | internal; not binding scope |
| `ma_device_set_master_volume` | transitive implementation | internal; not binding scope |
| `ma_device_set_master_volume_db` | transitive implementation | internal; not binding scope |
| `ma_device_start` | transitive implementation | internal; not binding scope |
| `ma_device_stop` | transitive implementation | internal; not binding scope |
| `ma_device_uninit` | transitive implementation | internal; not binding scope |
| `ma_dlclose` | transitive implementation | internal; not binding scope |
| `ma_dlopen` | transitive implementation | internal; not binding scope |
| `ma_dlsym` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_close` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_free` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_init_cuesheet_track_iterator` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_init_vorbis_comment_iterator` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_next_cuesheet_track` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_next_vorbis_comment` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_and_read_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_file` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_file_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_file_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_file_and_read_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_file_w` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_file_with_metadata` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_file_with_metadata_w` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_memory` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_memory_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_memory_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_memory_and_read_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_memory_with_metadata` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_relaxed` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_with_metadata` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_open_with_metadata_relaxed` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_read_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_version` | transitive implementation | internal; not binding scope |
| `ma_dr_flac_version_string` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_bind_seek_table` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_calculate_seek_points` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_free` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_get_mp3_and_pcm_frame_count` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_get_mp3_frame_count` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_get_pcm_frame_count` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_init` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_init_file` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_init_file_w` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_init_memory` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_malloc` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_open_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_open_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_open_file_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_open_file_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_open_memory_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_open_memory_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_uninit` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_version` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3_version_string` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3dec_decode_frame` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3dec_f32_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_mp3dec_init` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_alaw_to_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_alaw_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_alaw_to_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_bytes_to_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_bytes_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_bytes_to_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_bytes_to_s64` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_bytes_to_u16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_bytes_to_u32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_bytes_to_u64` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_f32_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_f32_to_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_f64_to_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_f64_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_f64_to_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_fmt_get_format` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_fourcc_equal` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_free` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_guid_equal` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_ex` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_ex` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_ex_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_with_metadata` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_with_metadata_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_write` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_write_sequential` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_write_sequential_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_write_sequential_pcm_frames_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_write_sequential_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_file_write_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_memory` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_memory_ex` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_memory_with_metadata` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_memory_write` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_memory_write_sequential` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_memory_write_sequential_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_with_metadata` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_write` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_write_sequential` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_write_sequential_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_init_write_with_metadata` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_mulaw_to_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_mulaw_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_mulaw_to_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_and_read_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_file_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_file_and_read_pcm_frames_f32_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_file_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_file_and_read_pcm_frames_s16_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_file_and_read_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_file_and_read_pcm_frames_s32_w` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_memory_and_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_memory_and_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_open_memory_and_read_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_be` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_f32be` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_f32le` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_le` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_s16be` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_s16le` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_s32be` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_pcm_frames_s32le` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_read_raw` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_s16_to_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_s16_to_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_s24_to_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_s24_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_s24_to_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_s32_to_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_s32_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_take_ownership_of_metadata` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_target_write_size_bytes` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_u8_to_f32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_u8_to_s16` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_u8_to_s32` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_uninit` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_version` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_version_string` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_write_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_write_pcm_frames_be` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_write_pcm_frames_le` | transitive implementation | internal; not binding scope |
| `ma_dr_wav_write_raw` | transitive implementation | internal; not binding scope |
| `ma_duplex_rb_init` | transitive implementation | internal; not binding scope |
| `ma_duplex_rb_uninit` | transitive implementation | internal; not binding scope |
| `ma_encoder_config_init` | transitive implementation | internal; not binding scope |
| `ma_encoder_init` | transitive implementation | internal; not binding scope |
| `ma_encoder_init__internal` | transitive implementation | internal; not binding scope |
| `ma_encoder_init_file` | transitive implementation | internal; not binding scope |
| `ma_encoder_init_file_w` | transitive implementation | internal; not binding scope |
| `ma_encoder_init_vfs` | transitive implementation | internal; not binding scope |
| `ma_encoder_init_vfs_w` | transitive implementation | internal; not binding scope |
| `ma_encoder_preinit` | transitive implementation | internal; not binding scope |
| `ma_encoder_uninit` | transitive implementation | internal; not binding scope |
| `ma_encoder_write_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_engine_config_init` | transitive implementation | internal; not binding scope |
| `ma_engine_find_closest_listener` | transitive implementation | internal; not binding scope |
| `ma_engine_get_channels` | transitive implementation | internal; not binding scope |
| `ma_engine_get_device` | transitive implementation | internal; not binding scope |
| `ma_engine_get_endpoint` | transitive implementation | internal; not binding scope |
| `ma_engine_get_gain_db` | transitive implementation | internal; not binding scope |
| `ma_engine_get_listener_count` | transitive implementation | internal; not binding scope |
| `ma_engine_get_log` | transitive implementation | internal; not binding scope |
| `ma_engine_get_node_graph` | transitive implementation | internal; not binding scope |
| `ma_engine_get_resource_manager` | transitive implementation | internal; not binding scope |
| `ma_engine_get_sample_rate` | transitive implementation | internal; not binding scope |
| `ma_engine_get_time` | transitive implementation | internal; not binding scope |
| `ma_engine_get_time_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_engine_get_time_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_engine_get_volume` | transitive implementation | internal; not binding scope |
| `ma_engine_init` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_get_cone` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_get_direction` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_get_position` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_get_velocity` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_get_world_up` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_is_enabled` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_set_cone` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_set_direction` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_set_enabled` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_set_position` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_set_velocity` | transitive implementation | internal; not binding scope |
| `ma_engine_listener_set_world_up` | transitive implementation | internal; not binding scope |
| `ma_engine_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_engine_node_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_engine_node_init` | transitive implementation | internal; not binding scope |
| `ma_engine_node_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_engine_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_engine_play_sound` | transitive implementation | internal; not binding scope |
| `ma_engine_play_sound_ex` | transitive implementation | internal; not binding scope |
| `ma_engine_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_engine_set_gain_db` | transitive implementation | internal; not binding scope |
| `ma_engine_set_time` | transitive implementation | internal; not binding scope |
| `ma_engine_set_time_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_engine_set_time_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_engine_set_volume` | transitive implementation | internal; not binding scope |
| `ma_engine_start` | transitive implementation | internal; not binding scope |
| `ma_engine_stop` | transitive implementation | internal; not binding scope |
| `ma_engine_uninit` | transitive implementation | internal; not binding scope |
| `ma_event_init` | transitive implementation | internal; not binding scope |
| `ma_event_signal` | transitive implementation | internal; not binding scope |
| `ma_event_uninit` | transitive implementation | internal; not binding scope |
| `ma_event_wait` | transitive implementation | internal; not binding scope |
| `ma_fader_config_init` | transitive implementation | internal; not binding scope |
| `ma_fader_get_current_volume` | transitive implementation | internal; not binding scope |
| `ma_fader_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_fader_init` | transitive implementation | internal; not binding scope |
| `ma_fader_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_fader_set_fade` | transitive implementation | internal; not binding scope |
| `ma_fader_set_fade_ex` | transitive implementation | internal; not binding scope |
| `ma_fence_acquire` | transitive implementation | internal; not binding scope |
| `ma_fence_init` | transitive implementation | internal; not binding scope |
| `ma_fence_release` | transitive implementation | internal; not binding scope |
| `ma_fence_uninit` | transitive implementation | internal; not binding scope |
| `ma_fence_wait` | transitive implementation | internal; not binding scope |
| `ma_flac_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_flac_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_flac_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_flac_init` | transitive implementation | internal; not binding scope |
| `ma_flac_init_file` | transitive implementation | internal; not binding scope |
| `ma_flac_init_file_w` | transitive implementation | internal; not binding scope |
| `ma_flac_init_memory` | transitive implementation | internal; not binding scope |
| `ma_flac_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_flac_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_flac_uninit` | transitive implementation | internal; not binding scope |
| `ma_fopen` | transitive implementation | internal; not binding scope |
| `ma_free` | transitive implementation | internal; not binding scope |
| `ma_gainer_config_init` | transitive implementation | internal; not binding scope |
| `ma_gainer_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_gainer_get_master_volume` | transitive implementation | internal; not binding scope |
| `ma_gainer_init` | transitive implementation | internal; not binding scope |
| `ma_gainer_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_gainer_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_gainer_set_gain` | transitive implementation | internal; not binding scope |
| `ma_gainer_set_gains` | transitive implementation | internal; not binding scope |
| `ma_gainer_set_master_volume` | transitive implementation | internal; not binding scope |
| `ma_gainer_uninit` | transitive implementation | internal; not binding scope |
| `ma_get_backend_from_name` | transitive implementation | internal; not binding scope |
| `ma_get_backend_name` | transitive implementation | internal; not binding scope |
| `ma_get_bytes_per_sample` | transitive implementation | internal; not binding scope |
| `ma_get_enabled_backends` | transitive implementation | internal; not binding scope |
| `ma_get_format_name` | transitive implementation | internal; not binding scope |
| `ma_get_format_priority_index` | transitive implementation | internal; not binding scope |
| `ma_hishelf2_config_init` | transitive implementation | internal; not binding scope |
| `ma_hishelf2_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_hishelf2_get_latency` | transitive implementation | internal; not binding scope |
| `ma_hishelf2_init` | transitive implementation | internal; not binding scope |
| `ma_hishelf2_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_hishelf2_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_hishelf2_reinit` | transitive implementation | internal; not binding scope |
| `ma_hishelf2_uninit` | transitive implementation | internal; not binding scope |
| `ma_hishelf_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_hishelf_node_init` | transitive implementation | internal; not binding scope |
| `ma_hishelf_node_reinit` | transitive implementation | internal; not binding scope |
| `ma_hishelf_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_hpf1_config_init` | transitive implementation | internal; not binding scope |
| `ma_hpf1_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_hpf1_get_latency` | transitive implementation | internal; not binding scope |
| `ma_hpf1_init` | transitive implementation | internal; not binding scope |
| `ma_hpf1_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_hpf1_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_hpf1_reinit` | transitive implementation | internal; not binding scope |
| `ma_hpf1_uninit` | transitive implementation | internal; not binding scope |
| `ma_hpf2_config_init` | transitive implementation | internal; not binding scope |
| `ma_hpf2_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_hpf2_get_latency` | transitive implementation | internal; not binding scope |
| `ma_hpf2_init` | transitive implementation | internal; not binding scope |
| `ma_hpf2_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_hpf2_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_hpf2_reinit` | transitive implementation | internal; not binding scope |
| `ma_hpf2_uninit` | transitive implementation | internal; not binding scope |
| `ma_hpf_config_init` | transitive implementation | internal; not binding scope |
| `ma_hpf_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_hpf_get_latency` | transitive implementation | internal; not binding scope |
| `ma_hpf_init` | transitive implementation | internal; not binding scope |
| `ma_hpf_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_hpf_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_hpf_node_init` | transitive implementation | internal; not binding scope |
| `ma_hpf_node_reinit` | transitive implementation | internal; not binding scope |
| `ma_hpf_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_hpf_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_hpf_reinit` | transitive implementation | internal; not binding scope |
| `ma_hpf_uninit` | transitive implementation | internal; not binding scope |
| `ma_interleave_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_is_backend_enabled` | transitive implementation | internal; not binding scope |
| `ma_is_loopback_supported` | transitive implementation | internal; not binding scope |
| `ma_itoa_s` | transitive implementation | internal; not binding scope |
| `ma_job_init` | transitive implementation | internal; not binding scope |
| `ma_job_process` | transitive implementation | internal; not binding scope |
| `ma_job_queue_config_init` | transitive implementation | internal; not binding scope |
| `ma_job_queue_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_job_queue_init` | transitive implementation | internal; not binding scope |
| `ma_job_queue_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_job_queue_next` | transitive implementation | internal; not binding scope |
| `ma_job_queue_post` | transitive implementation | internal; not binding scope |
| `ma_job_queue_uninit` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_config_init` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_get_expected_output_frame_count` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_get_input_latency` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_get_output_latency` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_get_required_input_frame_count` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_init` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_reset` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_set_rate` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_set_rate_ratio` | transitive implementation | internal; not binding scope |
| `ma_linear_resampler_uninit` | transitive implementation | internal; not binding scope |
| `ma_log_callback_init` | transitive implementation | internal; not binding scope |
| `ma_log_init` | transitive implementation | internal; not binding scope |
| `ma_log_level_to_string` | transitive implementation | internal; not binding scope |
| `ma_log_post` | transitive implementation | internal; not binding scope |
| `ma_log_postf` | transitive implementation | internal; not binding scope |
| `ma_log_postv` | transitive implementation | internal; not binding scope |
| `ma_log_register_callback` | transitive implementation | internal; not binding scope |
| `ma_log_uninit` | transitive implementation | internal; not binding scope |
| `ma_log_unregister_callback` | transitive implementation | internal; not binding scope |
| `ma_loshelf2_config_init` | transitive implementation | internal; not binding scope |
| `ma_loshelf2_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_loshelf2_get_latency` | transitive implementation | internal; not binding scope |
| `ma_loshelf2_init` | transitive implementation | internal; not binding scope |
| `ma_loshelf2_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_loshelf2_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_loshelf2_reinit` | transitive implementation | internal; not binding scope |
| `ma_loshelf2_uninit` | transitive implementation | internal; not binding scope |
| `ma_loshelf_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_loshelf_node_init` | transitive implementation | internal; not binding scope |
| `ma_loshelf_node_reinit` | transitive implementation | internal; not binding scope |
| `ma_loshelf_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_lpf1_clear_cache` | transitive implementation | internal; not binding scope |
| `ma_lpf1_config_init` | transitive implementation | internal; not binding scope |
| `ma_lpf1_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_lpf1_get_latency` | transitive implementation | internal; not binding scope |
| `ma_lpf1_init` | transitive implementation | internal; not binding scope |
| `ma_lpf1_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_lpf1_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_lpf1_reinit` | transitive implementation | internal; not binding scope |
| `ma_lpf1_uninit` | transitive implementation | internal; not binding scope |
| `ma_lpf2_clear_cache` | transitive implementation | internal; not binding scope |
| `ma_lpf2_config_init` | transitive implementation | internal; not binding scope |
| `ma_lpf2_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_lpf2_get_latency` | transitive implementation | internal; not binding scope |
| `ma_lpf2_init` | transitive implementation | internal; not binding scope |
| `ma_lpf2_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_lpf2_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_lpf2_reinit` | transitive implementation | internal; not binding scope |
| `ma_lpf2_uninit` | transitive implementation | internal; not binding scope |
| `ma_lpf_clear_cache` | transitive implementation | internal; not binding scope |
| `ma_lpf_config_init` | transitive implementation | internal; not binding scope |
| `ma_lpf_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_lpf_get_latency` | transitive implementation | internal; not binding scope |
| `ma_lpf_init` | transitive implementation | internal; not binding scope |
| `ma_lpf_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_lpf_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_lpf_node_init` | transitive implementation | internal; not binding scope |
| `ma_lpf_node_reinit` | transitive implementation | internal; not binding scope |
| `ma_lpf_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_lpf_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_lpf_reinit` | transitive implementation | internal; not binding scope |
| `ma_lpf_uninit` | transitive implementation | internal; not binding scope |
| `ma_malloc` | transitive implementation | internal; not binding scope |
| `ma_mix_pcm_frames_f32` | transitive implementation | internal; not binding scope |
| `ma_mp3_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_mp3_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_mp3_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_mp3_init` | transitive implementation | internal; not binding scope |
| `ma_mp3_init_file` | transitive implementation | internal; not binding scope |
| `ma_mp3_init_file_w` | transitive implementation | internal; not binding scope |
| `ma_mp3_init_memory` | transitive implementation | internal; not binding scope |
| `ma_mp3_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_mp3_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_mp3_uninit` | transitive implementation | internal; not binding scope |
| `ma_mutex_init` | transitive implementation | internal; not binding scope |
| `ma_mutex_lock` | transitive implementation | internal; not binding scope |
| `ma_mutex_uninit` | transitive implementation | internal; not binding scope |
| `ma_mutex_unlock` | transitive implementation | internal; not binding scope |
| `ma_node_attach_output_bus` | transitive implementation | internal; not binding scope |
| `ma_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_node_detach_all_output_buses` | transitive implementation | internal; not binding scope |
| `ma_node_detach_output_bus` | transitive implementation | internal; not binding scope |
| `ma_node_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_node_get_input_bus_count` | transitive implementation | internal; not binding scope |
| `ma_node_get_input_channels` | transitive implementation | internal; not binding scope |
| `ma_node_get_node_graph` | transitive implementation | internal; not binding scope |
| `ma_node_get_output_bus_count` | transitive implementation | internal; not binding scope |
| `ma_node_get_output_bus_volume` | transitive implementation | internal; not binding scope |
| `ma_node_get_output_channels` | transitive implementation | internal; not binding scope |
| `ma_node_get_state` | transitive implementation | internal; not binding scope |
| `ma_node_get_state_by_time` | transitive implementation | internal; not binding scope |
| `ma_node_get_state_by_time_range` | transitive implementation | internal; not binding scope |
| `ma_node_get_state_time` | transitive implementation | internal; not binding scope |
| `ma_node_get_time` | transitive implementation | internal; not binding scope |
| `ma_node_graph_config_init` | transitive implementation | internal; not binding scope |
| `ma_node_graph_get_channels` | transitive implementation | internal; not binding scope |
| `ma_node_graph_get_endpoint` | transitive implementation | internal; not binding scope |
| `ma_node_graph_get_time` | transitive implementation | internal; not binding scope |
| `ma_node_graph_init` | transitive implementation | internal; not binding scope |
| `ma_node_graph_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_node_graph_set_time` | transitive implementation | internal; not binding scope |
| `ma_node_graph_uninit` | transitive implementation | internal; not binding scope |
| `ma_node_init` | transitive implementation | internal; not binding scope |
| `ma_node_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_node_set_output_bus_volume` | transitive implementation | internal; not binding scope |
| `ma_node_set_state` | transitive implementation | internal; not binding scope |
| `ma_node_set_state_time` | transitive implementation | internal; not binding scope |
| `ma_node_set_time` | transitive implementation | internal; not binding scope |
| `ma_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_noise_config_init` | transitive implementation | internal; not binding scope |
| `ma_noise_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_noise_init` | transitive implementation | internal; not binding scope |
| `ma_noise_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_noise_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_noise_set_amplitude` | transitive implementation | internal; not binding scope |
| `ma_noise_set_seed` | transitive implementation | internal; not binding scope |
| `ma_noise_set_type` | transitive implementation | internal; not binding scope |
| `ma_noise_uninit` | transitive implementation | internal; not binding scope |
| `ma_notch2_config_init` | transitive implementation | internal; not binding scope |
| `ma_notch2_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_notch2_get_latency` | transitive implementation | internal; not binding scope |
| `ma_notch2_init` | transitive implementation | internal; not binding scope |
| `ma_notch2_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_notch2_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_notch2_reinit` | transitive implementation | internal; not binding scope |
| `ma_notch2_uninit` | transitive implementation | internal; not binding scope |
| `ma_notch_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_notch_node_init` | transitive implementation | internal; not binding scope |
| `ma_notch_node_reinit` | transitive implementation | internal; not binding scope |
| `ma_notch_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_offset_pcm_frames_const_ptr` | transitive implementation | internal; not binding scope |
| `ma_offset_pcm_frames_ptr` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_config_init` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_allocate_and_append_page` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_allocate_page` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_append_page` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_free_page` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_get_head` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_get_tail` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_init` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_data_uninit` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_init` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_paged_audio_buffer_uninit` | transitive implementation | internal; not binding scope |
| `ma_panner_config_init` | transitive implementation | internal; not binding scope |
| `ma_panner_get_mode` | transitive implementation | internal; not binding scope |
| `ma_panner_get_pan` | transitive implementation | internal; not binding scope |
| `ma_panner_init` | transitive implementation | internal; not binding scope |
| `ma_panner_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_panner_set_mode` | transitive implementation | internal; not binding scope |
| `ma_panner_set_pan` | transitive implementation | internal; not binding scope |
| `ma_pcm_convert` | transitive implementation | internal; not binding scope |
| `ma_pcm_deinterleave_f32` | transitive implementation | internal; not binding scope |
| `ma_pcm_deinterleave_s16` | transitive implementation | internal; not binding scope |
| `ma_pcm_deinterleave_s24` | transitive implementation | internal; not binding scope |
| `ma_pcm_deinterleave_s32` | transitive implementation | internal; not binding scope |
| `ma_pcm_deinterleave_u8` | transitive implementation | internal; not binding scope |
| `ma_pcm_f32_to_f32` | transitive implementation | internal; not binding scope |
| `ma_pcm_f32_to_s16` | transitive implementation | internal; not binding scope |
| `ma_pcm_f32_to_s24` | transitive implementation | internal; not binding scope |
| `ma_pcm_f32_to_s32` | transitive implementation | internal; not binding scope |
| `ma_pcm_f32_to_u8` | transitive implementation | internal; not binding scope |
| `ma_pcm_interleave_f32` | transitive implementation | internal; not binding scope |
| `ma_pcm_interleave_s16` | transitive implementation | internal; not binding scope |
| `ma_pcm_interleave_s24` | transitive implementation | internal; not binding scope |
| `ma_pcm_interleave_s32` | transitive implementation | internal; not binding scope |
| `ma_pcm_interleave_u8` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_acquire_read` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_acquire_write` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_available_read` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_available_write` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_commit_read` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_commit_write` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_get_channels` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_get_format` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_get_sample_rate` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_get_subbuffer_offset` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_get_subbuffer_ptr` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_get_subbuffer_size` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_get_subbuffer_stride` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_init` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_init_ex` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_pointer_distance` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_reset` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_seek_read` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_seek_write` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_set_sample_rate` | transitive implementation | internal; not binding scope |
| `ma_pcm_rb_uninit` | transitive implementation | internal; not binding scope |
| `ma_pcm_s16_to_f32` | transitive implementation | internal; not binding scope |
| `ma_pcm_s16_to_s16` | transitive implementation | internal; not binding scope |
| `ma_pcm_s16_to_s24` | transitive implementation | internal; not binding scope |
| `ma_pcm_s16_to_s32` | transitive implementation | internal; not binding scope |
| `ma_pcm_s16_to_u8` | transitive implementation | internal; not binding scope |
| `ma_pcm_s24_to_f32` | transitive implementation | internal; not binding scope |
| `ma_pcm_s24_to_s16` | transitive implementation | internal; not binding scope |
| `ma_pcm_s24_to_s24` | transitive implementation | internal; not binding scope |
| `ma_pcm_s24_to_s32` | transitive implementation | internal; not binding scope |
| `ma_pcm_s24_to_u8` | transitive implementation | internal; not binding scope |
| `ma_pcm_s32_to_f32` | transitive implementation | internal; not binding scope |
| `ma_pcm_s32_to_s16` | transitive implementation | internal; not binding scope |
| `ma_pcm_s32_to_s24` | transitive implementation | internal; not binding scope |
| `ma_pcm_s32_to_s32` | transitive implementation | internal; not binding scope |
| `ma_pcm_s32_to_u8` | transitive implementation | internal; not binding scope |
| `ma_pcm_u8_to_f32` | transitive implementation | internal; not binding scope |
| `ma_pcm_u8_to_s16` | transitive implementation | internal; not binding scope |
| `ma_pcm_u8_to_s24` | transitive implementation | internal; not binding scope |
| `ma_pcm_u8_to_s32` | transitive implementation | internal; not binding scope |
| `ma_pcm_u8_to_u8` | transitive implementation | internal; not binding scope |
| `ma_peak2_config_init` | transitive implementation | internal; not binding scope |
| `ma_peak2_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_peak2_get_latency` | transitive implementation | internal; not binding scope |
| `ma_peak2_init` | transitive implementation | internal; not binding scope |
| `ma_peak2_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_peak2_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_peak2_reinit` | transitive implementation | internal; not binding scope |
| `ma_peak2_uninit` | transitive implementation | internal; not binding scope |
| `ma_peak_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_peak_node_init` | transitive implementation | internal; not binding scope |
| `ma_peak_node_reinit` | transitive implementation | internal; not binding scope |
| `ma_peak_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_config_init` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_init` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_set_amplitude` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_set_duty_cycle` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_set_frequency` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_set_sample_rate` | transitive implementation | internal; not binding scope |
| `ma_pulsewave_uninit` | transitive implementation | internal; not binding scope |
| `ma_rb_acquire_read` | transitive implementation | internal; not binding scope |
| `ma_rb_acquire_write` | transitive implementation | internal; not binding scope |
| `ma_rb_available_read` | transitive implementation | internal; not binding scope |
| `ma_rb_available_write` | transitive implementation | internal; not binding scope |
| `ma_rb_commit_read` | transitive implementation | internal; not binding scope |
| `ma_rb_commit_write` | transitive implementation | internal; not binding scope |
| `ma_rb_get_subbuffer_offset` | transitive implementation | internal; not binding scope |
| `ma_rb_get_subbuffer_ptr` | transitive implementation | internal; not binding scope |
| `ma_rb_get_subbuffer_size` | transitive implementation | internal; not binding scope |
| `ma_rb_get_subbuffer_stride` | transitive implementation | internal; not binding scope |
| `ma_rb_init` | transitive implementation | internal; not binding scope |
| `ma_rb_init_ex` | transitive implementation | internal; not binding scope |
| `ma_rb_pointer_distance` | transitive implementation | internal; not binding scope |
| `ma_rb_reset` | transitive implementation | internal; not binding scope |
| `ma_rb_seek_read` | transitive implementation | internal; not binding scope |
| `ma_rb_seek_write` | transitive implementation | internal; not binding scope |
| `ma_rb_uninit` | transitive implementation | internal; not binding scope |
| `ma_realloc` | transitive implementation | internal; not binding scope |
| `ma_resampler_config_init` | transitive implementation | internal; not binding scope |
| `ma_resampler_get_expected_output_frame_count` | transitive implementation | internal; not binding scope |
| `ma_resampler_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_resampler_get_input_latency` | transitive implementation | internal; not binding scope |
| `ma_resampler_get_output_latency` | transitive implementation | internal; not binding scope |
| `ma_resampler_get_required_input_frame_count` | transitive implementation | internal; not binding scope |
| `ma_resampler_init` | transitive implementation | internal; not binding scope |
| `ma_resampler_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_resampler_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resampler_reset` | transitive implementation | internal; not binding scope |
| `ma_resampler_set_rate` | transitive implementation | internal; not binding scope |
| `ma_resampler_set_rate_ratio` | transitive implementation | internal; not binding scope |
| `ma_resampler_uninit` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_config_init` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_get_available_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_init` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_init_copy` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_init_ex` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_init_w` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_is_looping` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_result` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_set_looping` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_buffer_uninit` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_config_init` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_get_available_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_init` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_init_copy` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_init_ex` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_init_w` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_is_looping` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_map` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_result` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_set_looping` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_uninit` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_source_unmap` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_get_available_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_init` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_init_ex` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_init_w` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_is_looping` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_result` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_set_looping` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_data_stream_uninit` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_get_log` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_init` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_next_job` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_pipeline_notifications_init` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_post_job` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_post_job_quit` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_process_job` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_process_next_job` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_register_decoded_data` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_register_decoded_data_w` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_register_encoded_data` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_register_encoded_data_w` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_register_file` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_register_file_w` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_uninit` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_unregister_data` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_unregister_data_w` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_unregister_file` | transitive implementation | internal; not binding scope |
| `ma_resource_manager_unregister_file_w` | transitive implementation | internal; not binding scope |
| `ma_result_description` | transitive implementation | internal; not binding scope |
| `ma_semaphore_init` | transitive implementation | internal; not binding scope |
| `ma_semaphore_release` | transitive implementation | internal; not binding scope |
| `ma_semaphore_uninit` | transitive implementation | internal; not binding scope |
| `ma_semaphore_wait` | transitive implementation | internal; not binding scope |
| `ma_silence_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_slot_allocator_alloc` | transitive implementation | internal; not binding scope |
| `ma_slot_allocator_config_init` | transitive implementation | internal; not binding scope |
| `ma_slot_allocator_free` | transitive implementation | internal; not binding scope |
| `ma_slot_allocator_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_slot_allocator_init` | transitive implementation | internal; not binding scope |
| `ma_slot_allocator_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_slot_allocator_uninit` | transitive implementation | internal; not binding scope |
| `ma_sound_at_end` | transitive implementation | internal; not binding scope |
| `ma_sound_config_init` | transitive implementation | internal; not binding scope |
| `ma_sound_config_init_2` | transitive implementation | internal; not binding scope |
| `ma_sound_get_attenuation_model` | transitive implementation | internal; not binding scope |
| `ma_sound_get_cone` | transitive implementation | internal; not binding scope |
| `ma_sound_get_current_fade_volume` | transitive implementation | internal; not binding scope |
| `ma_sound_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_get_cursor_in_seconds` | transitive implementation | internal; not binding scope |
| `ma_sound_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_sound_get_data_source` | transitive implementation | internal; not binding scope |
| `ma_sound_get_direction` | transitive implementation | internal; not binding scope |
| `ma_sound_get_direction_to_listener` | transitive implementation | internal; not binding scope |
| `ma_sound_get_directional_attenuation_factor` | transitive implementation | internal; not binding scope |
| `ma_sound_get_doppler_factor` | transitive implementation | internal; not binding scope |
| `ma_sound_get_engine` | transitive implementation | internal; not binding scope |
| `ma_sound_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_get_length_in_seconds` | transitive implementation | internal; not binding scope |
| `ma_sound_get_listener_index` | transitive implementation | internal; not binding scope |
| `ma_sound_get_max_distance` | transitive implementation | internal; not binding scope |
| `ma_sound_get_max_gain` | transitive implementation | internal; not binding scope |
| `ma_sound_get_min_distance` | transitive implementation | internal; not binding scope |
| `ma_sound_get_min_gain` | transitive implementation | internal; not binding scope |
| `ma_sound_get_pan` | transitive implementation | internal; not binding scope |
| `ma_sound_get_pan_mode` | transitive implementation | internal; not binding scope |
| `ma_sound_get_pinned_listener_index` | transitive implementation | internal; not binding scope |
| `ma_sound_get_pitch` | transitive implementation | internal; not binding scope |
| `ma_sound_get_position` | transitive implementation | internal; not binding scope |
| `ma_sound_get_positioning` | transitive implementation | internal; not binding scope |
| `ma_sound_get_rolloff` | transitive implementation | internal; not binding scope |
| `ma_sound_get_time_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_get_time_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_get_velocity` | transitive implementation | internal; not binding scope |
| `ma_sound_get_volume` | transitive implementation | internal; not binding scope |
| `ma_sound_group_config_init` | transitive implementation | internal; not binding scope |
| `ma_sound_group_config_init_2` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_attenuation_model` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_cone` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_current_fade_volume` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_direction` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_direction_to_listener` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_directional_attenuation_factor` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_doppler_factor` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_engine` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_listener_index` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_max_distance` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_max_gain` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_min_distance` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_min_gain` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_pan` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_pan_mode` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_pinned_listener_index` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_pitch` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_position` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_positioning` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_rolloff` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_time_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_velocity` | transitive implementation | internal; not binding scope |
| `ma_sound_group_get_volume` | transitive implementation | internal; not binding scope |
| `ma_sound_group_init` | transitive implementation | internal; not binding scope |
| `ma_sound_group_init_ex` | transitive implementation | internal; not binding scope |
| `ma_sound_group_is_playing` | transitive implementation | internal; not binding scope |
| `ma_sound_group_is_spatialization_enabled` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_attenuation_model` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_cone` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_direction` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_directional_attenuation_factor` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_doppler_factor` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_fade_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_fade_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_max_distance` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_max_gain` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_min_distance` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_min_gain` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_pan` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_pan_mode` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_pinned_listener_index` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_pitch` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_position` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_positioning` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_rolloff` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_spatialization_enabled` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_start_time_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_start_time_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_stop_time_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_stop_time_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_velocity` | transitive implementation | internal; not binding scope |
| `ma_sound_group_set_volume` | transitive implementation | internal; not binding scope |
| `ma_sound_group_start` | transitive implementation | internal; not binding scope |
| `ma_sound_group_stop` | transitive implementation | internal; not binding scope |
| `ma_sound_group_uninit` | transitive implementation | internal; not binding scope |
| `ma_sound_init_copy` | transitive implementation | internal; not binding scope |
| `ma_sound_init_ex` | transitive implementation | internal; not binding scope |
| `ma_sound_init_from_data_source` | transitive implementation | internal; not binding scope |
| `ma_sound_init_from_file` | transitive implementation | internal; not binding scope |
| `ma_sound_init_from_file_internal` | transitive implementation | internal; not binding scope |
| `ma_sound_init_from_file_w` | transitive implementation | internal; not binding scope |
| `ma_sound_is_looping` | transitive implementation | internal; not binding scope |
| `ma_sound_is_playing` | transitive implementation | internal; not binding scope |
| `ma_sound_is_spatialization_enabled` | transitive implementation | internal; not binding scope |
| `ma_sound_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_sound_seek_to_second` | transitive implementation | internal; not binding scope |
| `ma_sound_set_attenuation_model` | transitive implementation | internal; not binding scope |
| `ma_sound_set_cone` | transitive implementation | internal; not binding scope |
| `ma_sound_set_direction` | transitive implementation | internal; not binding scope |
| `ma_sound_set_directional_attenuation_factor` | transitive implementation | internal; not binding scope |
| `ma_sound_set_doppler_factor` | transitive implementation | internal; not binding scope |
| `ma_sound_set_end_callback` | transitive implementation | internal; not binding scope |
| `ma_sound_set_fade_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_set_fade_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_set_fade_start_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_set_fade_start_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_set_looping` | transitive implementation | internal; not binding scope |
| `ma_sound_set_max_distance` | transitive implementation | internal; not binding scope |
| `ma_sound_set_max_gain` | transitive implementation | internal; not binding scope |
| `ma_sound_set_min_distance` | transitive implementation | internal; not binding scope |
| `ma_sound_set_min_gain` | transitive implementation | internal; not binding scope |
| `ma_sound_set_pan` | transitive implementation | internal; not binding scope |
| `ma_sound_set_pan_mode` | transitive implementation | internal; not binding scope |
| `ma_sound_set_pinned_listener_index` | transitive implementation | internal; not binding scope |
| `ma_sound_set_pitch` | transitive implementation | internal; not binding scope |
| `ma_sound_set_position` | transitive implementation | internal; not binding scope |
| `ma_sound_set_positioning` | transitive implementation | internal; not binding scope |
| `ma_sound_set_rolloff` | transitive implementation | internal; not binding scope |
| `ma_sound_set_spatialization_enabled` | transitive implementation | internal; not binding scope |
| `ma_sound_set_start_time_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_set_start_time_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_set_stop_time_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_set_stop_time_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_set_stop_time_with_fade_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_set_stop_time_with_fade_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_set_velocity` | transitive implementation | internal; not binding scope |
| `ma_sound_set_volume` | transitive implementation | internal; not binding scope |
| `ma_sound_start` | transitive implementation | internal; not binding scope |
| `ma_sound_stop` | transitive implementation | internal; not binding scope |
| `ma_sound_stop_with_fade_in_milliseconds` | transitive implementation | internal; not binding scope |
| `ma_sound_stop_with_fade_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_sound_uninit` | transitive implementation | internal; not binding scope |
| `ma_spatializer_config_init` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_attenuation_model` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_cone` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_direction` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_directional_attenuation_factor` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_doppler_factor` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_input_channels` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_master_volume` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_max_distance` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_max_gain` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_min_distance` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_min_gain` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_output_channels` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_position` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_positioning` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_relative_position_and_direction` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_rolloff` | transitive implementation | internal; not binding scope |
| `ma_spatializer_get_velocity` | transitive implementation | internal; not binding scope |
| `ma_spatializer_init` | transitive implementation | internal; not binding scope |
| `ma_spatializer_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_config_init` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_get_channel_map` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_get_cone` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_get_direction` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_get_heap_size` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_get_position` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_get_speed_of_sound` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_get_velocity` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_get_world_up` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_init` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_init_preallocated` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_is_enabled` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_set_cone` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_set_direction` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_set_enabled` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_set_position` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_set_speed_of_sound` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_set_velocity` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_set_world_up` | transitive implementation | internal; not binding scope |
| `ma_spatializer_listener_uninit` | transitive implementation | internal; not binding scope |
| `ma_spatializer_process_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_attenuation_model` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_cone` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_direction` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_directional_attenuation_factor` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_doppler_factor` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_master_volume` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_max_distance` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_max_gain` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_min_distance` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_min_gain` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_position` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_positioning` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_rolloff` | transitive implementation | internal; not binding scope |
| `ma_spatializer_set_velocity` | transitive implementation | internal; not binding scope |
| `ma_spatializer_uninit` | transitive implementation | internal; not binding scope |
| `ma_spinlock_lock` | transitive implementation | internal; not binding scope |
| `ma_spinlock_lock_noyield` | transitive implementation | internal; not binding scope |
| `ma_spinlock_unlock` | transitive implementation | internal; not binding scope |
| `ma_splitter_node_config_init` | transitive implementation | internal; not binding scope |
| `ma_splitter_node_init` | transitive implementation | internal; not binding scope |
| `ma_splitter_node_uninit` | transitive implementation | internal; not binding scope |
| `ma_strappend` | transitive implementation | internal; not binding scope |
| `ma_strcat_s` | transitive implementation | internal; not binding scope |
| `ma_strcmp` | transitive implementation | internal; not binding scope |
| `ma_strcpy_s` | transitive implementation | internal; not binding scope |
| `ma_strncat_s` | transitive implementation | internal; not binding scope |
| `ma_strncpy_s` | transitive implementation | internal; not binding scope |
| `ma_vec3f_cross` | transitive implementation | internal; not binding scope |
| `ma_vec3f_dist` | transitive implementation | internal; not binding scope |
| `ma_vec3f_dot` | transitive implementation | internal; not binding scope |
| `ma_vec3f_init_3f` | transitive implementation | internal; not binding scope |
| `ma_vec3f_len` | transitive implementation | internal; not binding scope |
| `ma_vec3f_len2` | transitive implementation | internal; not binding scope |
| `ma_vec3f_neg` | transitive implementation | internal; not binding scope |
| `ma_vec3f_normalize` | transitive implementation | internal; not binding scope |
| `ma_vec3f_sub` | transitive implementation | internal; not binding scope |
| `ma_version` | transitive implementation | internal; not binding scope |
| `ma_version_string` | transitive implementation | internal; not binding scope |
| `ma_vfs_close` | transitive implementation | internal; not binding scope |
| `ma_vfs_info` | transitive implementation | internal; not binding scope |
| `ma_vfs_open` | transitive implementation | internal; not binding scope |
| `ma_vfs_open_and_read_file` | transitive implementation | internal; not binding scope |
| `ma_vfs_open_and_read_file_w` | transitive implementation | internal; not binding scope |
| `ma_vfs_open_w` | transitive implementation | internal; not binding scope |
| `ma_vfs_or_default_close` | transitive implementation | internal; not binding scope |
| `ma_vfs_or_default_info` | transitive implementation | internal; not binding scope |
| `ma_vfs_or_default_open` | transitive implementation | internal; not binding scope |
| `ma_vfs_or_default_open_w` | transitive implementation | internal; not binding scope |
| `ma_vfs_or_default_read` | transitive implementation | internal; not binding scope |
| `ma_vfs_or_default_seek` | transitive implementation | internal; not binding scope |
| `ma_vfs_or_default_tell` | transitive implementation | internal; not binding scope |
| `ma_vfs_or_default_write` | transitive implementation | internal; not binding scope |
| `ma_vfs_read` | transitive implementation | internal; not binding scope |
| `ma_vfs_seek` | transitive implementation | internal; not binding scope |
| `ma_vfs_tell` | transitive implementation | internal; not binding scope |
| `ma_vfs_write` | transitive implementation | internal; not binding scope |
| `ma_volume_db_to_linear` | transitive implementation | internal; not binding scope |
| `ma_volume_linear_to_db` | transitive implementation | internal; not binding scope |
| `ma_wav_get_cursor_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_wav_get_data_format` | transitive implementation | internal; not binding scope |
| `ma_wav_get_length_in_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_wav_init` | transitive implementation | internal; not binding scope |
| `ma_wav_init_file` | transitive implementation | internal; not binding scope |
| `ma_wav_init_file_w` | transitive implementation | internal; not binding scope |
| `ma_wav_init_memory` | transitive implementation | internal; not binding scope |
| `ma_wav_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_wav_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_wav_uninit` | transitive implementation | internal; not binding scope |
| `ma_waveform_config_init` | transitive implementation | internal; not binding scope |
| `ma_waveform_init` | transitive implementation | internal; not binding scope |
| `ma_waveform_read_pcm_frames` | transitive implementation | internal; not binding scope |
| `ma_waveform_seek_to_pcm_frame` | transitive implementation | internal; not binding scope |
| `ma_waveform_set_amplitude` | transitive implementation | internal; not binding scope |
| `ma_waveform_set_frequency` | transitive implementation | internal; not binding scope |
| `ma_waveform_set_sample_rate` | transitive implementation | internal; not binding scope |
| `ma_waveform_set_type` | transitive implementation | internal; not binding scope |
| `ma_waveform_uninit` | transitive implementation | internal; not binding scope |
| `ma_wcscpy_s` | transitive implementation | internal; not binding scope |
| `ma_wfopen` | transitive implementation | internal; not binding scope |
| `otYogaConfigCreate` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaConfigSetRoundsPositionsFromAbsoluteEdges` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaFormatLog` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeCalculateLayout` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeCopyStyle` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeCreate` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeForgetMeasurements` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeFree` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeGetComputedLayout` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeInsertChild` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeInvalidateMeasure` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeLayoutGetEdge` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeMarkDirty` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeMoveChild` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeRemoveAllChildren` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeRemoveChild` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeReset` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeSetFlag` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeSetMeasureFunc` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStorageBytes` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleGetBorder` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleGetEnum` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleGetFloat` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleGetValue` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleSetBorder` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleSetDimension` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleSetEnum` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleSetFloat` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleSetPositions` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `otYogaNodeStyleSetValue` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `ot_audio_create` | checked ABI v2 | ot_status |
| `ot_audio_destroy` | checked ABI v2 | ot_status |
| `ot_audio_load` | checked ABI v2 | ot_status |
| `ot_audio_mix` | checked ABI v2 | ot_status |
| `ot_audio_play` | checked ABI v2 | ot_status |
| `ot_audio_set_volume` | checked ABI v2 | ot_status |
| `ot_audio_start` | checked ABI v2 | ot_status |
| `ot_audio_stop` | checked ABI v2 | ot_status |
| `ot_audio_stop_voice` | checked ABI v2 | ot_status |
| `ot_buffer_acquire_lease` | checked ABI v2 | ot_status |
| `ot_buffer_color_matrix` | checked ABI v2 | ot_status |
| `ot_buffer_create` | checked ABI v2 | ot_status |
| `ot_buffer_destroy` | checked ABI v2 | ot_status |
| `ot_buffer_draw` | checked ABI v2 | ot_status |
| `ot_buffer_draw_editor_view` | checked ABI v2 | ot_status |
| `ot_buffer_draw_grayscale` | checked ABI v2 | ot_status |
| `ot_buffer_draw_grid` | checked ABI v2 | ot_status |
| `ot_buffer_draw_image` | checked ABI v2 | ot_status |
| `ot_buffer_draw_packed` | checked ABI v2 | ot_status |
| `ot_buffer_draw_scene_body` | checked ABI v2 | ot_status |
| `ot_buffer_draw_supersample` | checked ABI v2 | ot_status |
| `ot_buffer_draw_text_view` | checked ABI v2 | ot_status |
| `ot_buffer_draw_unicode` | checked ABI v2 | ot_status |
| `ot_buffer_lease_get_real_char_size` | checked ABI v2 | ot_status |
| `ot_buffer_lease_release` | checked ABI v2 | ot_status |
| `ot_buffer_lease_validate` | checked ABI v2 | ot_status |
| `ot_buffer_lease_write_resolved_chars` | checked ABI v2 | ot_status |
| `ot_buffer_resize` | checked ABI v2 | ot_status |
| `ot_buffer_stack` | checked ABI v2 | ot_status |
| `ot_clipboard_clear_operation_start` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_cancel` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_destroy` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_poll` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_result_data_copy` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_result_data_length` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_result_diagnostic_copy` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_result_diagnostic_length` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_result_error_code` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_result_mime_copy` | checked ABI v2 | uint8_t |
| `ot_clipboard_operation_result_mime_length` | checked ABI v2 | uint8_t |
| `ot_clipboard_read_operation_start` | checked ABI v2 | uint8_t |
| `ot_clipboard_service_begin_shutdown` | checked ABI v2 | uint8_t |
| `ot_clipboard_service_create` | checked ABI v2 | int32_t |
| `ot_clipboard_service_destroy` | checked ABI v2 | uint8_t |
| `ot_clipboard_service_drain` | checked ABI v2 | uint8_t |
| `ot_clipboard_service_poll_shutdown` | checked ABI v2 | uint8_t |
| `ot_clipboard_write_operation_start` | checked ABI v2 | uint8_t |
| `ot_context_abi_version` | checked ABI v2 | uint32_t |
| `ot_context_create` | checked ABI v2 | ot_status |
| `ot_context_destroy` | checked ABI v2 | ot_status |
| `ot_context_drain_diagnostics` | checked ABI v2 | ot_status |
| `ot_context_get_last_error` | checked ABI v2 | ot_status |
| `ot_context_get_link_url` | checked ABI v2 | ot_status |
| `ot_context_set_edit_event_callback` | checked ABI v2 | ot_status |
| `ot_edit_buffer_command` | checked ABI v2 | ot_status |
| `ot_edit_buffer_create` | checked ABI v2 | ot_status |
| `ot_edit_buffer_delete_range` | checked ABI v2 | ot_status |
| `ot_edit_buffer_destroy` | checked ABI v2 | ot_status |
| `ot_edit_buffer_get_highlights` | checked ABI v2 | ot_status |
| `ot_edit_buffer_get_info` | checked ABI v2 | ot_status |
| `ot_edit_buffer_get_position` | checked ABI v2 | ot_status |
| `ot_edit_buffer_get_range` | checked ABI v2 | ot_status |
| `ot_edit_buffer_get_text` | checked ABI v2 | ot_status |
| `ot_edit_buffer_highlight` | checked ABI v2 | ot_status |
| `ot_edit_buffer_history` | checked ABI v2 | ot_status |
| `ot_edit_buffer_insert_text` | checked ABI v2 | ot_status |
| `ot_edit_buffer_measure_text` | checked ABI v2 | ot_status |
| `ot_edit_buffer_set_cursor` | checked ABI v2 | ot_status |
| `ot_edit_buffer_set_defaults` | checked ABI v2 | ot_status |
| `ot_edit_buffer_set_syntax_style` | checked ABI v2 | ot_status |
| `ot_edit_buffer_set_tab_width` | checked ABI v2 | ot_status |
| `ot_edit_buffer_set_text` | checked ABI v2 | ot_status |
| `ot_edit_measure_text` | checked ABI v2 | ot_status |
| `ot_editor_view_command` | checked ABI v2 | ot_status |
| `ot_editor_view_create` | checked ABI v2 | ot_status |
| `ot_editor_view_destroy` | checked ABI v2 | ot_status |
| `ot_editor_view_get_info` | checked ABI v2 | ot_status |
| `ot_editor_view_get_lines` | checked ABI v2 | ot_status |
| `ot_editor_view_get_position` | checked ABI v2 | ot_status |
| `ot_editor_view_get_selected_text` | checked ABI v2 | ot_status |
| `ot_editor_view_get_selection` | checked ABI v2 | ot_status |
| `ot_editor_view_get_viewport` | checked ABI v2 | ot_status |
| `ot_editor_view_measure` | checked ABI v2 | ot_status |
| `ot_editor_view_replace_selection` | checked ABI v2 | ot_status |
| `ot_editor_view_select` | checked ABI v2 | ot_status |
| `ot_editor_view_set_placeholder` | checked ABI v2 | ot_status |
| `ot_editor_view_set_scroll_margin` | checked ABI v2 | ot_status |
| `ot_editor_view_set_tab_color` | checked ABI v2 | ot_status |
| `ot_editor_view_set_viewport` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_command` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_compose` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_create` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_cursor_get` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_destroy` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_drain_responses` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_encode_focus` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_encode_key` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_encode_mouse` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_encode_paste` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_get_selected_text` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_resize` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_scrollbar_get` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_set_selection` | checked ABI v2 | ot_status |
| `ot_embedded_terminal_write` | checked ABI v2 | ot_status |
| `ot_image_clone` | checked ABI v2 | ot_status |
| `ot_image_composite` | checked ABI v2 | ot_status |
| `ot_image_copy_pixels` | checked ABI v2 | ot_status |
| `ot_image_copy_png` | checked ABI v2 | ot_status |
| `ot_image_create_pixels` | checked ABI v2 | ot_status |
| `ot_image_decode` | checked ABI v2 | ot_status |
| `ot_image_destroy` | checked ABI v2 | ot_status |
| `ot_image_extend` | checked ABI v2 | ot_status |
| `ot_image_extract` | checked ABI v2 | ot_status |
| `ot_image_get_info` | checked ABI v2 | ot_status |
| `ot_image_inspect` | checked ABI v2 | ot_status |
| `ot_image_pixels_release` | checked ABI v2 | ot_status |
| `ot_image_resize` | checked ABI v2 | ot_status |
| `ot_image_retain` | checked ABI v2 | ot_status |
| `ot_image_take_pixels` | checked ABI v2 | ot_status |
| `ot_image_transform` | checked ABI v2 | ot_status |
| `ot_image_update_pixels` | checked ABI v2 | ot_status |
| `ot_scene_create_node` | checked ABI v2 | ot_status |
| `ot_scene_destroy_node` | checked ABI v2 | ot_status |
| `ot_scene_flush` | checked ABI v2 | ot_status |
| `ot_scene_frame_acquire_buffer_lease` | checked ABI v2 | ot_status |
| `ot_scene_frame_cancel` | checked ABI v2 | ot_status |
| `ot_scene_frame_commit` | checked ABI v2 | ot_status |
| `ot_scene_frame_copy_buffer` | checked ABI v2 | ot_status |
| `ot_scene_frame_draw_buffer` | checked ABI v2 | ot_status |
| `ot_scene_frame_get_paint_slots` | checked ABI v2 | ot_status |
| `ot_scene_frame_step_with_geometry` | checked ABI v2 | ot_status |
| `ot_scene_get_cursor_state` | checked ABI v2 | ot_status |
| `ot_scene_get_layout` | checked ABI v2 | ot_status |
| `ot_scene_get_scroll` | checked ABI v2 | ot_status |
| `ot_scene_get_selected_text` | checked ABI v2 | ot_status |
| `ot_scene_get_slider_thumb` | checked ABI v2 | ot_status |
| `ot_scene_get_stats` | checked ABI v2 | ot_status |
| `ot_scene_get_style` | checked ABI v2 | ot_status |
| `ot_scene_get_text` | checked ABI v2 | ot_status |
| `ot_scene_get_text_info` | checked ABI v2 | ot_status |
| `ot_scene_get_text_lines` | checked ABI v2 | ot_status |
| `ot_scene_get_text_selection` | checked ABI v2 | ot_status |
| `ot_scene_has_measure` | checked ABI v2 | ot_status |
| `ot_scene_hit_test` | checked ABI v2 | ot_status |
| `ot_scene_mark_dirty` | checked ABI v2 | ot_status |
| `ot_scene_measure_layout` | checked ABI v2 | ot_status |
| `ot_scene_move_node` | checked ABI v2 | ot_status |
| `ot_scene_paint` | checked ABI v2 | ot_status |
| `ot_scene_reaches_hooks` | checked ABI v2 | ot_status |
| `ot_scene_scroll_request` | checked ABI v2 | ot_status |
| `ot_scene_scroll_to` | checked ABI v2 | ot_status |
| `ot_scene_set_arrow` | checked ABI v2 | ot_status |
| `ot_scene_set_box_details` | checked ABI v2 | ot_status |
| `ot_scene_set_crop` | checked ABI v2 | ot_status |
| `ot_scene_set_debug_flags` | checked ABI v2 | ot_status |
| `ot_scene_set_editor_options` | checked ABI v2 | ot_status |
| `ot_scene_set_editor_view` | checked ABI v2 | ot_status |
| `ot_scene_set_focus` | checked ABI v2 | ot_status |
| `ot_scene_set_hooks` | checked ABI v2 | ot_status |
| `ot_scene_set_image` | checked ABI v2 | ot_status |
| `ot_scene_set_measure` | checked ABI v2 | ot_status |
| `ot_scene_set_paint` | checked ABI v2 | ot_status |
| `ot_scene_set_scroll` | checked ABI v2 | ot_status |
| `ot_scene_set_scroll_arrow` | checked ABI v2 | ot_status |
| `ot_scene_set_slider` | checked ABI v2 | ot_status |
| `ot_scene_set_style` | checked ABI v2 | ot_status |
| `ot_scene_set_styled_text` | checked ABI v2 | ot_status |
| `ot_scene_set_surface` | checked ABI v2 | ot_status |
| `ot_scene_set_text` | checked ABI v2 | ot_status |
| `ot_scene_set_text_options` | checked ABI v2 | ot_status |
| `ot_scene_set_text_selection` | checked ABI v2 | ot_status |
| `ot_scene_set_text_view` | checked ABI v2 | ot_status |
| `ot_scene_set_text_view_paint` | checked ABI v2 | ot_status |
| `ot_scene_set_video` | checked ABI v2 | ot_status |
| `ot_scene_set_viewport` | checked ABI v2 | ot_status |
| `ot_session_acquire_buffer_lease` | checked ABI v2 | ot_status |
| `ot_session_attach_renderer` | checked ABI v2 | ot_status |
| `ot_session_attach_renderer_with_env` | checked ABI v2 | ot_status |
| `ot_session_cancel` | checked ABI v2 | ot_status |
| `ot_session_cancel_kitty_image_transport` | checked ABI v2 | ot_status |
| `ot_session_clipboard` | checked ABI v2 | ot_status |
| `ot_session_close` | checked ABI v2 | ot_status |
| `ot_session_complete_output` | checked ABI v2 | ot_status |
| `ot_session_control` | checked ABI v2 | ot_status |
| `ot_session_create` | checked ABI v2 | ot_status |
| `ot_session_destroy` | checked ABI v2 | ot_status |
| `ot_session_drain_output` | checked ABI v2 | ot_status |
| `ot_session_drain_stdout` | checked ABI v2 | ot_status |
| `ot_session_draw_buffer` | checked ABI v2 | ot_status |
| `ot_session_drop_output` | checked ABI v2 | ot_status |
| `ot_session_dump_hit_grid` | checked ABI v2 | ot_status |
| `ot_session_get_capabilities` | checked ABI v2 | ot_status |
| `ot_session_get_kitty_image_transport` | checked ABI v2 | ot_status |
| `ot_session_get_link_id` | checked ABI v2 | ot_status |
| `ot_session_get_renderer_state` | checked ABI v2 | ot_status |
| `ot_session_get_state` | checked ABI v2 | ot_status |
| `ot_session_get_terminal_state` | checked ABI v2 | ot_status |
| `ot_session_get_write_limit` | checked ABI v2 | ot_status |
| `ot_session_input_expect` | checked ABI v2 | ot_status |
| `ot_session_input_feed` | checked ABI v2 | ot_status |
| `ot_session_input_reset` | checked ABI v2 | ot_status |
| `ot_session_notification` | checked ABI v2 | ot_status |
| `ot_session_poll_kitty_image_transport` | checked ABI v2 | ot_status |
| `ot_session_post_stdout` | checked ABI v2 | ot_status |
| `ot_session_process_kitty_image_reply` | checked ABI v2 | ot_status |
| `ot_session_pump` | checked ABI v2 | ot_status |
| `ot_session_pump_exit` | checked ABI v2 | ot_status |
| `ot_session_read_output` | checked ABI v2 | ot_status |
| `ot_session_render` | checked ABI v2 | ot_status |
| `ot_session_render_split` | checked ABI v2 | ot_status |
| `ot_session_resize_renderer` | checked ABI v2 | ot_status |
| `ot_session_resume` | checked ABI v2 | ot_status |
| `ot_session_set_debug_overlay` | checked ABI v2 | ot_status |
| `ot_session_set_image_resolution` | checked ABI v2 | ot_status |
| `ot_session_set_kitty_image_transport` | checked ABI v2 | ot_status |
| `ot_session_set_palette_state` | checked ABI v2 | ot_status |
| `ot_session_set_screen` | checked ABI v2 | ot_status |
| `ot_session_setup_terminal` | checked ABI v2 | ot_status |
| `ot_session_split_control` | checked ABI v2 | ot_status |
| `ot_session_start_kitty_file_probe` | checked ABI v2 | ot_status |
| `ot_session_suspend` | checked ABI v2 | ot_status |
| `ot_session_sync_detached` | checked ABI v2 | ot_status |
| `ot_session_update_memory_stats` | checked ABI v2 | ot_status |
| `ot_session_update_stats` | checked ABI v2 | ot_status |
| `ot_session_write` | checked ABI v2 | ot_status |
| `ot_syntax_style_create` | checked ABI v2 | ot_status |
| `ot_syntax_style_destroy` | checked ABI v2 | ot_status |
| `ot_syntax_style_get_count` | checked ABI v2 | ot_status |
| `ot_syntax_style_register` | checked ABI v2 | ot_status |
| `ot_syntax_style_resolve` | checked ABI v2 | ot_status |
| `ot_terminal_flush_input` | checked ABI v2 | ot_status |
| `ot_text_buffer_append` | checked ABI v2 | ot_status |
| `ot_text_buffer_clear` | checked ABI v2 | ot_status |
| `ot_text_buffer_create` | checked ABI v2 | ot_status |
| `ot_text_buffer_destroy` | checked ABI v2 | ot_status |
| `ot_text_buffer_get_highlights` | checked ABI v2 | ot_status |
| `ot_text_buffer_get_info` | checked ABI v2 | ot_status |
| `ot_text_buffer_get_range` | checked ABI v2 | ot_status |
| `ot_text_buffer_get_text` | checked ABI v2 | ot_status |
| `ot_text_buffer_highlight` | checked ABI v2 | ot_status |
| `ot_text_buffer_replace_styled_batch` | checked ABI v2 | ot_status |
| `ot_text_buffer_set_defaults` | checked ABI v2 | ot_status |
| `ot_text_buffer_set_styled_text` | checked ABI v2 | ot_status |
| `ot_text_buffer_set_syntax_style` | checked ABI v2 | ot_status |
| `ot_text_buffer_set_tab_width` | checked ABI v2 | ot_status |
| `ot_text_buffer_set_text` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_command` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_create` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_destroy` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_get_info` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_get_lines` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_get_selected_text` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_measure` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_select` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_set_tab_color` | checked ABI v2 | ot_status |
| `ot_text_buffer_view_set_viewport` | checked ABI v2 | ot_status |
| `ot_unicode_create` | checked ABI v2 | ot_status |
| `ot_unicode_destroy` | checked ABI v2 | ot_status |
| `ot_unicode_get` | checked ABI v2 | ot_status |
| `ot_video_get_error` | checked ABI v2 | ot_status |
| `ot_video_get_state` | checked ABI v2 | ot_status |
| `ot_video_open` | checked ABI v2 | ot_status |
| `ot_video_pause` | checked ABI v2 | ot_status |
| `ot_video_play` | checked ABI v2 | ot_status |
| `ot_video_seek` | checked ABI v2 | ot_status |
| `ot_video_set_av_sync_offset` | checked ABI v2 | ot_status |
| `ot_video_set_loop` | checked ABI v2 | ot_status |
| `ot_video_set_max_fps` | checked ABI v2 | ot_status |
| `ot_video_set_muted` | checked ABI v2 | ot_status |
| `ot_video_set_volume` | checked ABI v2 | ot_status |
| `setLogCallback` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamClose` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamCommit` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamCommitReserved` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamDrainSpans` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamGetStats` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamReleaseSpan` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamReserve` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamSetCallback` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamSetOptions` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `streamWrite` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigClearCallbacks` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigCreate` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigCreateChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigFree` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigFreeChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigGetErrata` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigGetPointScaleFactor` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigGetUseWebDefaults` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigIsExperimentalFeatureEnabled` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigIsExperimentalFeatureEnabledChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetCallbacks` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetErrata` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetErrataChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetExperimentalFeatureEnabled` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetExperimentalFeatureEnabledChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetPointScaleFactor` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetPointScaleFactorChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetUseWebDefaults` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaConfigSetUseWebDefaultsChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCalculateLayout` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCalculateLayoutChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCopyStyle` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCopyStyleChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCreate` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCreateForOpenTUI` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCreateForOpenTUIChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCreateWithConfig` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeCreateWithConfigChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeFree` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeFreeChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeFreeRecursive` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeFreeRecursiveChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetAlwaysFormsContainingBlock` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetAlwaysFormsContainingBlockChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetChild` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetChildChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetChildCount` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetComputedLayout` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetComputedLayoutChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetConfig` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetHasNewLayout` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetHasNewLayoutChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeGetParent` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeHasMeasureFunc` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeInsertChild` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeInsertChildChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeIsDirty` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeIsDirtyChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeIsReferenceBaseline` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeIsReferenceBaselineChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeLayoutGetEdge` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeLayoutGetEdgeChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeMarkDirty` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeMarkDirtyChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeMoveChildChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeRemoveAllChildren` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeRemoveAllChildrenChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeRemoveChild` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeRemoveChildChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeReset` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeResetChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetAlwaysFormsContainingBlock` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetAlwaysFormsContainingBlockChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetDirtiedFunc` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetDirtiedFuncChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetHasNewLayout` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetHasNewLayoutChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetIsReferenceBaseline` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetIsReferenceBaselineChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetMeasureFunc` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeSetMeasureFuncChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleGetBorder` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleGetBorderChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleGetEnum` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleGetEnumChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleGetFloat` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleGetFloatChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleGetValue` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleGetValueChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetBorder` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetBorderChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetDimensionChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetEnum` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetEnumChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetFloat` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetFloatChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetPositionsChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetValue` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeStyleSetValueChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeUnsetDirtiedFunc` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeUnsetDirtiedFuncChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeUnsetMeasureFunc` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaNodeUnsetMeasureFuncChecked` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
| `yogaStoreMeasureResult` | OpenTUI legacy / standalone | outside opentui.h; separate signature/ownership audit required |
