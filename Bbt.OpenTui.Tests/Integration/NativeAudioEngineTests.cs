using Bbt.OpenTui.Audio;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class NativeAudioEngineTests
{
    [TestMethod]
    public async Task NoDeviceMixUsesNativeVoicesAndGainsAndPreservesTheCursorAcrossStop()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        using NativeAudioEngine engine = NativeAudioEngine.Create(driver.Host.Context.ResourceContext);
        const int sectionFrames = 2048;
        byte[] wave = StereoWave(sectionFrames, (16384, -8192), (8192, 8192));
        AudioSound sound = engine.LoadSound(wave);
        Array.Clear(wave);
        AudioVoice first = engine.Play(sound, volume: 0.5f);
        AudioVoice second = engine.Play(sound, volume: 0.25f);

        float[] stereo = new float[514];
        Array.Fill(stereo, 123f);
        engine.MixFrames(stereo.AsMemory(1, 512));
        Assert.AreEqual(123f, stereo[0]);
        Assert.AreEqual(123f, stereo[^1]);
        Assert.IsFalse(stereo.AsSpan(1, 512).ContainsAnyExcept(0f));

        await driver.DispatchAsync(() =>
        {
            engine.StartMixer();
            engine.StartMixer();
            engine.SetMasterVolume(0.5f);
            engine.MixFrames(stereo.AsMemory(1, 512));
        });
        // Read settled samples away from the native mix graph's initial pipeline frame.
        Assert.AreEqual(0.1875f, stereo[17], 1e-6f);
        Assert.AreEqual(-0.09375f, stereo[18], 1e-6f);
        engine.StopVoice(second);
        engine.Stop();
        engine.Stop();
        float[] silent = new float[sectionFrames * 4];
        Array.Fill(silent, 1f);
        engine.MixFrames(silent);
        Assert.IsTrue(silent.All(sample => sample == 0));

        engine.StartMixer();
        engine.MixFrames(Memory<float>.Empty);
        float[] mono = new float[sectionFrames - 256 + 16];
        engine.MixFrames(mono, channels: 1);
        Assert.AreEqual(0.03125f, mono[8], 1e-6f);
        Assert.AreEqual(0.03125f, mono[sectionFrames - 256 - 8], 1e-6f);
        Assert.AreEqual(0.0625f, mono[^1], 1e-6f);
        engine.SetMasterVolume(0);
        engine.MixFrames(stereo);
        Assert.IsFalse(stereo.AsSpan(16).ContainsAnyExcept(0f));
        engine.StopVoice(first);
    }

    [TestMethod]
    public async Task DecodeFailureAndVoiceExhaustionReportCheckedStatusesAndAllowRecovery()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        int ownerThread = await driver.ReadAsync(() => Environment.CurrentManagedThreadId);
        using NativeAudioEngine engine = NativeAudioEngine.Create(driver.Host.Context.ResourceContext);
        NativeAudioException decode = Assert.ThrowsExactly<NativeAudioException>(() => engine.LoadSound("invalid audio"u8.ToArray()));
        Assert.AreEqual(NativeAudioFailure.Decode, decode.Failure);
        Assert.AreEqual(OT_AUDIO_DECODE_FAILED, decode.Error.Status);
        Assert.AreEqual(OT_AUDIO_DECODE_FAILED, decode.Error.LastError?.Status);
        Assert.AreEqual("ot_audio_load", decode.Error.Operation);
        Assert.IsNotNull(decode.Error.Resource);
        Assert.AreEqual(ownerThread, decode.Error.OwnerManagedThreadId);
        Assert.AreEqual(ownerThread, decode.Error.CallingManagedThreadId);
        Assert.ThrowsExactly<ArgumentException>(() => engine.LoadSound(ReadOnlyMemory<byte>.Empty));

        AudioSound sound = engine.LoadSound(StereoWave(1024, (8192, 8192)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.Play(sound, float.NaN));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.SetMasterVolume(4.1f));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => engine.MixFrames(new float[3], channels: 3));
        Assert.ThrowsExactly<ArgumentException>(() => engine.MixFrames(new float[3]));
        engine.StartMixer();

        AudioVoice[] voices = new AudioVoice[NativeAudioEngine.MaxVoices];
        for (int i = 0; i < voices.Length; i++) voices[i] = engine.Play(sound, volume: 0.03125f);
        NativeException limit = Assert.ThrowsExactly<NativeException>(() => engine.Play(sound));
        Assert.AreEqual(OT_OBJECT_LIMIT, limit.Error.Status);
        Assert.AreEqual(decode.Error.Resource, limit.Error.Resource);

        engine.StopVoice(voices[0]);
        AudioVoice replacement = engine.Play(sound, volume: 0.03125f);
        Assert.AreNotEqual(voices[0], replacement);
        AssertStale(engine, voices[0]);
        float[] samples = new float[4096];
        engine.MixFrames(samples);
        Assert.AreEqual(0.25f, samples[16], 1e-6f);
        Assert.AreEqual(0f, samples[^1]);
        AssertStale(engine, replacement);
        AssertStale(engine, voices[^1]);

        AudioVoice next = engine.Play(sound);
        Assert.AreNotEqual(replacement, next);
        engine.StopVoice(next);
    }

    [TestMethod]
    public async Task TokensAreEngineScopedAndOwnerCloseRetiresLiveEngines()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        ResourceContext owner = driver.Host.Context.ResourceContext;
        using ResourceContext separate = new();
        using NativeAudioEngine first = NativeAudioEngine.Create(owner);
        using NativeAudioEngine second = NativeAudioEngine.Create(owner);
        using NativeAudioEngine third = NativeAudioEngine.Create(separate);
        byte[] wave = StereoWave(1024, (8192, 8192));
        AudioSound firstSound = first.LoadSound(wave);
        AudioVoice firstVoice = first.Play(firstSound);
        AudioSound secondSound = second.LoadSound(wave);
        AudioVoice secondVoice = second.Play(secondSound);
        AudioVoice thirdVoice = third.Play(third.LoadSound(wave));

        Assert.ThrowsExactly<ArgumentException>(() => second.Play(firstSound));
        Assert.ThrowsExactly<ArgumentException>(() => second.Play(default));
        Assert.ThrowsExactly<ArgumentException>(() => second.StopVoice(firstVoice));
        Assert.ThrowsExactly<ArgumentException>(() => third.StopVoice(secondVoice));
        second.StartMixer();
        first.Dispose();
        first.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => first.Play(firstSound));

        float[] samples = new float[256];
        second.MixFrames(samples);
        Assert.IsFalse(samples.AsSpan(16).ContainsAnyExcept(0.25f));
        await driver.DisposeAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => second.MixFrames(samples));
        second.Dispose();

        third.StartMixer();
        third.MixFrames(samples);
        Assert.IsFalse(samples.AsSpan(16).ContainsAnyExcept(0.25f));
        third.StopVoice(thirdVoice);
    }

    private static void AssertStale(NativeAudioEngine engine, AudioVoice voice)
    {
        NativeHandleException error = Assert.ThrowsExactly<NativeHandleException>(() => engine.StopVoice(voice));
        Assert.AreEqual(NativeHandleFailure.Stale, error.Failure);
        Assert.AreEqual(OT_STALE_HANDLE, error.Error.Status);
    }

    private static byte[] StereoWave(int framesPerSection, params (short Left, short Right)[] sections)
    {
        const int frameBytes = 2 * sizeof(short);
        int dataBytes = sections.Length * framesPerSection * frameBytes;
        using MemoryStream wave = new();
        using BinaryWriter writer = new(wave);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(NativeAudioEngine.SampleRate);
        writer.Write(NativeAudioEngine.SampleRate * frameBytes);
        writer.Write((short)frameBytes);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var (left, right) in sections)
        {
            for (int frame = 0; frame < framesPerSection; frame++)
            {
                writer.Write(left);
                writer.Write(right);
            }
        }
        return wave.ToArray();
    }
}
