using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

internal static unsafe class Program
{
    private static ExceptionDispatchInfo? callbackFailure;
    private static ot_handle expectedEdit, expectedMeasure;
    private static int ownerThread, editCalls, measureCalls, yogaCalls, dirtiedCalls;
    private static uint editEvents;
    private static bool failCallback;
    private static MemoryStream delivered = new();
    private static ot_yoga_config* yogaConfig;

    private static int Main(string[] args)
    {
        try
        {
            if (args.Contains("--cleanup-self-test")) { VerifyCleanupFailures(); return 0; }
            NativeLoad load = NativeRuntime.EnsureLoaded();
            if (args.Contains("--load-only"))
            {
                Console.WriteLine($"Loaded pinned {load.Version}, ABI {Native.ot_context_abi_version()}");
                return 0;
            }
            GeneratedLayoutChecks.Verify();
            VerifyCleanupFailures();
            Check(Native.ot_context_abi_version() == OT_CONTEXT_ABI_VERSION, "generated scalar import");
            ExceptionDispatchInfo? failure = null;
            Thread owner = new(() =>
            {
                try { ownerThread = Environment.CurrentManagedThreadId; VerifyContext(); VerifyYoga(); }
                catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            }) { Name = "OpenTUI ABI verifier owner" };
            owner.Start(); owner.Join(); failure?.Throw();
            Console.WriteLine("ABI verified: all 94 header records + standalone Yoga layout; scalar, record in/out, leases, draw headers, edit/measure/writer/Yoga callbacks and exception boundaries; deterministic owner-thread cleanup.");
            return 0;
        }
        catch (Exception error)
        {
            // Negative fixtures are separately compiled executables embedding a
            // test-only lock; production has no manifest/hash override. A fixture
            // destructor proves Free ran BEFORE this managed failure boundary.
            if (Environment.GetEnvironmentVariable("ABI_VERIFIER_UNLOAD_MARKER") is string marker)
            {
                if (!File.Exists(marker)) { Console.Error.WriteLine("Rejected module was not freed before reporting failure"); return 2; }
                Console.Error.WriteLine("Failed initialization released module before reporting error");
            }
            Console.Error.WriteLine(error); return 1;
        }
    }

