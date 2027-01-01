using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine.TestTools;
using YuiPhysicalAI.LocalAI;
using YuiPhysicalAI.UI;

namespace YuiPhysicalAI.Tests
{
    public sealed class YuiSpeechCancellationTests
    {
        [Test]
        public void StopReleasesGeneratedClipBeforeTheSpeechContinuationRuns()
        {
            var owner = new UnityEngine.GameObject("InactiveChat");
            owner.SetActive(false);
            var player = new UnityEngine.GameObject("Speech");
            var clip = UnityEngine.AudioClip.Create("generated", 800, 1, 8000, false);
            try
            {
                var source = player.AddComponent<UnityEngine.AudioSource>();
                source.clip = clip;
                var panel = owner.AddComponent<YuiChatPanel>();
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(YuiChatPanel).GetField("audioSource", fields).SetValue(panel, source);
                var stop = typeof(YuiChatPanel).GetMethod("StopRealtimeAudioPlayback", fields);
                stop.Invoke(panel, null);
                Assert.IsTrue(source.clip == null);
                Assert.IsTrue(clip == null, "Detaching a generated clip alone leaks its native audio data.");
                stop.Invoke(panel, null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
                UnityEngine.Object.DestroyImmediate(player);
                if (clip != null) UnityEngine.Object.DestroyImmediate(clip);
            }
        }

        // EditMode test frames can run without pumping Unity's Player context.
        // Exercise the actual marshalled continuations with a controlled caller queue.
        private sealed class CallerContext : SynchronizationContext
        {
            private readonly Queue<Action> queue = new Queue<Action>();
            public override void Post(SendOrPostCallback callback, object state)
            { lock (queue) queue.Enqueue(() => callback(state)); }
            public void Pump()
            {
                for (var count = 0; count < 100; count++)
                {
                    Action action;
                    lock (queue) { if (queue.Count == 0) return; action = queue.Dequeue(); }
                    action();
                }
            }
            public Task<YuiPlatformSpeechTranscriptionResult> Start(Func<CancellationToken, Task<bool>> permission,
                Action<string> start, Action<string> cancel, CancellationToken token)
            {
                var previous = Current;
                try { SetSynchronizationContext(this); return YuiAndroidSpeechRecognizer.RunRecognitionAsync(permission, start, cancel, token); }
                finally { SetSynchronizationContext(previous); }
            }
        }
        private static void Result(string id, string text) => YuiAndroidSpeechRecognizer.CompleteNativeResult(
            JsonConvert.SerializeObject(new { request_id = id, message = text }));

        [UnityTest]
        public IEnumerator StopReturnsBeforeSynthesisFinishesAndDisposesLateClip()
        {
            using var stop = new CancellationTokenSource();
            var caller = new CallerContext();
            var pending = new TaskCompletionSource<UnityEngine.AudioClip>();
            var previous = SynchronizationContext.Current;
            var method = typeof(YuiChatPanel).GetMethod("AwaitSpeechClipAsync", BindingFlags.Static | BindingFlags.NonPublic);
            Task task;
            try
            {
                SynchronizationContext.SetSynchronizationContext(caller);
                task = (Task)method.Invoke(null, new object[] { pending.Task, stop.Token });
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            stop.Cancel();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!task.IsCompleted && DateTime.UtcNow < deadline) { caller.Pump(); yield return null; }
            Assert.IsTrue(task.IsCanceled, "An uncooperative speech engine must not hold the composer.");
            var clip = UnityEngine.AudioClip.Create("late", 800, 1, 8000, false);
            try
            {
                pending.SetResult(clip);
                while (clip != null && DateTime.UtcNow < deadline) { caller.Pump(); yield return null; }
                Assert.IsTrue(clip == null, "Discard the stale clip without attaching it to the speaker.");
            }
            finally { if (clip != null) UnityEngine.Object.DestroyImmediate(clip); }
        }

        [UnityTest]
        public IEnumerator AndroidStopWithoutNativeCallbackAllowsNextRequestAndRejectsLateResult()
        {
            using var stop = new CancellationTokenSource();
            var caller = new CallerContext();
            string firstId = null, secondId = null;
            var first = caller.Start(_ => Task.FromResult(true),
                id => firstId = id, _ => { }, stop.Token);
            Assert.IsNotNull(firstId);
            stop.Cancel();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!first.IsCompleted && DateTime.UtcNow < deadline) { caller.Pump(); yield return null; }
            Assert.IsTrue(first.IsCanceled, "Stop must settle without a Java callback. Status: " + first.Status + "; exception: " + first.Exception);
            var second = caller.Start(_ => Task.FromResult(true),
                id => secondId = id, _ => { }, CancellationToken.None);
            Result(firstId, "stale transcript");
            Assert.IsFalse(second.IsCompleted, "An old callback must not complete the new recording.");
            Result(secondId, "new transcript");
            deadline = DateTime.UtcNow.AddSeconds(3);
            while (!second.IsCompleted && DateTime.UtcNow < deadline) { caller.Pump(); yield return null; }
            Assert.IsTrue(second.IsCompleted, "New result must settle.");
            Assert.AreEqual("new transcript", second.GetAwaiter().GetResult().Text);
        }

