#define _GNU_SOURCE
#include <malloc.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "opentui.h"

#if !defined(__linux__) || !defined(__x86_64__) || !defined(__GLIBC__)
#error This probe covers only the locked Linux x64 glibc build.
#endif

_Static_assert(OT_CONTEXT_ABI_VERSION == 2, "Reaudit the allocation probe for a new ABI");

enum { retained_growth = 3, budget = 8 * 1024, warmup = 256, batch = 1000, iterations = 100000 };
enum replacement { plain, zero_chunks, empty_chunk };
static const char *const paths[] = {"plain", "zero-chunks", "empty-chunk"};

#ifdef RETAIN_FREE
// Control only: leave actual allocations from these checked calls live in glibc.
// Zig's ArenaAllocator deinit calls its backing CAllocator's free, as do some
// transient allocations. Deliberately retaining both here needs no private Zig
// layouts or patched libopentui. The normal executable has no interposer.
static int retain;
static size_t withheld;
extern void __libc_free(void *);
void free(void *ptr) {
    if (retain && ptr != NULL) {
        ++withheld;
        return; // Only this short-lived control process owns these allocations.
    }
    __libc_free(ptr);
}
#endif

static void require(int condition, const char *message) {
    if (!condition) {
        fprintf(stderr, "%s\n", message);
        exit(EXIT_FAILURE);
    }
}

static void check(ot_status status, const char *call) {
    if (status != OT_OK) {
        fprintf(stderr, "%s failed: %u\n", call, (unsigned)status);
        exit(EXIT_FAILURE);
    }
}

#define CHECK(call) check((call), #call)
#define ABI_RECORD(type) .struct_size = sizeof(type), .abi_version = OT_CONTEXT_ABI_VERSION

static void replace(ot_context *ctx, const ot_handle *text, enum replacement path) {
    static const ot_styled_text_chunk chunk = { ABI_RECORD(ot_styled_text_chunk) };
    switch (path) {
        case plain:
            CHECK(ot_text_buffer_set_text(ctx, text, NULL, 0));
            CHECK(ot_text_buffer_highlight(ctx, text, OT_EDIT_HIGHLIGHT_CLEAR_ALL, 0, NULL));
            break;
        case zero_chunks:
            CHECK(ot_text_buffer_set_styled_text(ctx, text, NULL, 0, NULL, 0, NULL, 0));
            break;
        case empty_chunk:
            CHECK(ot_text_buffer_set_styled_text(ctx, text, NULL, 0, &chunk, 1, NULL, 0));
            break;
    }
}

static uint32_t live_view_width(ot_context *ctx, const ot_handle *view) {
    ot_editor_measure info = { ABI_RECORD(ot_editor_measure) };
    CHECK(ot_text_buffer_view_get_lines(ctx, view, 1, 0, NULL, 0, &info));
    return info.width_cols_max;
}

static size_t growth(size_t before, size_t after) {
    return after > before ? after - before : 0;
}

int main(int argc, char **argv) {
    require(argc == 2, "Expected plain, zero-chunks, or empty-chunk");
    enum replacement path = plain;
    while (path <= empty_chunk && strcmp(paths[path], argv[1]) != 0) ++path;
    require(path <= empty_chunk, "Unknown empty replacement path");
    require(ot_context_abi_version() == OT_CONTEXT_ABI_VERSION, "Expected runtime Context ABI 2");

    const ot_context_options options = {
        ABI_RECORD(ot_context_options), .object_capacity = 128, .render_cells_max = 1000000,
    };
    const ot_edit_buffer_options document = { ABI_RECORD(ot_edit_buffer_options) };
    ot_context *ctx = NULL;
    ot_handle text, view;
    CHECK(ot_context_create(&options, &ctx));
    CHECK(ot_text_buffer_create(ctx, &document, &text));
    CHECK(ot_text_buffer_view_create(ctx, &text, &view));
    CHECK(ot_text_buffer_set_text(ctx, &text, (const uint8_t *)"seed", 4));
    require(live_view_width(ctx, &view) == 4, "Seeded live view did not see the text");
    for (int i = 0; i < warmup; ++i) replace(ctx, &text, path);
    require(live_view_width(ctx, &view) == 0, "Replacement did not empty the live view");

    // Compare current in-use heap and malloc-managed mappings independently:
    // a drop in one must not hide growth in the other. No I/O, GC, or trimming
    // between samples. Both the Context and its view stay alive while sampling.
    const struct mallinfo2 before = mallinfo2();
    size_t peak = 0;
    for (int i = batch; i <= iterations; i += batch) {
#ifdef RETAIN_FREE
        retain = 1;
#endif
        for (int j = 0; j < batch; ++j) replace(ctx, &text, path);
#ifdef RETAIN_FREE
        retain = 0;
        require(withheld != 0, "Control did not intercept any native frees");
#endif
        const struct mallinfo2 now = mallinfo2();
        const size_t heap = growth(before.uordblks, now.uordblks);
        const size_t mapped = growth(before.hblkhd, now.hblkhd);
        if (heap + mapped > budget) {
            fprintf(stderr, "%s: retained allocation growth after %d calls: heap +%zu, mapped +%zu bytes (budget %d)\n",
                    paths[path], i, heap, mapped, budget);
            return retained_growth;
        }
        if (heap + mapped > peak) peak = heap + mapped;
    }

    require(live_view_width(ctx, &view) == 0, "Live view failed after stress");
    CHECK(ot_text_buffer_view_destroy(ctx, &view));
    CHECK(ot_text_buffer_destroy(ctx, &text));
    CHECK(ot_context_destroy(ctx));
    printf("%s: %d empty replacements; peak retained growth %zu bytes (budget %d)\n",
           paths[path], iterations, peak, budget);
    return EXIT_SUCCESS;
}
