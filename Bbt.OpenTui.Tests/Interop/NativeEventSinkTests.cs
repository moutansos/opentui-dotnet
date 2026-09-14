using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bbt.OpenTui.Tests.Interop;

[TestClass]
public sealed unsafe class NativeEventSinkTests
{
    private delegate void Capture(byte* name, uint nameLength, byte* data, uint dataLength);

    [TestMethod]
    public void InterruptedLockAcquisitionDoesNotEscapeCallback()
    {
        using var sink = new NativeEventSink();
        var state = typeof(NativeEventSink).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sink)!;
        var callback = (Delegate)state.GetType().GetField("Callback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;
        var capture = callback.Method.CreateDelegate<Capture>(callback.Target);
        var gate = state.GetType().GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;
        Exception? escaped = null;
        var thread = new Thread(() =>
        {
            byte name = (byte)'e';
            try { capture(&name, 1, null, 0); }
            catch (Exception ex) { escaped = ex; }
        }) { IsBackground = true };

        try
        {
            lock (gate)
            {
                thread.Start();
                Assert.IsTrue(SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(5)), "Callback did not wait for the state lock.");
                thread.Interrupt();
                Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(5)), "Interrupted callback did not return.");
            }
        }
        finally
        {
            thread.Join(TimeSpan.FromSeconds(5));
        }

        Assert.IsNull(escaped, "Lock acquisition exceptions must not escape into native code.");
        Assert.AreEqual(0, sink.Drain().Count);
        byte validName = (byte)'e';
        capture(&validName, 1, null, 0);
        Assert.AreEqual(1, sink.Drain().Count);
    }

    [TestMethod]
    public void CallbackFaultClearsQueueAndPermanentlyPreservesOriginalError()
    {
        using var sink = new NativeEventSink();
        // Invoke the actual managed callback with invalid lengths; native producers
        // cannot reliably trigger a capture failure with their normal payloads.
        var state = typeof(NativeEventSink).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sink)!;
        var callback = (Delegate)state.GetType().GetField("Callback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;
        var capture = callback.Method.CreateDelegate<Capture>(callback.Target);
        var events = (Queue<NativeEvent>)state.GetType().GetField("events", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;
        byte name = (byte)'e';
        byte data = 42;
        capture(&name, 1, &data, 1);
        Assert.AreEqual(1, events.Count);

        // Checked conversion fails before dereferencing an oversized span.
        capture(&name, uint.MaxValue, &data, 1);
        Assert.AreEqual(0, events.Count);
        var failure = Assert.ThrowsExactly<InvalidOperationException>(() => sink.Drain());
        Assert.AreEqual("Native event capture failed.", failure.Message);
        Assert.IsInstanceOfType<OverflowException>(failure.InnerException);

        for (int i = 0; i < 100; i++) capture(&name, 1, &data, 1);
        Assert.AreEqual(0, events.Count);

        capture(&name, 1, &data, uint.MaxValue);
        var repeated = Assert.ThrowsExactly<InvalidOperationException>(() => sink.Drain());
        Assert.AreSame(failure.InnerException, repeated.InnerException);
        Assert.AreEqual(0, events.Count);
    }
}
