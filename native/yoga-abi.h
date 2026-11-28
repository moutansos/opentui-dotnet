/* Reviewed standalone metadata for d4a2af24, NOT part of Context ABI v2.
 * All yoga* entrypoints below are Zig Config/CallbackContext-aware wrappers.
 * Never replace these with the similarly named raw otYogaConfigCreate API.
 * Source declarations and source hashes are audited by yoga-policy.json.
 */
#include <stdint.h>
typedef struct YGConfig ot_yoga_config;
typedef struct YGNode ot_yoga_node;
typedef struct ot_yoga_layout {
    float left, top, right, bottom, width, height;
} ot_yoga_layout;
typedef void (*ot_yoga_measure_callback)(void*, float, uint32_t, float, uint32_t);
typedef void (*ot_yoga_dirtied_callback)(void*);
#define OT_YOGA_LAYOUT_EDGE_MARGIN UINT32_C(0)
#define OT_YOGA_LAYOUT_EDGE_PADDING UINT32_C(1)
#define OT_YOGA_LAYOUT_EDGE_BORDER UINT32_C(2)

uint32_t yogaConfigCreateChecked(ot_yoga_config**);
uint32_t yogaConfigFreeChecked(ot_yoga_config*);
uint32_t yogaConfigSetUseWebDefaultsChecked(ot_yoga_config*, uint32_t);
uint8_t yogaConfigGetUseWebDefaults(const ot_yoga_config*);
uint32_t yogaConfigSetPointScaleFactorChecked(ot_yoga_config*, float);
float yogaConfigGetPointScaleFactor(const ot_yoga_config*);
uint32_t yogaConfigSetErrataChecked(ot_yoga_config*, uint32_t);
uint32_t yogaConfigGetErrata(const ot_yoga_config*);
uint32_t yogaConfigSetExperimentalFeatureEnabledChecked(ot_yoga_config*, uint32_t, uint32_t);
uint32_t yogaConfigIsExperimentalFeatureEnabledChecked(const ot_yoga_config*, uint32_t, uint32_t*);
uint8_t yogaConfigSetCallbacks(const ot_yoga_config*, ot_yoga_measure_callback, ot_yoga_dirtied_callback);
uint8_t yogaConfigClearCallbacks(const ot_yoga_config*, ot_yoga_measure_callback);
void yogaStoreMeasureResult(const ot_yoga_config*, float, float);
void otYogaConfigSetRoundsPositionsFromAbsoluteEdges(ot_yoga_config*, uint32_t);

uint32_t yogaNodeCreateWithConfigChecked(const ot_yoga_config*, ot_yoga_node**);
uint32_t yogaNodeFreeChecked(ot_yoga_node*);
uint32_t yogaNodeFreeRecursiveChecked(ot_yoga_node*);
uint32_t yogaNodeResetChecked(ot_yoga_node*);
uint32_t yogaNodeCopyStyleChecked(ot_yoga_node*, const ot_yoga_node*);
uint32_t yogaNodeInsertChildChecked(ot_yoga_node*, ot_yoga_node*, uint32_t);
uint32_t yogaNodeMoveChildChecked(ot_yoga_node*, ot_yoga_node*, uint32_t);
uint32_t yogaNodeRemoveChildChecked(ot_yoga_node*, ot_yoga_node*);
uint32_t yogaNodeRemoveAllChildrenChecked(ot_yoga_node*);
uint32_t yogaNodeGetChildChecked(ot_yoga_node*, uint32_t, ot_yoga_node**);
uint32_t yogaNodeGetChildCount(const ot_yoga_node*);
ot_yoga_node* yogaNodeGetParent(ot_yoga_node*);
const ot_yoga_config* yogaNodeGetConfig(ot_yoga_node*);
uint32_t yogaNodeCalculateLayoutChecked(ot_yoga_node*, float, float, uint32_t);
uint32_t yogaNodeIsDirtyChecked(const ot_yoga_node*, uint32_t*);
uint32_t yogaNodeMarkDirtyChecked(ot_yoga_node*);
uint32_t yogaNodeGetHasNewLayoutChecked(const ot_yoga_node*, uint32_t*);
uint32_t yogaNodeSetHasNewLayoutChecked(ot_yoga_node*, uint32_t);
uint32_t yogaNodeSetIsReferenceBaselineChecked(ot_yoga_node*, uint32_t);
uint32_t yogaNodeIsReferenceBaselineChecked(const ot_yoga_node*, uint32_t*);
uint32_t yogaNodeSetAlwaysFormsContainingBlockChecked(ot_yoga_node*, uint32_t);
uint32_t yogaNodeGetAlwaysFormsContainingBlockChecked(const ot_yoga_node*, uint32_t*);
uint32_t yogaNodeGetComputedLayoutChecked(const ot_yoga_node*, ot_yoga_layout*);
uint32_t yogaNodeLayoutGetEdgeChecked(const ot_yoga_node*, uint32_t, uint32_t, float*);
uint32_t yogaNodeStyleSetEnumChecked(ot_yoga_node*, uint32_t, uint32_t);
uint32_t yogaNodeStyleGetEnumChecked(const ot_yoga_node*, uint32_t, uint32_t*);
uint32_t yogaNodeStyleSetFloatChecked(ot_yoga_node*, uint32_t, float);
uint32_t yogaNodeStyleGetFloatChecked(const ot_yoga_node*, uint32_t, float*);
uint32_t yogaNodeStyleSetBorderChecked(ot_yoga_node*, uint32_t, float);
uint32_t yogaNodeStyleGetBorderChecked(const ot_yoga_node*, uint32_t, float*);
uint32_t yogaNodeStyleSetValueChecked(ot_yoga_node*, uint32_t, uint32_t, uint32_t, float);
uint32_t yogaNodeStyleSetDimensionChecked(ot_yoga_node*, uint32_t, uint32_t, float, uint32_t);
uint32_t yogaNodeStyleSetPositionsChecked(ot_yoga_node*, uint32_t, const uint32_t*, const float*);
uint32_t yogaNodeStyleGetValueChecked(const ot_yoga_node*, uint32_t, uint32_t, uint64_t*);
uint32_t yogaNodeSetMeasureFuncChecked(ot_yoga_node*, uint32_t);
uint32_t yogaNodeUnsetMeasureFuncChecked(ot_yoga_node*);
uint32_t yogaNodeSetDirtiedFuncChecked(ot_yoga_node*, uint32_t);
uint32_t yogaNodeUnsetDirtiedFuncChecked(ot_yoga_node*);