        [UnityTest]
        public IEnumerator AndroidReservesSlotWhilePermissionPending()
        {
            var permission = new TaskCompletionSource<bool>();
            var caller = new CallerContext();
            string id = null;
            var first = caller.Start(_ => permission.Task,
                value => id = value, _ => { }, CancellationToken.None);
            var second = caller.Start(_ => Task.FromResult(true),
                _ => Assert.Fail("Concurrent start must not reach JNI."), _ => { }, CancellationToken.None);
            Assert.AreEqual("busy", second.GetAwaiter().GetResult().ErrorCode);
            permission.SetResult(true);
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (id == null && DateTime.UtcNow < deadline) { caller.Pump(); yield return null; }
            Assert.IsNotNull(id);
            Result(id, "accepted");
            deadline = DateTime.UtcNow.AddSeconds(3);
            while (!first.IsCompleted && DateTime.UtcNow < deadline) { caller.Pump(); yield return null; }
            Assert.IsTrue(first.IsCompleted);
            Assert.IsTrue(first.GetAwaiter().GetResult().Ok);
        }

        [Test]
        public void AndroidExplicitStopSettlesWhilePermissionIsPending()
        {
            var caller = new CallerContext();
            var permission = new TaskCompletionSource<bool>();
            var request = caller.Start(_ => permission.Task,
                _ => Assert.Fail("Stopped permission request must not start recording."), _ => { }, CancellationToken.None);
            YuiAndroidSpeechRecognizer.Cancel();
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!request.IsCompleted && DateTime.UtcNow < deadline) { caller.Pump(); Thread.Sleep(1); }
            Assert.IsTrue(request.IsCompleted);
            Assert.AreEqual("cancelled", request.GetAwaiter().GetResult().ErrorCode);
            permission.SetResult(true);
            caller.Pump();
        }

        [Test]
        public void NativeCancelWakesActiveWorkerAndDoesNotReturnLateAudio()
        {
            using var stop = new CancellationTokenSource();
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            int ended = 0;
            var task = Task.Run(() => YuiNativeSpeechRequest.Run("owned", () =>
            {
                started.Set();
                Assert.IsTrue(release.Wait(2000), "Native cancel must wake the worker.");
                return "late audio";
            }, stop.Token, _ => { }, id => { Assert.AreEqual("owned", id); release.Set(); }, _ => Interlocked.Increment(ref ended)));
            Assert.IsTrue(started.Wait(2000));
            stop.Cancel();
            Assert.Catch<OperationCanceledException>(() => task.GetAwaiter().GetResult());
            Assert.AreEqual(1, ended);
        }

        [Test]
        public void CancellationBetweenNativeBeginAndInvokeStillCleansUp()
        {
            using var stop = new CancellationTokenSource();
            bool ended = false, cancelled = false;
            Assert.Catch<OperationCanceledException>(() => YuiNativeSpeechRequest.Run("early", () =>
            {
                Assert.Fail("Already cancelled native request must not start."); return 0;
            }, stop.Token, _ => stop.Cancel(), _ => cancelled = true, _ => ended = true));
            Assert.IsTrue(cancelled); Assert.IsTrue(ended);
        }
    }
}
