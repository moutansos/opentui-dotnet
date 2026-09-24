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
        using NativeEventSink sink = new();
        object state = typeof(NativeEventSink).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sink)!;
        Delegate callback = (Delegate)state.GetType().GetField("Callback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;
        Capture capture = callback.Method.CreateDelegate<Capture>(callback.Target);
        // Must be typed as Lock: reading it as object would take an unrelated
        // monitor and never block the callback.
        Lock gate = (Lock)state.GetType().GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;

        Exception? escaped = null;
        Thread thread = new(() =>
        {
            byte name = (byte)'e';

            try
            {
                capture(&name, 1, null, 0);
            }
            catch (Exception ex)
            {
                escaped = ex;
            }
        })
        { IsBackground = true };

        try
        {
            using (gate.EnterScope())
            {
                thread.Start();
                Assert.IsTrue(
                    SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(5)),
                    "Callback did not wait for the state lock.");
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
        using NativeEventSink sink = new();
        // Invoke the actual managed callback with invalid lengths; native producers
        // cannot reliably trigger a capture failure with their normal payloads.
        object state = typeof(NativeEventSink).GetField("state", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sink)!;
        Delegate callback = (Delegate)state.GetType().GetField("Callback", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;
        Capture capture = callback.Method.CreateDelegate<Capture>(callback.Target);
        Queue<NativeEvent> events = (Queue<NativeEvent>)state.GetType().GetField("events", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(state)!;

        byte name = (byte)'e';
        byte data = 42;
        capture(&name, 1, &data, 1);

        Assert.AreEqual(1, events.Count);

        // Checked conversion fails before dereferencing an oversized span.
        capture(&name, uint.MaxValue, &data, 1);

        Assert.AreEqual(0, events.Count);

        InvalidOperationException failure = Assert.ThrowsExactly<InvalidOperationException>(() => sink.Drain());

        Assert.AreEqual("Native event capture failed.", failure.Message);
        Assert.IsInstanceOfType<OverflowException>(failure.InnerException);

        for (int i = 0; i < 100; i++)
            capture(&name, 1, &data, 1);

        Assert.AreEqual(0, events.Count);

        capture(&name, 1, &data, uint.MaxValue);

        InvalidOperationException repeated = Assert.ThrowsExactly<InvalidOperationException>(() => sink.Drain());

        Assert.AreSame(failure.InnerException, repeated.InnerException);
        Assert.AreEqual(0, events.Count);
    }
}
