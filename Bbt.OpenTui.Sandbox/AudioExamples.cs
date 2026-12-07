using System.IO.Compression;
using System.Net.Http.Headers;
using Bbt.OpenTui.Audio;

namespace Bbt.OpenTui.Sandbox;

internal static class AudioExamples
{
    internal static async Task<int> RunAsync(string[] args)
    {
        Func<CancellationToken, Task> run;
        if (args is ["--audio-playback"] or ["--audio-playback", "--no-device"])
            run = token => PlayAsync(args.Length == 2, token);
        else if (args is ["--audio-stream", var url] && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
                 uri.Scheme is "http" or "https")
        {
            if (!Console.IsOutputRedirected)
            {
                Console.Error.WriteLine("Redirect --audio-stream stdout to a file or pipe before receiving audio bytes.");
                return 2;
            }
            run = token => DemuxAsync(uri, token);
        }
        else
        {
            Console.Error.WriteLine("Use --audio-playback [--no-device] or --audio-stream <http(s) URL>.");
            return 2;
        }

        using CancellationTokenSource cancel = new();
        ConsoleCancelEventHandler handler = (_, eventArgs) => { eventArgs.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += handler;
        try { await run(cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (InvalidDataException error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally { Console.CancelKeyPress -= handler; }
        return 0;
    }

    private static async Task PlayAsync(bool noDevice, CancellationToken token)
    {
        const int frames = NativeAudioEngine.SampleRate / 2;
        using ResourceContext owner = new();
        using NativeAudioEngine audio = NativeAudioEngine.Create(owner);
        AudioSound sound = audio.LoadSound(CreateTone(frames));
        if (noDevice)
        {
            audio.StartMixer();
            audio.Play(sound, volume: 0.5f);
            float[] samples = new float[frames];
            audio.MixFrames(samples, channels: 1);
            Console.WriteLine(FormattableString.Invariant($"Mixed {frames} frames without a device; peak {samples.Max(float.Abs):F3}."));
        }
        else
        {
            audio.Start();
            audio.Play(sound, volume: 0.5f);
            // The checked API has no output-drained event. Allow the short tone and device buffering time.
            await Task.Delay(TimeSpan.FromMilliseconds(750), token);
        }
    }

    private static byte[] CreateTone(int frames)
    {
        const int sampleRate = NativeAudioEngine.SampleRate;
        using MemoryStream wave = new();
        using BinaryWriter writer = new(wave);
        int dataBytes = frames * sizeof(short);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM16, mono.
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        for (int frame = 0; frame < frames; frame++)
        {
            double gain = Math.Min(1, Math.Min(frame, frames - frame - 1) / 480d);
            writer.Write((short)(8192 * gain * Math.Sin(2 * Math.PI * 440 * frame / sampleRate)));
        }
        return wave.ToArray();
    }

    private static async Task DemuxAsync(Uri uri, CancellationToken token)
    {
        // The pinned checked ABI cannot play this stream. Write encoded audio to stdout and metadata to stderr.
        using HttpClient client = new();
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.Add("Icy-MetaData", "1");
        request.Headers.AcceptEncoding.ParseAdd("gzip, deflate, br");
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        string? compression = ReadContentCoding(response.Content.Headers);
        IAudioStreamDemuxer<IcyMetadata>? demuxer = IcyStreamDemuxer.FromResponseHeaders(response.Headers.NonValidated
            .SelectMany(header => header.Value.Select(value => KeyValuePair.Create(header.Key, value))));
        if (demuxer?.InitialMetadata?.Headers.TryGetValue("icy-name", out string? station) == true)
            Console.Error.WriteLine($"ICY station: {Display(station)}");

        await using Stream source = await response.Content.ReadAsStreamAsync(token);
        await using Stream? decoder = compression switch
        {
            "gzip" => new GZipStream(source, CompressionMode.Decompress, leaveOpen: true),
            "deflate" => new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true),
            "br" => new BrotliStream(source, CompressionMode.Decompress, leaveOpen: true),
            _ => null,
        };
        Stream body = decoder ?? source;
        await using Stream output = Console.OpenStandardOutput();
        byte[] buffer = new byte[8192];
        try
        {
            while (true)
            {
                int count = await body.ReadAsync(buffer, token);
                if (count == 0) break;
                ReadOnlyMemory<byte> chunk = buffer.AsMemory(0, count);
                if (demuxer is null) await output.WriteAsync(chunk, token);
                else await WriteAsync(demuxer.Push(chunk));
            }
            if (demuxer is not null) await WriteAsync(demuxer.Flush());
        }
        catch (Exception error)
        {
            demuxer?.Abort(error);
            throw;
        }

        async Task WriteAsync(IReadOnlyList<AudioStreamDemuxOutput<IcyMetadata>> results)
        {
            foreach (var result in results)
            {
                switch (result)
                {
                    case AudioStreamDemuxOutput<IcyMetadata>.Audio audio:
                        await output.WriteAsync(audio.Data, token);
                        break;
                    case AudioStreamDemuxOutput<IcyMetadata>.Metadata metadata
                        when metadata.Value?.Fields.TryGetValue("StreamTitle", out string? title) == true:
                        Console.Error.WriteLine($"ICY title: {Display(title)}");
                        break;
                }
            }
        }
    }

    private static string? ReadContentCoding(HttpContentHeaders headers)
    {
        // Inspect every original field value before any decoder can normalize the headers.
        if (!headers.NonValidated.TryGetValues("Content-Encoding", out HeaderStringValues values)) return null;
        string? compression = null;
        foreach (string header in values)
        {
            foreach (string member in header.Split(','))
            {
                string coding = member.Trim(' ', '\t').ToLowerInvariant();
                if (coding == "identity") continue;
                if (compression is not null || coding is not ("gzip" or "deflate" or "br"))
                    throw new InvalidDataException("The HTTP response has an invalid or unsupported Content-Encoding.");
                compression = coding;
            }
        }
        return compression;
    }

    private static string Display(string value) => string.Concat(value.Where(ch => !char.IsControl(ch)));
}
