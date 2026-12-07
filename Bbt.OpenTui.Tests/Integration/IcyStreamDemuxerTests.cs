using System.Text;
using Bbt.OpenTui.Audio;
using IcyAudio = Bbt.OpenTui.Audio.AudioStreamDemuxOutput<Bbt.OpenTui.Audio.IcyMetadata>.Audio;
using IcyUpdate = Bbt.OpenTui.Audio.AudioStreamDemuxOutput<Bbt.OpenTui.Audio.IcyMetadata>.Metadata;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class IcyStreamDemuxerTests
{
    [TestMethod]
    public void IcyFramingPreservesAudioAndMetadataOrderAtEverySplit()
    {
        // Default decoding is Windows-1252 (0x80 is the euro sign).
        byte[] first = Block([.. "StreamTitle='Track "u8, 0x80, .. "';Other='value';"u8]);
        byte[] repeat = Block([.. "Other='value';StreamTitle='Track "u8, 0x80, .. "';"u8]);
        byte[] second = Block("StreamTitle='It's on';"u8.ToArray());
        byte[] invalid = Block("invalid field syntax"u8.ToArray());
        byte[] wire = [.. "abc"u8, .. first, .. "def"u8, .. repeat, .. "ghi"u8, 0,
            .. "jkl"u8, .. invalid, .. "mno"u8, .. second, .. "p"u8];

        for (int split = 0; split <= wire.Length; split++)
        {
            IAudioStreamDemuxer<IcyMetadata> demuxer = new IcyStreamDemuxer(3);
            List<byte> audio = [];
            List<(int Offset, IcyMetadata Snapshot)> updates = [];
            foreach (var output in demuxer.Push(wire.AsMemory(0, split))
                .Concat(demuxer.Push(wire.AsMemory(split))).Concat(demuxer.Flush()))
            {
                if (output is IcyAudio bytes) audio.AddRange(bytes.Data.ToArray());
                if (output is IcyUpdate update) updates.Add((audio.Count, update.Value!));
            }

            CollectionAssert.AreEqual("abcdefghijklmnop"u8.ToArray(), audio.ToArray(), $"split {split}");
            Assert.HasCount(2, updates, $"split {split}");
            Assert.AreEqual(3, updates[0].Offset);
            Assert.AreEqual("Track €", updates[0].Snapshot.Fields["StreamTitle"]);
            Assert.AreEqual("value", updates[0].Snapshot.Fields["Other"]);
            Assert.AreEqual(15, updates[1].Offset);
            Assert.AreEqual("It's on", updates[1].Snapshot.Fields["StreamTitle"]);
            Assert.IsFalse(updates[1].Snapshot.Fields.ContainsKey("Other"));
        }
    }

    [TestMethod]
    public void IcyResponseHeadersAreCopiedAndOnlyExplicitIntervalsEnableFraming()
    {
        Assert.IsNull(IcyStreamDemuxer.FromResponseHeaders([KeyValuePair.Create("Content-Type", "audio/mpeg")]));
        Dictionary<string, string> headers = new() { ["ICy-Name"] = "Station", ["Content-Type"] = "audio/mpeg" };
        IcyStreamDemuxer demuxer = IcyStreamDemuxer.FromResponseHeaders(headers)!;
        headers.Clear();
        Assert.AreEqual("icy", demuxer.InitialMetadata.Format);
        Assert.AreEqual("Station", demuxer.InitialMetadata.Headers["icy-name"]);
        Assert.HasCount(1, demuxer.InitialMetadata.Headers);
        Assert.HasCount(0, demuxer.InitialMetadata.Fields);
        byte[] chunk = [1, 0, 255];
        IcyAudio passthrough = (IcyAudio)demuxer.Push(chunk).Single();
        Assert.IsTrue(passthrough.Data.Equals(chunk.AsMemory()), "Passthrough borrows the caller's chunk.");
        Assert.HasCount(0, demuxer.Flush());

        foreach (string invalid in new[] { "", "-1", "+1", "1, 1", "1.0", "1\0", "9007199254740992" })
        {
            Assert.ThrowsExactly<InvalidDataException>(() =>
                IcyStreamDemuxer.FromResponseHeaders([KeyValuePair.Create("icy-metaint", invalid)]));
        }
        Assert.ThrowsExactly<InvalidDataException>(() => IcyStreamDemuxer.FromResponseHeaders(
            [KeyValuePair.Create("ICY-METAINT", "1"), KeyValuePair.Create("icy-metaint", "1")]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new IcyStreamDemuxer(-1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new IcyStreamDemuxer(9_007_199_254_740_992));

        var explicitZero = IcyStreamDemuxer.FromResponseHeaders([KeyValuePair.Create("icy-metaint", " 0 ")])!;
        Assert.AreEqual(chunk.Length, ((IcyAudio)explicitZero.Push(chunk).Single()).Data.Length);
        var framed = IcyStreamDemuxer.FromResponseHeaders([KeyValuePair.Create("icy-metaint", " 01 ")])!;
        Assert.HasCount(1, framed.Push(new byte[] { 1, 0 }));
        Assert.HasCount(0, framed.Flush());
    }

    [TestMethod]
    public void IcyIntervalUsesEcmaScriptTrimCharacters()
    {
        const string whitespace = "\u0009\u000A\u000B\u000C\u000D\u0020\u00A0\u1680" +
            "\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";
        foreach (char character in whitespace)
        {
            string interval = $"{character}1{character}";
            IcyStreamDemuxer demuxer = IcyStreamDemuxer.FromResponseHeaders([KeyValuePair.Create("icy-metaint", interval)])!;
            IcyAudio audio = (IcyAudio)demuxer.Push(new byte[] { 0x41, 0 }).Single();
            CollectionAssert.AreEqual(new byte[] { 0x41 }, audio.Data.ToArray(), $"U+{(int)character:X4}");
            Assert.HasCount(0, demuxer.Flush());
        }

        foreach (string interval in new[] { "\u00851\u0085", "\u180E1\u180E", "\u200B1\u200B", "1\uFEFF0" })
        {
            Assert.ThrowsExactly<InvalidDataException>(() =>
                IcyStreamDemuxer.FromResponseHeaders([KeyValuePair.Create("icy-metaint", interval)]));
        }
    }

    [TestMethod]
    public void IcyUtf8MetadataSurvivesSingleByteReadsWithReusedMemoryAndMaximumPadding()
    {
        IcyStreamDemuxer demuxer = new(1, Encoding.UTF8);
        byte[] reusable = new byte[1];
        byte[] wire = [0x32, .. Block("StreamTitle='曲🎵';"u8.ToArray(), length: 255), 0x52, 0];
        List<byte> audio = [];
        List<IcyMetadata> metadata = [];
        foreach (byte item in wire)
        {
            reusable[0] = item;
            foreach (var output in demuxer.Push(reusable))
            {
                if (output is IcyAudio bytes) audio.Add(bytes.Data.Span[0]);
                if (output is IcyUpdate update) metadata.Add(update.Value!);
            }
        }
        Assert.HasCount(0, demuxer.Flush());
        CollectionAssert.AreEqual(new byte[] { 0x32, 0x52 }, audio.ToArray());
        Assert.AreEqual("曲🎵", metadata.Single().Fields["StreamTitle"]);
    }

    [TestMethod]
    public void IcyStripsOneMatchingUnicodeBomPerMetadataBlock()
    {
        Encoding[] encodings = [new UTF8Encoding(false), new UnicodeEncoding(false, false), new UnicodeEncoding(true, false)];
        foreach (Encoding encoding in encodings)
        {
            IcyStreamDemuxer demuxer = new(1, encoding);
            byte[] initial = Block(encoding.GetBytes("\uFEFFStreamTitle='\uFEFFFirst';"));
            byte[] next = Block(encoding.GetBytes("\uFEFFStreamTitle='Next';"));
            byte[] wire = [0x41, .. initial, 0x42, .. next];
            IcyUpdate[] updates = demuxer.Push(wire).OfType<IcyUpdate>().ToArray();
            Assert.HasCount(2, updates, encoding.WebName);
            Assert.AreEqual("\uFEFFFirst", updates[0].Value!.Fields["StreamTitle"], encoding.WebName);
            Assert.AreEqual("Next", updates[1].Value!.Fields["StreamTitle"], encoding.WebName);
            Assert.HasCount(0, demuxer.Flush());
        }

        IcyStreamDemuxer windows1252 = new(1);
        byte[] block = Block("\uFEFFStreamTitle='Windows-1252';"u8.ToArray());
        byte[] windowsWire = [0x41, .. block];
        IcyUpdate update = windows1252.Push(windowsWire).OfType<IcyUpdate>().Single();
        Assert.AreEqual("Windows-1252", update.Value!.Fields["ï»¿StreamTitle"]);
    }

    [TestMethod]
    public void IcyFlushReportsTruncatedMetadataAndAcceptsPartialAudioInterval()
    {
        IcyStreamDemuxer missingLength = new(2);
        missingLength.Push("ab"u8.ToArray());
        Assert.ThrowsExactly<InvalidDataException>(() => missingLength.Flush());

        IcyStreamDemuxer partialBlock = new(2);
        partialBlock.Push(new byte[] { 1, 2, 1, 3 });
        Assert.ThrowsExactly<InvalidDataException>(() => partialBlock.Flush());

        IcyStreamDemuxer partialAudio = new(2);
        partialAudio.Push(new byte[] { 1, 2, 0, 3 });
        Assert.HasCount(0, partialAudio.Flush());
    }

    private static byte[] Block(byte[] metadata, byte length = 0)
    {
        length = length == 0 ? (byte)((metadata.Length + 15) / 16) : length;
        byte[] block = new byte[1 + length * 16];
        block[0] = length;
        metadata.CopyTo(block, 1);
        return block;
    }
}
