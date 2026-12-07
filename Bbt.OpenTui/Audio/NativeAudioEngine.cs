using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Audio;

/// <summary>A decoded sound owned by its engine until the engine is destroyed.</summary>
public readonly record struct AudioSound
{
    internal AudioSound(NativeAudioEngine engine, uint id) => (Engine, Id) = (engine, id);
    internal NativeAudioEngine? Engine { get; }
    internal uint Id { get; }
}

/// <summary>A reference to one playback instance. The voice ends naturally or via <see cref="NativeAudioEngine.StopVoice"/>.</summary>
public readonly record struct AudioVoice
{
    internal AudioVoice(NativeAudioEngine engine, uint id) => (Engine, Id) = (engine, id);
    internal NativeAudioEngine? Engine { get; }
    internal uint Id { get; }
}

/// <summary>A Context-owned audio engine. Control calls run on the Context owner; native device callbacks do not call managed code.</summary>
public sealed unsafe class NativeAudioEngine : NativeResource
{
    public const int SampleRate = 48_000;
    public const int MaxVoices = 32;

    private NativeAudioEngine(ResourceContext owner, NativeRegistration registration) : base(owner, registration) { }

    /// <summary>Creates a stopped engine without opening an audio device.</summary>
    public static NativeAudioEngine Create(ResourceContext owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.Native.CreateResource(NativeResourceKind.AudioEngine, Native.ot_audio_create,
            registration => new NativeAudioEngine(owner, registration));
    }

    /// <summary>Starts output on the backend's default playback device.</summary>
    public void Start() => StartCore(0);

    /// <summary>Starts output driven by <see cref="MixFrames"/> without a device. Stop device playback before switching to this mode.</summary>
    public void StartMixer() => StartCore(OT_AUDIO_START_NO_DEVICE);

    private void StartCore(uint flags) => Use(NativeOperation.Mutation, (state, engine) =>
    {
        state.Check(Native.ot_audio_start(state.Pointer, &engine, flags), "ot_audio_start", engine);
        return 0;
    });

    /// <summary>Stops mixing and closes the playback device. Sounds and voices can resume when the engine starts again.</summary>
    public void Stop() => Use(NativeOperation.Mutation, (state, engine) =>
    {
        state.Check(Native.ot_audio_stop(state.Pointer, &engine), "ot_audio_stop", engine);
        return 0;
    });

    /// <summary>Decodes complete WAV, MP3 or FLAC bytes. Keep the memory stable until the call returns.</summary>
    public AudioSound LoadSound(ReadOnlyMemory<byte> encoded)
    {
        if (encoded.IsEmpty) throw new ArgumentException("A sound needs nonempty encoded audio.", nameof(encoded));
        return Use(NativeOperation.Mutation, (state, engine) =>
        {
            uint sound = 0;
            fixed (byte* bytes = encoded.Span)
                state.Check(Native.ot_audio_load(state.Pointer, &engine, bytes, (ulong)encoded.Length, &sound), "ot_audio_load", engine);
            return new AudioSound(this, sound);
        });
    }

    /// <summary>Plays the sound once, with gain in [0, 4]. Each call starts an independent voice.</summary>
    public AudioVoice Play(AudioSound sound, float volume = 1)
    {
        if (!ReferenceEquals(sound.Engine, this)) throw new ArgumentException("The sound must belong to this engine.", nameof(sound));
        ValidateVolume(volume);
        return Use(NativeOperation.Mutation, (state, engine) =>
        {
            uint voice = 0;
            state.Check(Native.ot_audio_play(state.Pointer, &engine, sound.Id, volume, &voice), "ot_audio_play", engine);
            return new AudioVoice(this, voice);
        });
    }

    /// <summary>Stops an active voice. An ended or already stopped voice reports a stale identity.</summary>
    public void StopVoice(AudioVoice voice)
    {
        if (!ReferenceEquals(voice.Engine, this)) throw new ArgumentException("The voice must belong to this engine.", nameof(voice));
        Use(NativeOperation.Mutation, (state, engine) =>
        {
            state.Check(Native.ot_audio_stop_voice(state.Pointer, &engine, voice.Id), "ot_audio_stop_voice", engine);
            return 0;
        });
    }

    /// <summary>Changes the master output gain, in [0, 4]. Unity gain is 1.</summary>
    public void SetMasterVolume(float volume)
    {
        ValidateVolume(volume);
        Use(NativeOperation.Mutation, (state, engine) =>
        {
            state.Check(Native.ot_audio_set_volume(state.Pointer, &engine, volume), "ot_audio_set_volume", engine);
            return 0;
        });
    }

    /// <summary>Fills the destination with 48 kHz interleaved mono or stereo samples. Stopped engines write silence;
    /// device playback rejects manual mixing. Keep the destination exclusive until the call returns.</summary>
    public void MixFrames(Memory<float> samples, int channels = 2)
    {
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels));
        if (samples.Length % channels != 0) throw new ArgumentException("Provide a whole number of frames.", nameof(samples));
        Use(NativeOperation.Mutation, (state, engine) =>
        {
            // Native requires a non-null pointer even for zero frames. Keep its phase check in that case.
            float unused = 0;
            fixed (float* destination = samples.Span)
                state.Check(Native.ot_audio_mix(state.Pointer, &engine, destination == null ? &unused : destination,
                    (uint)(samples.Length / channels), (uint)channels), "ot_audio_mix", engine);
            return 0;
        });
    }

    private static void ValidateVolume(float volume)
    {
        if (volume is not (>= 0 and <= 4)) throw new ArgumentOutOfRangeException(nameof(volume));
    }
}
