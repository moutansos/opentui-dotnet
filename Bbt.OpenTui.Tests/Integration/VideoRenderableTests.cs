using System.Text;
using System.Text.RegularExpressions;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class VideoRenderableTests
{
    private static readonly string Clip = Fixture("testsrc-160x90-24fps-2s.mp4");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task PlaysToEndWithMonotonicOwnerEventsAndDifferentPresentedFrames()
    {
        // Native video uses its own wall clock. Wait for the production playback event, not test-clock advances.
        await using HostedRuntimeDriver driver = new(width: 28, height: 7, targetFps: 30, realTime: true);
        RenderContext scene = driver.Host.Context;
        VideoRenderable video = new(scene)
        {
            AudioEnabled = false, Autoplay = true, MaxFps = 24, Fit = ImageFit.Fill,
            Layout = new() { Width = 28, Height = 6, FlexShrink = 0 },
        };
        BoxRenderable viewport = new(scene) { Layout = new() { Width = 24, Height = 5, Overflow = Overflow.Hidden } };
        viewport.Add(video);
        scene.Root.Add(viewport);
        List<string> events = [];
        List<TimeSpan> times = [];
        List<TimeSpan> decodedPts = [];
        FrameSnapshot? first = null;
        HashSet<string>? firstColors = null;
        bool changed = false;
        TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        video.Ready += (_, metadata) =>
        {
            Assert.IsTrue(driver.Host.CheckAccess());
            Assert.AreEqual(new VideoMetadata(160, 90, 24, TimeSpan.FromSeconds(2), true), metadata);
            events.Add("ready");
        };
        video.Played += (_, _) => { Assert.IsTrue(driver.Host.CheckAccess()); events.Add("play"); };
        video.TimeUpdated += (_, time) =>
        {
            Assert.IsTrue(driver.Host.CheckAccess());
            times.Add(time);
            Assert.IsFalse(video.State.IsAudioClockActive);
            Assert.IsFalse(video.State.IsBuffering);
        };
        video.Ended += (_, _) =>
        {
            Assert.IsTrue(driver.Host.CheckAccess());
            events.Add("end");
            ended.TrySetResult();
        };
        video.Error += (_, error) => ended.TrySetException(new InvalidOperationException(error.Detail));
        driver.Host.FrameRendered += (_, _) =>
        {
            FrameSnapshot snapshot = new(driver.Host.CaptureFrame());
            if (!snapshot[0, 0].IsImage) return;
            first ??= snapshot;
            HashSet<string> colors = TakeBlockColors(scene.Session);
            firstColors ??= colors;
            changed |= colors.Except(firstColors).Any();
            if (video.State.FrameTime is { } pts) decodedPts.Add(pts);
        };

        await driver.StartAsync();
        Assert.IsTrue(video.Open(Clip));
        await ended.Task.WaitAsync(Timeout);
        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "ready", "play", "end" }, events);
            Assert.IsTrue(times.Count >= 3);
            Assert.IsTrue(times.Zip(times.Skip(1)).All(pair => pair.First < pair.Second));
            Assert.AreEqual(video.Duration, times[^1]);
            Assert.IsTrue(video.HasEnded);
            Assert.IsFalse(video.IsPlaying);
            Assert.IsTrue(decodedPts.Distinct().Count() > 1, "Native decoder must deliver more than the opening frame.");
            Assert.IsTrue(changed, "Later native block output must contain colors absent from the opening frame.");
            Assert.IsNotNull(first);
            Assert.IsTrue(first[23, 4].IsImage);
            Assert.IsFalse(first[24, 4].IsImage);
            Assert.IsFalse(first[23, 5].IsImage);
            Assert.AreEqual(video.NativeNumber, driver.Backend!.CheckHit(23, 4));
            Assert.AreNotEqual(video.NativeNumber, driver.Backend.CheckHit(24, 4));
        });
        Assert.IsFalse((await driver.StateAsync()).FutureAnimationWake);
    }

    [TestMethod]
    public async Task PausedSeekProducesPreviewSynchronouslyAndFailedReplacementClearsIt()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        VideoRenderable video = AddVideo(driver);
        List<TimeSpan> seeks = [];
        List<VideoError> errors = [];
        int pauses = 0;
        video.Seeked += (_, time) =>
        {
            Assert.IsTrue(driver.Host.CheckAccess());
            if (time < video.Duration)
                Assert.IsTrue(video.State.HasFrame, "The painted player must finish a paused seek before notification.");
            seeks.Add(time);
        };
        video.Paused += (_, _) => { Assert.IsTrue(driver.Host.CheckAccess()); pauses++; };
        video.Error += (_, error) => { Assert.IsTrue(driver.Host.CheckAccess()); errors.Add(error); };
        Assert.IsTrue(video.Open(Clip));
        await driver.StartAsync();
        Assert.IsTrue((await driver.CaptureAsync())[0, 0].IsImage);
        HashSet<string> before = TakeBlockColors(driver.Host.Context.Session);
        await driver.DispatchAsync(() =>
        {
            video.Play();
            video.Play();
            video.Pause();
            video.Pause();
            Assert.AreEqual(1, pauses);
            video.CurrentTime = TimeSpan.FromSeconds(1);
            Assert.AreEqual(TimeSpan.FromSeconds(1), video.State.FrameTime);
            Assert.ThrowsExactly<ArgumentException>(() => video.Open("bad\0path"));
            Assert.AreEqual(Clip, video.Source);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => video.MaxFps = 0);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => video.Volume = float.NaN);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => video.AvSyncOffset = TimeSpan.FromMinutes(2));
            video.Volume = 0.25f;
            video.Muted = true;
            video.AvSyncOffset = TimeSpan.FromMilliseconds(-25);
            video.MaxFps = 12;
            video.Fit = ImageFit.Cover;
        });
        await driver.AdvanceAsync();
        Assert.IsTrue(TakeBlockColors(driver.Host.Context.Session).Except(before).Any());
        await driver.DispatchAsync(() =>
        {
            video.Loop = true;
            video.Seek(TimeSpan.FromMinutes(1));
            Assert.AreEqual(video.Duration, video.CurrentTime, "Explicit seek clamps even with looping enabled.");
            Assert.IsFalse(video.State.HasFrame, "The pin can report EOF without a frame when seeking to duration.");
            video.Seek(TimeSpan.FromSeconds(-1));
            Assert.AreEqual(TimeSpan.Zero, video.CurrentTime);
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(1), video.Duration, TimeSpan.Zero }, seeks);

            video.Play();
            string missing = Fixture("missing.mp4");
            Assert.IsFalse(video.Open(missing));
            Assert.AreEqual(missing, video.Source);
            Assert.IsFalse(video.IsReady);
            Assert.IsFalse(video.State.HasFrame);
            Assert.AreEqual(OT_VIDEO_FAILED, errors.Single().NativeError!.Status);
            Assert.AreEqual(video.LastError, errors[0].Detail);
            Assert.IsFalse(string.IsNullOrWhiteSpace(video.LastError));
            video.Play();
            Assert.HasCount(2, errors, "Play retries a failed open.");
        });
        await driver.AdvanceAsync();
        Assert.IsFalse((await driver.CaptureAsync()).Cells.Any(cell => cell.IsImage));
        Assert.IsTrue(video.Open(Clip));
        Assert.IsNull(video.LastError);
        await driver.AdvanceAsync();
        video.Seek(TimeSpan.FromSeconds(1));
        video.AudioEnabled = true; // A paused open can configure the private engine without starting a device.
        Assert.AreEqual(TimeSpan.Zero, video.CurrentTime);
        Assert.IsTrue(video.Metadata!.HasAudio);
        Assert.IsFalse(video.State.IsAudioClockActive);
        video.Close();
        Assert.IsNull(video.Source);
    }

    [TestMethod]
    public async Task DestroyDuringPendingPlaybackKeepsTheFenceAndRetiresFrameDemand()
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(width: 20, height: 6,
            output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        VideoRenderable video = AddVideo(driver);
        int updates = 0;
        video.TimeUpdated += (_, _) => updates++;
        Assert.IsTrue(video.Open(Clip));
        await driver.StartAsync();
        FrameSnapshot first = await driver.CaptureAsync();
        long heldFrame = 0;
        bool heldFramePresented = false;
        driver.Host.FrameRendered += (_, frame) =>
        {
            if (frame.FrameId == heldFrame) heldFramePresented = driver.Host.CaptureFrame()[0, 0].IsImage;
        };
        try
        {
            await driver.DispatchAsync(() =>
            {
                writable = false;
                video.Seek(TimeSpan.FromSeconds(1));
                video.Play();
            });
            await driver.AdvanceAsync();
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
                heldFrame = driver.Attempts[^1].FrameId;
                Assert.IsTrue(video.State.IsPlaying);
                Assert.IsTrue(video.State.HasFrame);
                Assert.IsTrue(first.Cells.SequenceEqual(driver.Host.CaptureFrame().Cells));
                video.Dispose();
                Assert.IsTrue(video.IsDisposed);
                Assert.ThrowsExactly<ObjectDisposedException>(() => video.Play());
            });
            int updateCount = await driver.ReadAsync(() => updates);
            int attempts = await driver.ReadAsync(() => driver.Attempts.Count);
            await driver.AdvanceAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(attempts, await driver.ReadAsync(() => driver.Attempts.Count));
            Assert.IsTrue((await driver.StateAsync()).Scheduler.WaitingForOutput);
            await driver.DispatchAsync(() => { writable = true; driver.Host.Context.Session.NotifyWritable(); });
            await driver.RunUntilIdleAsync();
            Assert.IsTrue(heldFramePresented, "Destroying the player must not revoke a committed pending frame.");
            Assert.IsFalse((await driver.CaptureAsync()).Cells.Any(cell => cell.IsImage));
            Assert.AreEqual(updateCount, await driver.ReadAsync(() => updates));
            Assert.IsFalse((await driver.StateAsync()).FutureAnimationWake);
        }
        finally { await driver.DispatchAsync(() => { writable = true; driver.Host.Context.Session.NotifyWritable(); }); }
    }

    [TestMethod]
    public async Task ADecodeFailureIsReportedFromPausedSeekAndCanBeRetried()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        VideoRenderable video = AddVideo(driver);
        List<VideoError> errors = [];
        int seeks = 0;
        video.Seeked += (_, _) => seeks++;
        video.Error += (_, error) => errors.Add(error);
        Assert.IsTrue(video.Open(Fixture("resolution-switch-160x90-to-6000x5000.mp4")));
        await driver.StartAsync();
        Assert.IsTrue((await driver.CaptureAsync())[0, 0].IsImage);
        await driver.DispatchAsync(() =>
        {
            video.Seek(TimeSpan.FromSeconds(1.25));
            Assert.AreEqual(OT_VIDEO_FAILED, errors.Single().NativeError!.Status);
            Assert.IsTrue(video.State.HasFailed);
            Assert.AreEqual(0, seeks);
            video.Seek(TimeSpan.Zero);
            Assert.IsFalse(video.State.HasFailed);
            Assert.IsTrue(video.State.HasFrame);
            Assert.AreEqual(1, seeks);
            Assert.IsNull(video.LastError);
        });
        await driver.AdvanceAsync();
        Assert.AreEqual(1, errors.Count);
    }

    [TestMethod]
    public async Task AnUnpaintedSeekCanFailLaterInNativePaintAndRaisesOneError()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        VideoRenderable video = AddVideo(driver);
        List<VideoError> errors = [];
        video.Error += (_, error) => { Assert.IsTrue(driver.Host.CheckAccess()); errors.Add(error); };
        Assert.IsTrue(video.Open(Fixture("resolution-switch-160x90-to-6000x5000.mp4")));
        video.Seek(TimeSpan.FromSeconds(1.25));
        Assert.IsFalse(video.State.HasFailed);
        await driver.StartAsync();
        Assert.IsTrue(video.State.HasFailed);
        Assert.AreEqual(video.LastError, errors.Single().Detail);
        Assert.IsNull(errors[0].NativeError, "Paint succeeded but the native player reported a decode failure flag.");
        await driver.DispatchAsync(driver.Host.RequestRender);
        await driver.AdvanceAsync();
        Assert.AreEqual(1, errors.Count);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task PausingInFrameListenersKeepsTheCompletedPaintObservation(bool pauseInPresented, bool resumeInListener)
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        CliRenderer host = driver.Host;
        VideoRenderable video = AddVideo(driver);
        List<string> notifications = [];
        void ObserveFrame(string notification, bool pauseHere)
        {
            notifications.Add(notification);
            if (!pauseHere) return;
            host.Pause();
            if (resumeInListener) host.Resume();
        }
        // Present the initial empty viewport first. The failed video paint changes no cells,
        // so its frame can present immediately, with no asynchronous output in the way.
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            host.FrameAttempted += (_, frame) =>
            {
                Assert.AreEqual(FrameStatus.Rendered, frame.Status);
                ObserveFrame("attempted", !pauseInPresented);
            };
            host.FrameRendered += (_, _) => ObserveFrame("presented", pauseInPresented);
            video.Error += (_, _) => notifications.Add("error");
            Assert.IsTrue(video.Open(Fixture("resolution-switch-160x90-to-6000x5000.mp4")));
            video.Seek(TimeSpan.FromSeconds(1.25));
        });
        await driver.AdvanceAsync();
        if (!resumeInListener)
        {
            CollectionAssert.AreEqual(new[] { "attempted", "presented" }, notifications);
            await driver.DispatchAsync(host.Resume);
        }
        await driver.RunUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { "attempted", "presented", "error" }, notifications);
        Assert.AreEqual(2, driver.Attempts.Count, "Reporting the failure does not require an additional paint.");
    }

    [TestMethod]
    public async Task PausingInAVideoListenerKeepsTheOtherPaintObservations()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 10);
        VideoRenderable first = AddVideo(driver);
        VideoRenderable second = AddVideo(driver);
        foreach (VideoRenderable video in new[] { first, second })
        {
            Assert.IsTrue(video.Open(Fixture("resolution-switch-160x90-to-6000x5000.mp4")));
            video.Seek(TimeSpan.FromSeconds(1.25));
        }
        List<VideoRenderable> errors = [];
        void ReportError(object? sender, VideoError error)
        {
            errors.Add((VideoRenderable)sender!);
            if (errors.Count == 1) driver.Host.Pause();
        }
        first.Error += ReportError;
        second.Error += ReportError;

        await driver.StartAsync();
        Assert.HasCount(1, errors);
        await driver.DispatchAsync(driver.Host.Resume);
        CollectionAssert.AreEquivalent(new[] { first, second }, errors);
        Assert.AreEqual(1, driver.Attempts.Count);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReentrantSeekSupersedesOlderNotificationsBetweenSubscribers(bool reenterOnSeeked)
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        VideoRenderable video = AddVideo(driver);
        Assert.IsTrue(video.Open(Clip));
        await driver.StartAsync();

        List<TimeSpan> received = [];
        await driver.DispatchAsync(() =>
        {
            TimeSpan outer = TimeSpan.FromSeconds(1);
            // Ensure the nested seek emits its own time update even if the outer event
            // was Seeked, before the original TimeUpdated notification started.
            video.Seek(TimeSpan.FromMilliseconds(500));
            void SeekBack(object? sender, TimeSpan time)
            {
                if (time == outer) video.Seek(TimeSpan.Zero);
            }
            if (reenterOnSeeked)
            {
                video.Seeked += SeekBack;
                video.Seeked += (_, time) => received.Add(time);
            }
            else
            {
                video.TimeUpdated += SeekBack;
                video.TimeUpdated += (_, time) => received.Add(time);
            }
            video.Seek(outer);
            Assert.AreEqual(TimeSpan.Zero, video.CurrentTime);
        });
        CollectionAssert.AreEqual(new[] { TimeSpan.Zero }, received);
    }

    [TestMethod]
    public async Task ReentrantSeekToTheSamePositionStillNotifiesLaterTimeSubscribersOnce()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        VideoRenderable video = AddVideo(driver);
        Assert.IsTrue(video.Open(Clip));
        await driver.StartAsync();
        List<TimeSpan> times = [];
        List<TimeSpan> seeks = [];
        int firstUpdates = 0;
        TimeSpan position = TimeSpan.FromSeconds(1);
        await driver.DispatchAsync(() =>
        {
            video.Seeked += (_, time) => seeks.Add(time);
            video.TimeUpdated += (_, time) => { if (++firstUpdates == 1) video.Seek(time); };
            video.TimeUpdated += (_, time) => times.Add(time);
            video.Seek(position);
        });
        Assert.AreEqual(1, firstUpdates);
        CollectionAssert.AreEqual(new[] { position, position }, seeks);
        CollectionAssert.AreEqual(new[] { position }, times);
    }

    [TestMethod]
    public async Task SeekedCanReturnToTheTimeBeingReportedWithoutCancelingItsRemainingListeners()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        VideoRenderable video = AddVideo(driver);
        Assert.IsTrue(video.Open(Clip));
        await driver.StartAsync();
        List<TimeSpan> firstTimes = [], laterTimes = [], seeks = [];
        TimeSpan original = TimeSpan.FromSeconds(1), intermediate = TimeSpan.FromSeconds(1.5);
        await driver.DispatchAsync(() =>
        {
            video.Seeked += (_, time) =>
            {
                seeks.Add(time);
                if (time == intermediate) video.Seek(original);
            };
            video.TimeUpdated += (_, time) =>
            {
                firstTimes.Add(time);
                if (firstTimes.Count == 1) video.Seek(intermediate);
            };
            video.TimeUpdated += (_, time) => laterTimes.Add(time);
            video.Seek(original);
            Assert.AreEqual(original, video.CurrentTime);
        });
        CollectionAssert.AreEqual(new[] { original, intermediate, original }, seeks);
        CollectionAssert.AreEqual(new[] { original }, firstTimes);
        CollectionAssert.AreEqual(new[] { original }, laterTimes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReentrantUnhostedRenderKeepsEndAfterAllFinalTimeListeners(bool seekToEnd)
    {
        using RenderContext scene = new(20, 6);
        using VideoRenderable video = new(scene) { AudioEnabled = false, Visible = false };
        scene.Root.Add(video);
        await scene.Render().Presentation;
        Assert.IsTrue(video.Open(Clip));
        TimeSpan duration = video.Duration;
        video.Seek(duration - TimeSpan.FromMilliseconds(50));
        video.Play();
        List<string> notifications = [];
        video.TimeUpdated += (_, time) =>
        {
            Assert.AreEqual(duration, time);
            notifications.Add("time-1");
            Assert.AreEqual(FrameStatus.Rendered, scene.Render().Status, "Nested paint should not wait for any output.");
            notifications.Add("nested render returned");
        };
        video.TimeUpdated += (_, _) => notifications.Add("time-2");
        video.Ended += (_, _) => notifications.Add("end");

        if (seekToEnd) video.Seek(duration);
        else
        {
            // Advancing the managed clock cannot end native playback. Query native state
            // until the condition holds, then let caller-driven rendering deliver the events.
            Assert.IsTrue(SpinWait.SpinUntil(() => video.HasEnded, Timeout));
            await scene.Render().Presentation;
        }
        CollectionAssert.AreEqual(new[] { "time-1", "nested render returned", "time-2", "end" }, notifications);
        await scene.Render().Presentation;
        Assert.HasCount(4, notifications, "The nested observation must not deliver a duplicate Ended.");
    }

    [TestMethod]
    public async Task ReentrantEndObservationFollowsTheTimeUpdateThatSupersededAnOlderOne()
    {
        using RenderContext scene = new(20, 6);
        using VideoRenderable video = new(scene) { AudioEnabled = false, Visible = false };
        scene.Root.Add(video);
        await scene.Render().Presentation;
        Assert.IsTrue(video.Open(Clip));
        TimeSpan duration = video.Duration;
        List<string> notifications = [];
        video.Seeked += (_, time) =>
        {
            if (time != duration) return;
            notifications.Add("seek to end");
            Assert.AreEqual(FrameStatus.Rendered, scene.Render().Status);
            notifications.Add("nested render returned");
        };
        video.TimeUpdated += (_, time) =>
        {
            if (time == duration) notifications.Add("final time-1");
            else
            {
                notifications.Add("earlier time-1");
                video.Seek(duration);
            }
        };
        video.TimeUpdated += (_, time) => notifications.Add(time == duration ? "final time-2" : "earlier time-2");
        video.Ended += (_, _) => notifications.Add("end");

        video.Play();
        video.Seek(TimeSpan.FromMilliseconds(200));
        CollectionAssert.AreEqual(new[] { "earlier time-1", "seek to end", "nested render returned", "final time-1", "final time-2", "end" }, notifications);
    }

    [TestMethod]
    [DataRow("resume")]
    [DataRow("stop")]
    [DataRow("seek")]
    [DataRow("replace")]
    public async Task FinalTimeListenerCanInterruptEndDelivery(string interruption)
    {
        await using HostedRuntimeDriver driver = new(targetFps: 30, realTime: true);
        CliRenderer host = driver.Host;
        VideoRenderable video = AddVideo(driver);
        List<string> events = [];
        TaskCompletionSource reachedEndTime = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.IsTrue(video.Open(Clip));
        TimeSpan duration = video.Duration;
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            video.Seek(duration - TimeSpan.FromMilliseconds(10));
            video.TimeUpdated += (_, time) =>
            {
                if (time != duration) return;
                events.Add("time-1");
                if (interruption == "stop") host.Stop();
                else host.Pause();
                reachedEndTime.TrySetResult();
            };
            video.TimeUpdated += (_, time) => { if (time == duration) events.Add("time-2"); };
            video.Ended += (_, _) =>
            {
                events.Add("end-1");
                if (interruption == "resume")
                {
                    host.Pause();
                    host.Post(() => events.Add("owner turn"));
                    host.Resume();
                }
            };
            video.Ended += (_, _) => events.Add("end-2");
            video.Play();
        });
        await reachedEndTime.Task.WaitAsync(Timeout);
        if (interruption == "stop")
        {
            await driver.JoinAsync();
            CollectionAssert.AreEqual(new[] { "time-1" }, events);
            return;
        }
        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "time-1" }, events);
            if (interruption == "seek") video.Seek(TimeSpan.Zero);
            if (interruption == "replace") Assert.IsTrue(video.Open(Clip));
            host.Resume();
            CollectionAssert.AreEqual(new[] { "time-1" }, events, "Resume cannot invoke listeners inline.");
        });
        string[] expected = interruption == "resume" ? ["time-1", "time-2", "end-1", "owner turn", "end-2"] : ["time-1"];
        CollectionAssert.AreEqual(expected, events);
    }

    [TestMethod]
    public async Task ReadyThatSeeksThenThrowsClearsAutoplayForThatPlayer()
    {
        await using HostedRuntimeDriver driver = new();
        VideoRenderable video = AddVideo(driver);
        video.Autoplay = true;
        InvalidOperationException observer = new("ready observer failure");
        video.Ready += (_, _) => { video.Seek(TimeSpan.FromSeconds(1)); throw observer; };
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(observer, Assert.ThrowsExactly<InvalidOperationException>(() => video.Open(Clip)));
            Assert.IsTrue(video.IsReady);
            Assert.IsFalse(video.State.IsPlaying);
            Assert.IsFalse(video.IsPlaying, "Failed Ready must not leave an autoplay request for the same player.");
            Assert.AreEqual(TimeSpan.FromSeconds(1), video.CurrentTime);
        });
    }

    [TestMethod]
    public async Task ThrowingReadyForAnOldPlayerLeavesTheReplacementPlaying()
    {
        await using HostedRuntimeDriver driver = new();
        VideoRenderable video = AddVideo(driver);
        video.Autoplay = true;
        InvalidOperationException observer = new("old ready observer failure");
        VideoMetadata? replacement = null;
        int opens = 0;
        video.Ready += (_, metadata) =>
        {
            if (++opens == 2) { replacement = metadata; return; }
            Assert.IsTrue(video.Open(Clip));
            throw observer;
        };
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(observer, Assert.ThrowsExactly<InvalidOperationException>(() => video.Open(Clip)));
            Assert.IsNotNull(replacement);
            Assert.AreSame(replacement, video.Metadata);
            Assert.IsTrue(video.State.IsPlaying);
        });
    }

    [TestMethod]
    public async Task HiddenVideoLoopsAndReadyHandlersCanReplaceOrCancelAutoplay()
    {
        await using HostedRuntimeDriver driver = new(targetFps: 30, realTime: true);
        VideoRenderable video = AddVideo(driver);
        int ready = 0, played = 0;
        List<VideoMetadata> delivered = [];
        video.Ready += (_, _) =>
        {
            if (++ready == 1) Assert.IsTrue(video.Open(Clip));
            else video.Pause();
        };
        video.Ready += (_, metadata) => delivered.Add(metadata);
        video.Played += (_, _) => played++;
        video.Autoplay = true;
        Assert.IsTrue(video.Open(Clip));
        Assert.AreEqual(2, ready);
        Assert.AreEqual(0, played);
        Assert.AreSame(video.Metadata, delivered.Single(), "The second listener must only see the replacement source.");
        await driver.StartAsync();

        TaskCompletionSource wrapped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan previous = TimeSpan.Zero;
        await driver.DispatchAsync(() =>
        {
            video.Visible = false;
            video.Loop = true;
            video.Seek(video.Duration - TimeSpan.FromMilliseconds(250));
            previous = video.CurrentTime;
            video.TimeUpdated += (_, time) =>
            {
                if (time < previous) wrapped.TrySetResult();
                previous = time;
            };
            video.Ended += (_, _) => wrapped.TrySetException(new InvalidOperationException("Looping video ended."));
            video.Play();
        });
        await wrapped.Task.WaitAsync(Timeout);
        Assert.IsTrue(video.IsPlaying);
        Assert.IsFalse(video.HasEnded);
        Assert.IsFalse((await driver.CaptureAsync()).Cells.Any(cell => cell.IsImage));
    }

    [TestMethod]
    public async Task BorrowedSceneKeepsPlayingAcrossHostsAndSuccessfulReplacement()
    {
        using RenderContext scene = new(20, 6);
        await using HostedRuntimeDriver first = new(borrowedScene: scene);
        await using HostedRuntimeDriver second = new(borrowedScene: scene);
        VideoRenderable video = AddVideo(first);
        video.Loop = true;
        int plays = 0;
        video.Played += (_, _) => plays++;
        video.Play();
        Assert.IsTrue(video.IsPlaying);
        Assert.IsFalse(video.State.IsPlaying, "Play before open only records intent.");
        Assert.IsTrue(video.Open(Clip));
        await first.StartAsync();
        Assert.IsTrue((await first.StateAsync()).FutureAnimationWake);
        await first.StopAsync();
        Assert.AreEqual(0, first.Clock.PendingTimers);
        Assert.IsTrue(video.IsPlaying);

        await second.StartAsync();
        Assert.IsTrue((await second.StateAsync()).FutureAnimationWake);
        await second.DispatchAsync(() =>
        {
            Assert.IsTrue(video.Open(Clip));
            Assert.IsTrue(video.State.IsPlaying);
            Assert.AreEqual(2, plays);
            video.Close();
        });
        await second.AdvanceAsync();
        Assert.IsFalse((await second.StateAsync()).FutureAnimationWake);
    }

    private static VideoRenderable AddVideo(HostedRuntimeDriver driver)
    {
        RenderContext scene = driver.Host.Context;
        VideoRenderable video = new(scene) { AudioEnabled = false, Fit = ImageFit.Fill, Layout = new() { Width = 16, Height = 4 } };
        scene.Root.Add(video);
        return video;
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static HashSet<string> TakeBlockColors(NativeSession session) =>
        Regex.Matches(Encoding.UTF8.GetString(session.TakeMemoryOutput()), @"(?:38|48);2;\d+;\d+;\d+")
            .Select(match => match.Value).ToHashSet();
}