    private static void VerifyContext()
    {
        ot_context* context = null;
        ot_handle buffer = default, edit = default, session = default;
        List<Exception> failures = new();
        try
        {
            ot_context_options options = ot_context_options.Init();
            options.object_capacity = 128; options.render_cells_max = 1024;
            Ok(Native.ot_context_create(&options, &context), "context create");
            ot_buffer_options bufferOptions = ot_buffer_options.Init();
            bufferOptions.width = 3; bufferOptions.height = 2; bufferOptions.width_method = OT_WIDTH_METHOD_UNICODE;
            Ok(Native.ot_buffer_create(context, &bufferOptions, &buffer), "buffer create record in/out");
            ot_buffer_draw_clear clear = ot_buffer_draw_clear.Init();
            clear.header.operation = OT_BUFFER_DRAW_CLEAR;
            clear.background[0] = 17; clear.background[1] = 23; clear.background[2] = 31; clear.background[3] = 255;
            Check(clear.header.struct_size == sizeof(ot_buffer_draw_clear), "complete draw record size");
            Ok(Native.ot_buffer_draw(context, &buffer, null, &clear.header, null, null, 0, null, 0), "draw clear embedded header");
            ot_buffer_lease_snapshot lease = ot_buffer_lease_snapshot.Init();
            Ok(Native.ot_buffer_acquire_lease(context, &buffer, &lease), "buffer lease record out");
            ot_context* leaseContext = context;
            ot_buffer_lease_snapshot leaseSnapshot = lease;
            WithCleanup(() =>
            {
                ot_handle value = leaseSnapshot.lease;
                Check(leaseSnapshot.width == 3 && leaseSnapshot.height == 2 && leaseSnapshot.char_ptr != 0 && leaseSnapshot.bg_ptr != 0, "lease shape");
                Check(((uint*)(nuint)leaseSnapshot.char_ptr)[0] == ' ' && ((ushort*)(nuint)leaseSnapshot.bg_ptr)[0] == 17 && ((ushort*)(nuint)leaseSnapshot.bg_ptr)[3] == 255, "real native cell/color planes");
                Ok(Native.ot_buffer_lease_validate(leaseContext, &value), "lease validate");
                Check(Native.ot_context_destroy(leaseContext) == OT_CONTEXT_BUSY, "lease blocks Context destruction");
            }, () =>
            {
                ot_handle value = leaseSnapshot.lease;
                Ok(Native.ot_buffer_lease_release(leaseContext, &value), "lease release");
            });

            Ok(Native.ot_context_set_edit_event_callback(context, &Edit), "set retained edit observer");
            ot_edit_buffer_options editOptions = ot_edit_buffer_options.Init();
            editOptions.width_method = OT_WIDTH_METHOD_UNICODE;
            Ok(Native.ot_edit_buffer_create(context, &editOptions, &edit), "editor create");
            expectedEdit = edit;
            ReadOnlySpan<byte> text = "abi-é"u8;
            fixed (byte* bytes = text) Ok(Native.ot_edit_buffer_set_text(context, &edit, bytes, (uint)text.Length, 0), "editor set text");
            ReportCallbackFailure();
            Check(editCalls > 0 && (editEvents & OT_EDIT_CONTENT_CHANGED) != 0, "observer event and identity");
            ot_edit_buffer_info info = ot_edit_buffer_info.Init();
            Ok(Native.ot_edit_buffer_get_info(context, &edit, &info), "editor record out");
            Check(info.byte_count == text.Length, "editor UTF-8 byte count");
            failCallback = true;
            fixed (byte* bytes = "x"u8) Ok(Native.ot_edit_buffer_insert_text(context, &edit, bytes, 1), "editor callback exception containment");
            ExpectCallbackFailure(); failCallback = false;
            Ok(Native.ot_context_set_edit_event_callback(context, null), "clear observer");
            int before = editCalls;
            fixed (byte* bytes = "y"u8) Ok(Native.ot_edit_buffer_insert_text(context, &edit, bytes, 1), "edit after clear");
            Check(editCalls == before, "observer no longer retained");

            ot_session_options sessionOptions = ot_session_options.Init();
            sessionOptions.chunk_size = 256; sessionOptions.span_capacity = 32; sessionOptions.max_bytes = 8192;
            Ok(Native.ot_session_create(context, &sessionOptions, &session), "session create");
            ReadOnlySpan<byte> output = "native-output-λ\n"u8;
            fixed (byte* bytes = output) Ok(Native.ot_session_write(context, &session, bytes, (uint)output.Length), "memory output write");
            delivered.SetLength(0);
            for (int turn = 0; turn < 32 && delivered.Length < output.Length; turn++)
            {
                uint written = 0;
                Ok(Native.ot_session_drain_output(context, &session, 64, &written, (void*)0x84, &Write), "partial writer drain");
                ReportCallbackFailure(); Check(written is > 0 and <= 3, "writer actual partial delivery");
            }
            Check(delivered.ToArray().AsSpan().SequenceEqual(output), "writer exact byte order/no replay");

            ot_session_renderer_options renderer = ot_session_renderer_options.Init();
            renderer.width = 8; renderer.height = 6;
            Ok(Native.ot_session_attach_renderer(context, &session, &renderer), "renderer attach");
            ot_handle root = default, leaf = default;
            Ok(Native.ot_scene_create_node(context, &session, OT_SCENE_ROOT, 1, &root), "scene root");
            Ok(Native.ot_scene_create_node(context, &session, OT_SCENE_CUSTOM, 2, &leaf), "custom leaf");
            expectedMeasure = leaf;
            Ok(Native.ot_scene_set_style(context, &root, OT_STYLE_ENUM, OT_STYLE_ENUM_ALIGN_ITEMS, OT_EDGE_NONE, OT_UNIT_UNDEFINED, OT_ALIGN_FLEX_START, 0), "root align");
            Ok(Native.ot_scene_move_node(context, &leaf, &root, 0), "attach leaf");
            Ok(Native.ot_scene_set_measure(context, &leaf, &Measure), "retained measurement");
            GC.Collect(); GC.WaitForPendingFinalizers();
            Ok(Native.ot_scene_measure_layout(context, &session, &root), "native measurement solve");
            ReportCallbackFailure(); Check(measureCalls > 0, "measurement invoked");
            ot_scene_layout layout = ot_scene_layout.Init();
            Ok(Native.ot_scene_get_layout(context, &leaf, OT_LAYOUT_YOGA, &layout), "native geometry");
            Check(layout.width == 3 && layout.height == 2, "measurement determines native geometry");
            failCallback = true;
            Ok(Native.ot_scene_set_measure(context, &leaf, &Measure), "invalidate provider");
            Ok(Native.ot_scene_measure_layout(context, &session, &root), "measure exception safe fallback");
            ExpectCallbackFailure(); failCallback = false;
            Ok(Native.ot_scene_set_measure(context, &leaf, null), "clear provider");
            uint hasMeasure = 1;
            Ok(Native.ot_scene_has_measure(context, &leaf, &hasMeasure), "query cleared provider");
            Check(hasMeasure == 0, "measure provider cleared");

            fixed (byte* bytes = "failure"u8) Ok(Native.ot_session_write(context, &session, bytes, 7), "failure output write");
            failCallback = true;
            uint failedWritten = 123;
            Check(Native.ot_session_drain_output(context, &session, 64, &failedWritten, (void*)0x84, &Write) == OT_OUTPUT_FAILED && failedWritten == 123, "writer -1 fails transport without changing output");
            ExpectCallbackFailure(); failCallback = false;
        }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            failCallback = false;
            if (context != null)
            {
                ot_context* cleanupContext = context;
                ot_handle cleanupSession = session, cleanupEdit = edit, cleanupBuffer = buffer;
                Cleanup(() => Native.ot_context_set_edit_event_callback(cleanupContext, null), "clear observer", failures);
                if (session.context_id != 0)
                {
                    Cleanup(() => { ot_handle value = cleanupSession; return Native.ot_session_cancel(cleanupContext, &value); }, "cancel session", failures);
                    Cleanup(() => { ot_handle value = cleanupSession; return Native.ot_session_destroy(cleanupContext, &value); }, "destroy session/nodes", failures);
                }
                if (edit.context_id != 0) Cleanup(() => { ot_handle value = cleanupEdit; return Native.ot_edit_buffer_destroy(cleanupContext, &value); }, "destroy editor", failures);
                if (buffer.context_id != 0) Cleanup(() => { ot_handle value = cleanupBuffer; return Native.ot_buffer_destroy(cleanupContext, &value); }, "destroy buffer", failures);
                Cleanup(() => Native.ot_context_destroy(cleanupContext), "destroy context on owner", failures);
            }
        }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    private static void VerifyYoga()
    {
        ot_yoga_config* config = null;
        ot_yoga_node* node = null;
        bool callbacksInstalled = false;
        List<Exception> failures = new();
        try
        {
            YogaOk(Native.yogaConfigCreateChecked(&config), "config create"); yogaConfig = config;
            YogaOk(Native.yogaConfigSetUseWebDefaultsChecked(config, 1), "config set bool as u32");
            Check(Native.yogaConfigGetUseWebDefaults(config) == 1, "Zig bool result is u8");
            YogaOk(Native.yogaConfigSetUseWebDefaultsChecked(config, 0), "config restore defaults");
            YogaOk(Native.yogaConfigSetPointScaleFactorChecked(config, 0), "fractional layout");
            Check(Native.yogaConfigSetCallbacks(config, &YogaMeasure, &YogaDirtied) == 1, "config-local callbacks");
            callbacksInstalled = true;
            YogaOk(Native.yogaNodeCreateWithConfigChecked(config, &node), "owned node");
            Check(Native.yogaConfigFreeChecked(config) == OT_YOGA_BUSY, "config busy with live nodes");
            YogaOk(Native.yogaNodeSetMeasureFuncChecked(node, 1), "enable measure");
            YogaOk(Native.yogaNodeSetDirtiedFuncChecked(node, 1), "enable dirtied callback");
            YogaOk(Native.yogaNodeCalculateLayoutChecked(node, float.NaN, float.NaN, OT_DIRECTION_LTR), "standalone solve");
            ReportCallbackFailure(); Check(yogaCalls > 0, "standalone callback invoked");
            ot_yoga_layout layout = default;
            YogaOk(Native.yogaNodeGetComputedLayoutChecked(node, &layout), "layout record");
            Check(layout.width == 4.5f && layout.height == 2.25f, "config-specific measure result protocol");
            YogaOk(Native.yogaNodeMarkDirtyChecked(node), "invalidate measured leaf");
            Check(dirtiedCalls > 0, "dirtied callback");
            failCallback = true;
            YogaOk(Native.yogaNodeCalculateLayoutChecked(node, float.NaN, float.NaN, OT_DIRECTION_LTR), "standalone callback fallback");
            ExpectCallbackFailure(); failCallback = false;
            failCallback = true;
            YogaOk(Native.yogaNodeMarkDirtyChecked(node), "dirty callback exception containment");
            ExpectCallbackFailure(); failCallback = false;
            YogaOk(Native.yogaNodeUnsetMeasureFuncChecked(node), "unset measurement");
            YogaOk(Native.yogaNodeStyleSetBorderChecked(node, OT_EDGE_LEFT, 0.5f), "fractional standalone border");
            YogaOk(Native.yogaNodeStyleSetValueChecked(node, OT_STYLE_VALUE_PADDING, OT_EDGE_LEFT, OT_UNIT_POINT, 1.25f), "standalone padding");
            YogaOk(Native.yogaNodeStyleSetValueChecked(node, OT_STYLE_VALUE_WIDTH, OT_EDGE_NONE, OT_UNIT_POINT, 8), "styled standalone root width");
            YogaOk(Native.yogaNodeStyleSetValueChecked(node, OT_STYLE_VALUE_HEIGHT, OT_EDGE_NONE, OT_UNIT_POINT, 5), "styled standalone root height");
            YogaOk(Native.yogaNodeCalculateLayoutChecked(node, float.NaN, float.NaN, OT_DIRECTION_LTR), "styled standalone solve");
            YogaOk(Native.yogaNodeGetComputedLayoutChecked(node, &layout), "styled root geometry");
            float padding = 0, border = 0;
            YogaOk(Native.yogaNodeLayoutGetEdgeChecked(node, OT_YOGA_LAYOUT_EDGE_PADDING, OT_EDGE_LEFT, &padding), "computed padding");
            YogaOk(Native.yogaNodeLayoutGetEdgeChecked(node, OT_YOGA_LAYOUT_EDGE_BORDER, OT_EDGE_LEFT, &border), "computed border");
            Check(layout.width == 8 && layout.height == 5 && padding == 1.25f && border == 0.5f, "standalone fractional geometry, not scene restrictions");
            Check(Native.yogaConfigClearCallbacks(config, &YogaMeasure) == 1, "clear correct callback identity");
            callbacksInstalled = false;
        }
        catch (Exception error) { failures.Add(error); }
        finally
        {
            failCallback = false;
            if (node != null) try { YogaOk(Native.yogaNodeFreeChecked(node), "node free"); } catch (Exception e) { failures.Add(e); }
            if (config != null)
            {
                if (callbacksInstalled) try { Check(Native.yogaConfigClearCallbacks(config, &YogaMeasure) == 1, "clear callbacks during teardown"); } catch (Exception e) { failures.Add(e); }
                try { YogaOk(Native.yogaConfigFreeChecked(config), "config free"); } catch (Exception e) { failures.Add(e); }
            }
            yogaConfig = null;
        }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Edit(ulong context, uint slot, uint generation, uint events)
    {
        try
        {
            CheckCallbackThread(); editCalls++;
            Check(context == expectedEdit.context_id && slot == expectedEdit.slot && generation == expectedEdit.generation, "edit callback identity");
            editEvents |= events;
            if (failCallback) throw new InvalidOperationException("injected callback failure");
        }
        catch (Exception error) { Capture(error); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Measure(ulong context, uint slot, uint generation, float width, uint widthMode, float height, uint heightMode, float* size)
    {
        size[0] = size[1] = 0; // Valid fallback even if validation/user code fails.
        try
        {
            CheckCallbackThread(); measureCalls++;
            Check(context == expectedMeasure.context_id && slot == expectedMeasure.slot && generation == expectedMeasure.generation, "measure identity");
            Check(widthMode <= OT_MEASURE_AT_MOST && heightMode <= OT_MEASURE_AT_MOST, "measure modes");
            if (failCallback) throw new InvalidOperationException("injected callback failure");
            size[0] = 3; size[1] = 2;
        }
        catch (Exception error) { Capture(error); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long Write(void* state, byte* bytes, uint count)
    {
        try
        {
            CheckCallbackThread(); Check(state == (void*)0x84, "writer user data");
            if (failCallback) throw new InvalidOperationException("injected callback failure");
            int length = (int)Math.Min(count, 3);
            delivered.Write(new ReadOnlySpan<byte>(bytes, length));
            return length;
        }
        catch (Exception error) { Capture(error); return -1; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void YogaMeasure(void* node, float width, uint widthMode, float height, uint heightMode)
    {
        try
        {
            CheckCallbackThread(); yogaCalls++;
            Check(Native.yogaNodeGetConfig((ot_yoga_node*)node) == yogaConfig, "Yoga config identity");
            if (failCallback) throw new InvalidOperationException("injected callback failure");
            Native.yogaStoreMeasureResult(yogaConfig, 4.5f, 2.25f);
        }
        catch (Exception error)
        {
            Native.yogaStoreMeasureResult(yogaConfig, 0, 0);
            Capture(error);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void YogaDirtied(void* node)
    {
        try { CheckCallbackThread(); dirtiedCalls++; if (failCallback) throw new InvalidOperationException("injected callback failure"); }
        catch (Exception error) { Capture(error); }
    }

    private static void CheckCallbackThread() => Check(Environment.CurrentManagedThreadId == ownerThread, "synchronous owner-thread callback");
    private static void Capture(Exception error) => callbackFailure ??= ExceptionDispatchInfo.Capture(error);
    private static void ReportCallbackFailure() { ExceptionDispatchInfo? failure = callbackFailure; callbackFailure = null; failure?.Throw(); }
    private static void ExpectCallbackFailure()
    {
        try { ReportCallbackFailure(); }
        catch (InvalidOperationException error) when (error.Message == "injected callback failure") { return; }
        throw new InvalidDataException("Managed callback failure was not captured after native return");
    }
    private static void Cleanup(Func<int> action, string name, List<Exception> failures)
    {
        try { Ok(action(), name); } catch (Exception error) { failures.Add(error); }
    }
    private static void WithCleanup(Action body, Action cleanup)
    {
        Exception? primary = null, release = null;
        try { body(); }
        catch (Exception error) { primary = error; }
        finally
        {
            try { cleanup(); }
            catch (Exception error) { release = error; }
        }
        if (primary is not null && release is not null) throw new AggregateException(primary, release);
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        if (release is not null) ExceptionDispatchInfo.Capture(release).Throw();
    }
    private static void VerifyCleanupFailures()
    {
        // Managed-only failure injection: do not claim native release faults.
        Exception primary = new InvalidOperationException("managed body failure");
        Exception release = new InvalidOperationException("managed cleanup failure");
        AggregateException? observed = null;
        int attempts = 0;
        try { WithCleanup(() => throw primary, () => { attempts++; throw release; }); }
        catch (AggregateException error) { observed = error; }
        Check(attempts == 1 && observed is not null && observed.InnerExceptions.Count == 2
            && ReferenceEquals(observed.InnerExceptions[0], primary) && ReferenceEquals(observed.InnerExceptions[1], release), "preserve primary and cleanup failures, always attempt cleanup");
        Console.WriteLine("Managed cleanup two-failure aggregation passed (no native fault injection).");
    }
    private static void YogaOk(uint status, string name) => Check(status == OT_YOGA_OK, name + ": Yoga status " + status);
    private static void Ok(int status, string name) => Check(status == OT_OK, name + ": ot_status " + status);
    private static void Check(bool valid, string message) { if (!valid) throw new InvalidDataException(message); }
}
