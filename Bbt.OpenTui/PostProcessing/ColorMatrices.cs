namespace Bbt.OpenTui.PostProcessing;

/// <summary>OpenTUI 0.8.4 color presets in row-major RGBA order.</summary>
public static class ColorMatrices
{
    public static ReadOnlySpan<float> Sepia => [
        .393f, .769f, .189f, 0, .349f, .686f, .168f, 0, .272f, .534f, .131f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> ProtanopiaSimulation => [
        .567f, .433f, 0, 0, .558f, .442f, 0, 0, 0, .242f, .758f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> DeuteranopiaSimulation => [
        .625f, .375f, 0, 0, .7f, .3f, 0, 0, 0, .3f, .7f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> TritanopiaSimulation => [
        .95f, .05f, 0, 0, 0, .433f, .567f, 0, 0, .475f, .525f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> Achromatopsia => Grayscale;
    public static ReadOnlySpan<float> ProtanopiaCompensation => [
        1, .2f, 0, 0, 0, .9f, .1f, 0, 0, .1f, .9f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> DeuteranopiaCompensation => [
        .9f, .1f, 0, 0, .2f, .8f, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> TritanopiaCompensation => [
        1, 0, 0, 0, 0, .9f, .1f, 0, .1f, 0, .9f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> Technicolor => [
        1.5f, -.2f, -.3f, 0, -.3f, 1.4f, -.1f, 0, -.2f, -.2f, 1.4f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> Solarization => [
        -.5f, .5f, .5f, 0, .5f, -.5f, .5f, 0, .5f, .5f, -.5f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> Synthwave => [
        1, 0, .25f, 0, .1f, .1f, .1f, 0, .25f, 0, 1, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> Greenscale => [
        0, 0, 0, 0, .299f, .587f, .114f, 0, 0, 0, 0, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> Grayscale => [
        .299f, .587f, .114f, 0, .299f, .587f, .114f, 0, .299f, .587f, .114f, 0, 0, 0, 0, 1];
    public static ReadOnlySpan<float> Invert => [-1, 0, 0, 1, 0, -1, 0, 1, 0, 0, -1, 1, 0, 0, 0, 1];

    internal static ReadOnlySpan<float> Zero => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    internal static float[] Gain(float gain) =>
        [gain, 0, 0, 0, 0, gain, 0, 0, 0, 0, gain, 0, 0, 0, 0, 1];
}
