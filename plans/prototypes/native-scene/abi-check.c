/* Assert the exact subset hand-declared by this throwaway C# experiment. */
#include <stddef.h>
#include "opentui.h"

_Static_assert(OT_CONTEXT_ABI_VERSION == 2, "ABI version");
_Static_assert(sizeof(void *) == 8, "64-bit experiment only");
_Static_assert(sizeof(ot_handle) == 16, "handle");
_Static_assert(sizeof(ot_context_options) == 32, "context options");
_Static_assert(sizeof(ot_session_options) == 32, "session options");
_Static_assert(sizeof(ot_session_renderer_options) == 24, "renderer options");
_Static_assert(sizeof(ot_scene_paint_options) == 80, "paint options");
_Static_assert(offsetof(ot_scene_paint_options, background) == 40, "paint colors");
_Static_assert(sizeof(ot_scene_frame_request) == 112, "frame ticket");
_Static_assert(offsetof(ot_scene_frame_request, frame_id) == 56, "frame identity");
_Static_assert(sizeof(ot_buffer_lease_snapshot) == 80, "lease");
_Static_assert(offsetof(ot_buffer_lease_snapshot, char_ptr) == 40, "lease addresses");
_Static_assert(sizeof(ot_output_ticket) == 32, "output ticket");
