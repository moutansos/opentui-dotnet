using Bbt.OpenTui.Input;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Testing;

public sealed record TestRendererOptions
{
    public int Width { get; init; } = 80;
    public int Height { get; init; } = 24;
    public int TargetFps { get; init; } = 10;
    public SceneTestMode SceneMode { get; init; } = SceneTestMode.Verify;
    public TestKeyboardMode KeyboardMode { get; init; }
    public TerminalInputParserMode ParserMode { get; init; }
}

/// <summary>Runs a real <see cref="CliRenderer"/> with a manual clock, synthetic input and memory output.</summary>
public sealed class TestRenderer : IAsyncDisposable
{
    internal const int DefaultMaxPasses = HostedRuntimeDriver.DefaultMaxPasses;
    private readonly HostedRuntimeDriver driver;
    private volatile bool disposed;
    internal bool IsDisposed => disposed;

    private TestRenderer(HostedRuntimeDriver driver, TestKeyboardMode keyboardMode)
    {
        this.driver = driver;
        Keyboard = new(this, keyboardMode);
        Mouse = new(this);
    }

    public CliRenderer Renderer => driver.Host;
    public ManualTimeProvider Clock => driver.Clock;
    public TestKeyboard Keyboard { get; }
    public TestMouse Mouse { get; }

    /// <summary>Creates a memory Session and starts the host, including its initial presentation.</summary>
    public static async Task<TestRenderer> CreateAsync(TestRendererOptions? options = null)
    {
        options ??= new();
        if (!Enum.IsDefined(options.KeyboardMode) || !Enum.IsDefined(options.ParserMode))
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown test keyboard or parser mode.");
        ArgumentOutOfRangeException.ThrowIfLessThan(options.TargetFps, 1, nameof(options.TargetFps));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.TargetFps, 1000, nameof(options.TargetFps));
        HostedRuntimeDriver driver = new(options.Width, options.Height, sceneMode: options.SceneMode, targetFps: options.TargetFps,
            options: new() { ScreenMode = ScreenMode.MainScreen, DebugOverlayEnabled = false, Input = new() { ParserMode = options.ParserMode } },
            headlessKittyInput: options.KeyboardMode == TestKeyboardMode.Kitty, recordHistory: false, trackVisualChanges: true,
            verifyTimerDisposal: false); // Public callers may own timers on the exposed clock.
        try
        {
            await driver.StartAsync();
            return new(driver, options.KeyboardMode);
        }
        catch (Exception primary)
        {
            try { await driver.DisposeAsync(); }
            catch (Exception cleanup) when (!ReferenceEquals(primary, cleanup)) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    /// <summary>Runs a synchronous mutation on the UI owner and drains ready owner work without advancing time.</summary>
    public Task DispatchAsync(Action action)
    {
        VerifyCaller();
        return driver.DispatchAsync(action);
    }

    /// <summary>Reads application state on the UI owner without advancing time.</summary>
    public Task<T> ReadAsync<T>(Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        VerifyCaller();
        return driver.ReadAsync(read);
    }

    /// <summary>Delivers a terminal byte chunk through the host input source. Partial reports can remain pending.</summary>
    public Task SendInputAsync(ReadOnlyMemory<byte> bytes)
    {
        VerifyCaller();
        return driver.InputAsync(bytes);
    }

    /// <summary>Reports a new size in terminal cells. Use a wait helper to ensure a resized frame has presented.</summary>
    public Task ResizeAsync(int width, int height)
    {
        VerifyCaller();
        OptimizedBuffer.Dimensions(width, height);
        return driver.ResizeAsync(width, height);
    }

    /// <summary>Advances the clock on the UI owner and drains the resulting ready work.</summary>
    public Task AdvanceAsync(TimeSpan amount)
    {
        VerifyCaller();
        return driver.AdvanceAsync(amount);
    }

    /// <summary>Requests a scheduled render and returns after a new native frame reaches the memory sink.</summary>
    public Task<FrameSnapshot> RenderOnceAsync(int maxPasses = DefaultMaxPasses)
    {
        VerifyCaller();
        return driver.RenderOnceAsync(maxPasses);
    }

    /// <summary>Reads the last delivered frame. Does not render, advance time or wait for pending output.</summary>
    public Task<FrameSnapshot> CaptureAsync()
    {
        VerifyCaller();
        return driver.CaptureAsync();
    }

    /// <summary>Drains finite ready and paced work, including input timers. Future animation alarms alone are idle.</summary>
    public async Task FlushAsync(int maxPasses = DefaultMaxPasses)
    {
        VerifyCaller();
        await driver.RunUntilIdleAsync(maxPasses);
    }

    /// <summary>Waits for quiescence or a streak of presentations with zero native cell updates.</summary>
    public Task WaitForVisualIdleAsync(int quietFrames = 1, int maxPasses = DefaultMaxPasses)
    {
        VerifyCaller();
        return driver.WaitForVisualIdleAsync(quietFrames, maxPasses);
    }

    /// <summary>Checks a synchronous, read-only predicate on the UI owner while there is work to drive.</summary>
    public Task WaitForAsync(Func<bool> predicate, int maxPasses = DefaultMaxPasses)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        VerifyCaller();
        return driver.WaitForAsync(predicate, maxPasses);
    }

    /// <summary>Checks distinct presented snapshots on the test side and returns the first match.</summary>
    public Task<FrameSnapshot> WaitForFrameAsync(Func<FrameSnapshot, bool> predicate, int maxPasses = DefaultMaxPasses)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        VerifyCaller();
        return driver.WaitForFrameAsync(predicate, maxPasses);
    }

    internal void VerifyCaller()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Renderer.CheckAccess()) throw new InvalidOperationException("Drive the test renderer from the test, outside UI callbacks.");
    }

    public ValueTask DisposeAsync()
    {
        if (IsDisposed) return ValueTask.CompletedTask;
        VerifyCaller();
        disposed = true;
        return driver.DisposeAsync();
    }
}
