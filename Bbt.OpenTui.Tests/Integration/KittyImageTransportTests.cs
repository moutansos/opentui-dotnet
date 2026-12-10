using System.Text;
using System.Text.RegularExpressions;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class KittyImageTransportTests
{
    [TestMethod]
    public async Task SelectingZlibRetransmitsAnUnchangedImageWithTheReportedEncoding()
    {
        await using HostedRuntimeDriver driver = new();
        var session = driver.Host.Context.Session;
        ImageRenderable view = new(driver.Host.Context) { Fit = ImageFit.Fill, Protocol = ImageProtocol.Kitty,
            Layout = new() { Width = 8, Height = 2 } };
        using (NativeImage pixels = NativeImage.FromPixels(session.ResourceContext, new byte[32 * 16 * 4], 32, 16, alpha: ImageAlpha.Opaque))
            view.SetSource(pixels);
        driver.Host.Root.Add(view);
        await driver.StartAsync();
        Assert.AreEqual(KittyImageEncoding.Raw, session.KittyImageTransportStatus.Effective);
        Assert.IsFalse(Encoding.ASCII.GetString(session.TakeMemoryOutput()).Contains(",o=z,"));

        await driver.DispatchAsync(() => driver.Host.KittyImageTransport = KittyImageTransport.Zlib);
        await driver.AdvanceAsync();
        Assert.AreEqual(2, await driver.ReadAsync(() => driver.Frames.Count));
        Assert.AreEqual(KittyImageTransport.Zlib, driver.Host.KittyImageTransportStatus.Requested);
        Assert.AreEqual(KittyImageEncoding.Zlib, driver.Host.KittyImageTransportStatus.Effective);
        StringAssert.Contains(Encoding.ASCII.GetString(session.TakeMemoryOutput()), ",o=z,");
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Windows)]
    public async Task WindowsFileModeFallsBackToInlineWithoutCreatingFiles()
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("opentui-image-");
        try
        {
            await using HostedRuntimeDriver driver = new(terminal: true, options: Options(temp, TerminalInputParserMode.Native));
            ImageRenderableTests.AddImage(driver, ImageProtocol.Kitty);
            await driver.StartAsync();
            await driver.InputAsync("\x1b[?1;2c");
            await driver.AdvanceAsync();

            var session = driver.Host.Context.Session;
            KittyImageTransportStatus status = session.KittyImageTransportStatus;
            Assert.AreEqual(KittyImageTransport.File, status.Requested);
            Assert.AreEqual(KittyFileState.Unsupported, status.FileState);
            Assert.AreEqual(KittyImageEncoding.Png, status.Effective);
            Assert.AreEqual(0u, status.PendingFiles);
            Assert.IsEmpty(Directory.GetFiles(temp.FullName));
            byte[] wire = session.TakeMemoryOutput();
            Assert.IsEmpty(FilePackets(wire));
            StringAssert.Contains(Encoding.ASCII.GetString(wire), "\x1b_Ga=t,f=100,");
        }
        finally { temp.Delete(recursive: true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task TwoProbeRepliesThenUploadAckRemoveFilesAndTeardownRemovesUnansweredUpload(TerminalInputParserMode parser)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("opentui-image-");
        try
        {
            await using (HostedRuntimeDriver driver = new(terminal: true, options: Options(temp, parser)))
            {
                ImageRenderable image = ImageRenderableTests.AddImage(driver, ImageProtocol.Kitty);
                var session = driver.Host.Context.Session;
                List<string> keys = [];
                driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
                await StartAsync(driver);
                FilePacket[] probe = FilePackets(session.TakeMemoryOutput());
                await AnswerProbeAsync(driver, probe);
                Assert.IsEmpty(keys);
                Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);

                // The successful probe drives a new frame while the source and tree are unchanged.
                await driver.AdvanceAsync();
                FilePacket upload = FilePackets(session.TakeMemoryOutput()).Single();
                Assert.AreEqual(KittyImageEncoding.File, session.KittyImageTransportStatus.Effective);
                Assert.AreEqual(1u, session.KittyImageTransportStatus.PendingFiles);
                Assert.IsTrue(File.Exists(upload.Path), "Output delivery alone must not unlink the file.");
                await driver.InputAsync(Reply(upload.Id + 1));
                Assert.IsTrue(File.Exists(upload.Path), "An unrelated image ID must not acknowledge the file.");
                await driver.InputAsync(Reply(upload.Id));
                Assert.IsFalse(File.Exists(upload.Path));
                Assert.AreEqual(0u, session.KittyImageTransportStatus.PendingFiles);

                await driver.DispatchAsync(() =>
                {
                    using NativeImage current = image.RetainSource()!;
                    using NativeImage replacement = current.Transform(ImageTransform.Rotate180);
                    image.SetSource(replacement);
                });
                await driver.AdvanceAsync();
                FilePacket unacknowledged = FilePackets(session.TakeMemoryOutput()).Single();
                Assert.IsTrue(File.Exists(unacknowledged.Path));
            }
            Assert.IsEmpty(Directory.GetFiles(temp.FullName), "Native teardown must remove unacknowledged files.");
        }
        finally { temp.Delete(recursive: true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FilesExpireOnSessionClockEvenWhenPresentationIsBlockedAndModeBecomesInline(bool switchBeforePump)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("opentui-image-");
        try
        {
            using MemoryStream wire = new();
            bool blocked = false;
            int blockedWrites = 0;
            await using HostedRuntimeDriver driver = new(terminal: true, options: Options(temp, TerminalInputParserMode.Native),
                output: SessionOutput.ToWriter(bytes =>
                {
                    if (blocked) { blockedWrites++; return 0; }
                    wire.Write(bytes);
                    return bytes.Length;
                }));
            var session = driver.Host.Context.Session;
            await StartAsync(driver);
            FilePacket[] probe = FilePackets(await driver.ReadAsync(wire.ToArray));
            await AnswerProbeAsync(driver, probe);
            if (switchBeforePump)
                driver.Host.FrameAttempted += (_, _) =>
                {
                    if (!blocked || driver.Host.KittyImageTransport != KittyImageTransport.File) return;
                    Assert.AreEqual(0, blockedWrites, "Switch before the first Session pump sees the committed file.");
                    Assert.AreEqual(1u, session.KittyImageTransportStatus.PendingFiles);
                    driver.Host.KittyImageTransport = KittyImageTransport.Raw;
                };
            try
            {
                await driver.DispatchAsync(() =>
                {
                    blocked = true;
                    wire.SetLength(0);
                    ImageRenderableTests.AddImage(driver, ImageProtocol.Kitty);
                });
                await driver.AdvanceAsync();
                string file = Directory.GetFiles(temp.FullName).Single();
                Assert.IsTrue(session.RendererState.FramePending);
                Assert.AreEqual(1u, session.KittyImageTransportStatus.PendingFiles);

                if (!switchBeforePump) await driver.DispatchAsync(() => driver.Host.KittyImageTransport = KittyImageTransport.Raw);
                Assert.AreEqual(KittyImageTransport.Raw, session.KittyImageTransport);
                int attempts = await driver.ReadAsync(() => driver.Attempts.Count);
                int writes = await driver.ReadAsync(() => blockedWrites);
                await driver.AdvanceAsync(TimeSpan.FromSeconds(4));
                Assert.IsTrue(File.Exists(file));
                await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
                Assert.IsFalse(File.Exists(file));
                Assert.AreEqual(KittyFileState.Timeout, session.KittyImageTransportStatus.FileState);
                Assert.AreEqual(0u, session.KittyImageTransportStatus.PendingFiles);
                Assert.AreEqual(attempts, await driver.ReadAsync(() => driver.Attempts.Count));
                Assert.AreEqual(writes, await driver.ReadAsync(() => blockedWrites), "A file poll must not probe the blocked writer.");
                Assert.IsTrue(session.RendererState.FramePending, "Expiry and presentation are independent.");

                await driver.DispatchAsync(() => { blocked = false; session.NotifyWritable(); });
                await driver.WaitForAsync(() => driver.Frames.Count > attempts, HostedRuntimeDriver.DefaultMaxPasses);
                Assert.AreEqual(KittyImageEncoding.Png, session.KittyImageTransportStatus.Effective);
            }
            finally { blocked = false; session.NotifyWritable(); }
        }
        finally { temp.Delete(recursive: true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task PendingFileRepliesSurviveEscapeTimeoutAfterStartup(TerminalInputParserMode parser)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("opentui-image-");
        try
        {
            await using HostedRuntimeDriver driver = new(terminal: true, options: Options(temp, parser));
            ImageRenderable image = ImageRenderableTests.AddImage(driver, ImageProtocol.Kitty);
            var session = driver.Host.Context.Session;
            List<string> keys = [];
            driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
            await StartAsync(driver); // Includes the DA1 that clears startup deferral.
            await AnswerProbeAsync(driver, FilePackets(session.TakeMemoryOutput()), slowReply: true);
            Assert.IsEmpty(keys);

            await driver.AdvanceAsync();
            FilePacket upload = FilePackets(session.TakeMemoryOutput()).Single();
            await SendSlowAckAsync(driver, upload.Id, followingKey: "x");
            Assert.IsFalse(File.Exists(upload.Path));
            CollectionAssert.AreEqual(new[] { "x" }, keys);

            await driver.DispatchAsync(() =>
            {
                using NativeImage current = image.RetainSource()!;
                using NativeImage replacement = current.Transform(ImageTransform.Rotate180);
                image.SetSource(replacement);
            });
            await driver.AdvanceAsync();
            FilePacket next = FilePackets(session.TakeMemoryOutput()).Single();
            await driver.InputAsync(Reply(next.Id)[..5]);
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(30));
            await driver.DispatchAsync(driver.Host.CancelKittyImageTransport);
            await driver.InputAsync("y");
            Assert.IsFalse(File.Exists(next.Path));
            CollectionAssert.AreEqual(new[] { "x", "y" }, keys, "Ending the reply expectation must release a deferred prefix.");
            Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
        }
        finally { temp.Delete(recursive: true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task KittyReplyDeferralPreservesTypingAndCancellationKeys(TerminalInputParserMode parser)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("opentui-image-");
        try
        {
            await using HostedRuntimeDriver driver = new(terminal: true, options: Options(temp, parser));
            ImageRenderableTests.AddImage(driver, ImageProtocol.Kitty);
            var session = driver.Host.Context.Session;
            List<(string Key, KeyModifiers Modifiers)> keys = [];
            List<string> pastes = [];
            driver.Host.KeyDown += (_, key) => keys.Add((key.Key, key.Modifiers));
            driver.Host.Paste += (_, paste) => pastes.Add(Encoding.UTF8.GetString(paste.Bytes.Span));
            await StartAsync(driver);
            await AnswerProbeAsync(driver, FilePackets(session.TakeMemoryOutput()));
            await driver.AdvanceAsync();
            FilePacket upload = FilePackets(session.TakeMemoryOutput()).Single();
            string prefix = $"\x1b_Gi={upload.Id};";

            await driver.InputAsync(prefix);
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(30));
            await driver.InputAsync("\u0003x");
            CollectionAssert.AreEqual(new[] { ("c", KeyModifiers.Control), ("x", KeyModifiers.None) }, keys);
            Assert.IsTrue(File.Exists(upload.Path), "An interrupted APC is not an acknowledgement.");

            await driver.InputAsync(prefix + "bad\u007fy");
            CollectionAssert.AreEqual(new[] { ("c", KeyModifiers.Control), ("x", KeyModifiers.None),
                ("backspace", KeyModifiers.None), ("y", KeyModifiers.None) }, keys);

            await driver.InputAsync(prefix + "OK\x1b");
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(30));
            await driver.InputAsync("\t");
            Assert.AreEqual(("tab", KeyModifiers.None), keys[^1], "An interrupted ST must not turn a control key into Alt+key.");
            Assert.IsTrue(File.Exists(upload.Path));

            string literal = prefix + "\u0003";
            await driver.InputAsync("\x1b[200~" + literal + "\x1b[201~");
            CollectionAssert.AreEqual(new[] { literal }, pastes);
            Assert.HasCount(5, keys, "The same bytes inside bracketed paste must remain literal.");

            await driver.InputAsync("\x1b");
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(30));
            await driver.InputAsync("_");
            await driver.AdvanceAsync(TimeSpan.FromMilliseconds(30));
            CollectionAssert.AreEqual(new[] { ("c", KeyModifiers.Control), ("x", KeyModifiers.None),
                ("backspace", KeyModifiers.None), ("y", KeyModifiers.None), ("tab", KeyModifiers.None), ("escape", KeyModifiers.None) }, keys);
            await driver.DispatchAsync(driver.Host.CancelKittyImageTransport);
            await driver.InputAsync("z");
            CollectionAssert.AreEqual(new[] { ("c", KeyModifiers.Control), ("x", KeyModifiers.None),
                ("backspace", KeyModifiers.None), ("y", KeyModifiers.None), ("tab", KeyModifiers.None), ("escape", KeyModifiers.None),
                ("_", KeyModifiers.None), ("z", KeyModifiers.None) }, keys);
            Assert.IsFalse(File.Exists(upload.Path));
            Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
        }
        finally { temp.Delete(recursive: true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow(TerminalInputParserMode.Managed, false)]
    [DataRow(TerminalInputParserMode.Managed, true)]
    [DataRow(TerminalInputParserMode.Native, false)]
    [DataRow(TerminalInputParserMode.Native, true)]
    [DataRow(TerminalInputParserMode.Shadow, false)]
    [DataRow(TerminalInputParserMode.Shadow, true)]
    public async Task FreshKittyReplyCannotSwallowCtrlCAfterCancellingTransport(TerminalInputParserMode parser, bool beforeCleanup)
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("opentui-image-");
        try
        {
            await using HostedRuntimeDriver driver = new(terminal: true, options: Options(temp, parser) with { ExitOnCtrlC = true });
            ImageRenderableTests.AddImage(driver, ImageProtocol.Kitty);
            var session = driver.Host.Context.Session;
            await StartAsync(driver);
            await AnswerProbeAsync(driver, FilePackets(session.TakeMemoryOutput()));
            await driver.AdvanceAsync();
            FilePacket upload = FilePackets(session.TakeMemoryOutput()).Single();
            Assert.IsTrue(File.Exists(upload.Path));

            byte[] ctrlC = [3];
            long timestamp = driver.Clock.GetTimestamp();
            driver.Host.InputReceived += bytes =>
            {
                if (bytes.Span.SequenceEqual(ctrlC)) Assert.AreEqual(timestamp, driver.Clock.GetTimestamp());
            };
            await driver.InputAsync($"\x1b_Gi={upload.Id};");
            await driver.DispatchAsync(() =>
            {
                driver.Host.CancelKittyImageTransport();
                Assert.IsFalse(File.Exists(upload.Path));
                if (beforeCleanup) driver.Host.InjectInput(ctrlC.AsMemory());
            });
            if (!beforeCleanup) await driver.InputAsync(ctrlC.AsMemory());

            Assert.IsTrue(driver.InputDisposed, "Ctrl+C must stop the real hosted input even though the APC has not timed out.");
            Assert.AreEqual(TerminalState.Restored, session.TerminalState);
            Assert.IsEmpty(driver.Host.DrainInputParserDifferences().Differences);
        }
        finally { temp.Delete(recursive: true); }
    }

    [TestMethod]
    [OSCondition(OperatingSystems.Linux)]
    public async Task ReassigningFileModeDoesNotConsumeTheRetryAfterExpiry()
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory("opentui-image-");
        try
        {
            await using HostedRuntimeDriver driver = new(terminal: true, options: Options(temp, TerminalInputParserMode.Native));
            ImageRenderableTests.AddImage(driver, ImageProtocol.Kitty);
            var session = driver.Host.Context.Session;
            await StartAsync(driver);
            await driver.AdvanceAsync(TimeSpan.FromSeconds(1)); // Let startup service windows settle before testing a static frame.
            await AnswerProbeAsync(driver, FilePackets(session.TakeMemoryOutput()));
            await driver.AdvanceAsync();
            FilePacket upload = FilePackets(session.TakeMemoryOutput()).Single();
            Assert.IsTrue(File.Exists(upload.Path));
            int frames = await driver.ReadAsync(() => driver.Frames.Count);

            await driver.DispatchAsync(() =>
            {
                driver.Clock.Advance(TimeSpan.FromSeconds(5));
                session.Pump(); // Native pump expires the lease; the queued poll has yet to deliver retry demand.
                Assert.AreEqual(KittyFileState.Timeout, session.KittyImageTransportStatus.FileState);
                Assert.AreEqual(0u, session.RendererState.ImageUploadsPending);
                driver.Host.KittyImageTransport = KittyImageTransport.File;
                Assert.AreEqual(0u, session.RendererState.ImageUploadsPending, "Same-mode assignment must leave invalidation to the poll that requests its frame.");
            });
            await driver.AdvanceAsync();
            Assert.IsFalse(File.Exists(upload.Path));
            Assert.AreEqual(frames + 1, await driver.ReadAsync(() => driver.Frames.Count));
            Assert.AreEqual(KittyImageEncoding.Png, session.KittyImageTransportStatus.Effective);
            StringAssert.Contains(Encoding.ASCII.GetString(session.TakeMemoryOutput()), "\x1b_Ga=t,f=100,");
        }
        finally { temp.Delete(recursive: true); }
    }

    private static CliRendererOptions Options(DirectoryInfo temp, TerminalInputParserMode parser) => new()
    {
        Remote = false,
        Environment = new Dictionary<string, string> { ["TMPDIR"] = temp.FullName, ["TERM"] = "xterm-256color" },
        Input = new() { ParserMode = parser },
        KittyImageTransport = KittyImageTransport.File,
    };

    private static async Task StartAsync(HostedRuntimeDriver driver)
    {
        await driver.StartAsync();
        await driver.InputAsync("\x1b[?1;2c");
        await driver.WaitForAsync(() => driver.Host.KittyImageTransportStatus.FileState == KittyFileState.Probing,
            HostedRuntimeDriver.DefaultMaxPasses);
    }

    private static async Task AnswerProbeAsync(HostedRuntimeDriver driver, FilePacket[] probe, bool slowReply = false)
    {
        Assert.HasCount(2, probe);
        Assert.AreEqual('q', probe[0].Action);
        Assert.AreEqual('t', probe[1].Action);
        Assert.AreEqual(probe[0].Path, probe[1].Path);
        Assert.IsTrue(File.Exists(probe[0].Path));
        await driver.InputAsync(Reply(probe[0].Id));
        Assert.IsTrue(File.Exists(probe[0].Path), "The query alone does not prove file uploads are acknowledged.");
        if (slowReply) await SendSlowAckAsync(driver, probe[1].Id);
        else await driver.InputAsync(Reply(probe[1].Id));
        Assert.AreEqual(KittyFileState.Ready, driver.Host.KittyImageTransportStatus.FileState);
        Assert.IsFalse(File.Exists(probe[0].Path));
    }

    private static async Task SendSlowAckAsync(HostedRuntimeDriver driver, uint id, string followingKey = "")
    {
        string response = Reply(id);
        await driver.InputAsync(response[..5]);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(30));
        await driver.InputAsync(response[5..^1]);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(30));
        await driver.InputAsync(response[^1..] + followingKey);
    }

    private static string Reply(uint id) => $"\x1b_Gi={id};OK\x1b\\";
    private readonly record struct FilePacket(char Action, uint Id, string Path);

    private static FilePacket[] FilePackets(byte[] wire) => Regex.Matches(Encoding.ASCII.GetString(wire),
        "\x1b_Ga=([qt]),t=f,[^;]*,i=([0-9]+),q=0;([A-Za-z0-9+/=]+)\x1b\\\\")
        .Select(match => new FilePacket(match.Groups[1].Value[0], uint.Parse(match.Groups[2].Value),
            Encoding.UTF8.GetString(Convert.FromBase64String(match.Groups[3].Value)))).ToArray();
}
