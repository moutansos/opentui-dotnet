using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Testing;

/// <summary>Native scene debug mode. Verify checks retained paint against a scratch repaint; FullFrame forces full preparation and paint.</summary>
public enum SceneTestMode { Verify, Retained, FullFrame }

internal static class SceneTestModeExtensions
{
    internal static void Apply(this SceneTestMode mode, NativeSession session) => session.SetSceneDebugFlags(mode switch
    {
        SceneTestMode.Verify => OT_SCENE_DEBUG_VERIFY,
        SceneTestMode.Retained => 0,
        SceneTestMode.FullFrame => OT_SCENE_DEBUG_FULL_FRAME,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    });
}
