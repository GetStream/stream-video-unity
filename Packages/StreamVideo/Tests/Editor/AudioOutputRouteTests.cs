#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for output-route selection on <see cref="StreamAudioDeviceManager"/>.
    /// </summary>
    internal sealed class AudioOutputRouteTests
    {
        [SetUp]
        public void SetUp()
        {
            _logs = Substitute.For<ILogs>();
            _client = Substitute.For<IInternalStreamVideoClient>();
            _backend = new FakeAudioOutputRouteBackend();
            _routeChanges = new List<(AudioOutputRoute previous, AudioOutputRoute current)>();

            var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
            sfuFactory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _rtcSession = new SpyRtcSession(
                sfuWebSocketFactory: sfuFactory,
                logs: _logs);

            _manager = CreateManager(_backend);
            _manager.SelectedOutputRouteChanged += (previous, current) => _routeChanges.Add((previous, current));
        }

        [TearDown]
        public void TearDown()
        {
            _manager?.Dispose();
            _editorManager?.Dispose();
            _androidManager?.Dispose();
            _rtcSession?.Dispose();
        }

        [Test]
        public void When_manager_created_expect_selected_output_route_speaker()
        {
            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Default output route must stay Speaker until the app selects otherwise.");
            Assert.That(_manager.AvailableOutputRoutes, Has.Member(AudioOutputRoute.Speaker),
                "Speaker must always be an available output route.");
            Assert.That(_routeChanges, Is.Empty,
                "Creating the manager must not raise SelectedOutputRouteChanged.");
        }

        [Test]
        public void When_select_speaker_from_default_expect_backend_apply_without_event()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Selecting Speaker from the default must keep SelectedOutputRoute as Speaker.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker),
                "The first Speaker selection must apply Speaker on the backend.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(1),
                "The first Speaker selection must apply the route once.");
            Assert.That(_routeChanges, Is.Empty,
                "Selecting Speaker while it is already the reported route must not raise SelectedOutputRouteChanged.");

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);
            Assert.That(_backend.ApplyCount, Is.EqualTo(1),
                "Selecting Speaker after it was already applied must be a no-op.");
        }

        [Test]
        public void When_select_earpiece_expect_selected_route_and_event_once()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Selecting Earpiece must update SelectedOutputRoute.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Selecting Earpiece must apply the route on the backend.");
            Assert.That(_routeChanges, Has.Count.EqualTo(1),
                "Selecting a new route must raise SelectedOutputRouteChanged once.");
            Assert.That(_routeChanges[0].previous, Is.EqualTo(AudioOutputRoute.Speaker),
                "The change event must report Speaker as the previous route.");
            Assert.That(_routeChanges[0].current, Is.EqualTo(AudioOutputRoute.Earpiece),
                "The change event must report Earpiece as the current route.");

            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            Assert.That(_routeChanges, Has.Count.EqualTo(1),
                "Selecting the already selected route must not raise the event again.");
        }

        [Test]
        public void When_earpiece_unsupported_expect_throw_and_previous_route_kept()
        {
            _backend.EarpieceSupported = false;

            var exception = Assert.Throws<InvalidOperationException>(
                () => _manager.SelectOutputRoute(AudioOutputRoute.Earpiece));

            Assert.That(exception.Message, Does.Contain("Earpiece"),
                "The failure must say Earpiece is unavailable.");
            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "A failed Earpiece selection must leave the previous route selected.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "A failed Earpiece selection must not apply a route on the backend.");
            Assert.That(_routeChanges, Is.Empty,
                "A failed Earpiece selection must not raise SelectedOutputRouteChanged.");
            Assert.That(_manager.AvailableOutputRoutes, Has.No.Member(AudioOutputRoute.Earpiece),
                "Earpiece must leave AvailableOutputRoutes when the device has no receiver.");
        }

        [Test]
        public void When_headset_unavailable_expect_throw_and_previous_route_kept()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _routeChanges.Clear();

            var exception = Assert.Throws<InvalidOperationException>(
                () => _manager.SelectOutputRoute(AudioOutputRoute.Headset));

            Assert.That(exception.Message, Does.Contain("Headset"),
                "The failure must say Headset is unavailable.");
            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece),
                "A failed Headset selection must leave the previous route selected.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Earpiece),
                "A failed Headset selection must not apply Headset on the backend.");
            Assert.That(_routeChanges, Is.Empty,
                "A failed Headset selection must not raise SelectedOutputRouteChanged.");
        }

        [Test]
        public void When_headset_available_expect_headset_can_be_selected()
        {
            _backend.HeadsetAttached = true;

            Assert.That(_manager.AvailableOutputRoutes, Has.Member(AudioOutputRoute.Headset),
                "Headset must be listed while an accessory is attached.");

            _manager.SelectOutputRoute(AudioOutputRoute.Headset);

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "Selecting Headset must succeed while an accessory is attached.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Headset),
                "Selecting Headset must apply Headset on the backend.");
        }

        [Test]
        public void When_reapply_before_explicit_select_expect_backend_not_applied()
        {
            _manager.ReapplySelectedOutputRoute();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Reapply before an explicit selection must keep the default Speaker route.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Reapply before an explicit selection must not apply a route on the backend.");
        }

        [Test]
        public void When_android_reapply_expect_stored_route_applied_again()
        {
            _androidManager = CreateAndroidManager(_backend, _ => Task.CompletedTask);
            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            var applyCountAfterSelect = _backend.ApplyCount;

            _androidManager.ReapplySelectedOutputRoute();

            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Reapply must keep the stored Earpiece route.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Android reapply must apply the stored route on the backend.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterSelect + 1),
                "Android reapply must apply the stored route again.");
        }

        [Test]
        public void When_ios_reapply_expect_stored_route_not_reapplied_to_backend()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            var applyCountAfterSelect = _backend.ApplyCount;

            _manager.ReapplySelectedOutputRoute();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Reapply must keep the stored Earpiece route.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterSelect),
                "iOS resume must not reapply the route to the backend because native session reapply already restores it.");
        }

        [Test]
        public void When_headset_disconnects_while_selected_expect_fallback_to_speaker()
        {
            _backend.HeadsetAttached = true;
            _manager.SelectOutputRoute(AudioOutputRoute.Headset);
            _routeChanges.Clear();

            _backend.HeadsetAttached = false;

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Headset disconnect must fall back to Speaker.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker),
                "Headset disconnect fallback must apply Speaker on the backend.");
            Assert.That(_routeChanges, Has.Count.EqualTo(1),
                "Headset disconnect fallback must raise SelectedOutputRouteChanged once.");
            Assert.That(_routeChanges[0].previous, Is.EqualTo(AudioOutputRoute.Headset),
                "The fallback event must report Headset as the previous route.");
            Assert.That(_routeChanges[0].current, Is.EqualTo(AudioOutputRoute.Speaker),
                "The fallback event must report Speaker as the current route.");
            Assert.That(_manager.AvailableOutputRoutes, Has.No.Member(AudioOutputRoute.Headset),
                "Headset must leave AvailableOutputRoutes after disconnect.");
        }

        [Test]
        public void When_dispose_before_explicit_select_expect_backend_not_reset()
        {
            _manager.Dispose();
            _manager = null;

            Assert.That(_backend.ResetCount, Is.EqualTo(0),
                "Disposing a manager that never selected an output route must leave native audio state untouched.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Disposing a manager that never selected an output route must not apply a route.");
        }

        [Test]
        public void When_dispose_expect_backend_reset_without_applying_speaker()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            var applyCountAfterSelect = _backend.ApplyCount;

            _manager.Dispose();
            _manager = null;

            Assert.That(_backend.ResetCount, Is.EqualTo(1),
                "Disposing the manager must reset the output-route backend once.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterSelect),
                "Dispose must not apply Speaker on the backend.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Dispose must leave the last applied route unchanged.");
        }

        [Test]
        public void When_dispose_called_inside_route_changed_event_expect_backend_reset()
        {
            _manager.SelectedOutputRouteChanged += (_, __) =>
            {
                _manager.Dispose();
            };

            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _manager = null;

            Assert.That(_backend.ResetCount, Is.EqualTo(1),
                "Disposing inside the first SelectedOutputRouteChanged callback must still reset the backend.");
        }

        [Test]
        public void When_disposed_after_headset_selected_and_unplugged_expect_no_route_reapply_or_event()
        {
            _backend.HeadsetAttached = true;
            _manager.SelectOutputRoute(AudioOutputRoute.Headset);
            var applyCountAfterSelect = _backend.ApplyCount;
            _routeChanges.Clear();

            var disposedManager = _manager;
            disposedManager.Dispose();
            _manager = null;

            _backend.HeadsetAttached = false;

            Assert.That(disposedManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "A disposed manager must report Speaker after reset.");
            Assert.That(disposedManager.AvailableOutputRoutes, Is.EqualTo(new[] { AudioOutputRoute.Speaker }),
                "A disposed manager must not trigger headset fallback or query native routes.");
            Assert.DoesNotThrow(() => disposedManager.SelectOutputRoute(AudioOutputRoute.Earpiece),
                "Selecting Earpiece on a disposed manager must be a no-op.");
            Assert.DoesNotThrow(() => disposedManager.SelectOutputRoute(AudioOutputRoute.Headset),
                "Selecting Headset on a disposed manager must be a no-op.");
            Assert.DoesNotThrow(() => disposedManager.SelectOutputRoute(AudioOutputRoute.Speaker),
                "Selecting Speaker on a disposed manager must be a no-op.");
            disposedManager.ReapplySelectedOutputRoute();

            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterSelect),
                "Reading or selecting routes after dispose must never reapply a route to the backend.");
            Assert.That(_backend.ResetCount, Is.EqualTo(1),
                "Backend reset must run only once during dispose.");
            Assert.That(_routeChanges, Is.Empty,
                "Reading or selecting routes after dispose must not raise SelectedOutputRouteChanged.");
        }

        [Test]
        public void When_disposed_expect_available_output_routes_is_read_only()
        {
            var disposedManager = _manager;
            disposedManager.Dispose();
            _manager = null;

            var routes = disposedManager.AvailableOutputRoutes;
            var list = routes as IList<AudioOutputRoute>;
            if (list != null)
            {
                Assert.Throws<NotSupportedException>(() => list[0] = AudioOutputRoute.Earpiece,
                    "Disposed AvailableOutputRoutes must reject mutation through IList.");
            }

            Assert.That(disposedManager.AvailableOutputRoutes, Is.EqualTo(new[] { AudioOutputRoute.Speaker }),
                "Disposed AvailableOutputRoutes must remain Speaker only.");
        }

        [Test]
        public void When_dispose_called_inside_headset_fallback_during_select_expect_no_further_apply()
        {
            _backend.HeadsetAttached = true;
            _manager.SelectOutputRoute(AudioOutputRoute.Headset);
            var applyCountBeforeDisconnect = _backend.ApplyCount;
            _routeChanges.Clear();

            var manager = _manager;
            manager.SelectedOutputRouteChanged += (_, __) =>
            {
                manager.Dispose();
            };

            _backend.HeadsetAttached = false;
            manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _manager = null;

            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountBeforeDisconnect + 1),
                "Only the headset disconnect fallback may apply before the event handler disposes the manager.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker),
                "SelectOutputRoute must not apply Earpiece after the fallback handler disposed the manager.");
            Assert.That(_backend.ResetCount, Is.EqualTo(1),
                "Disposing inside the fallback callback must reset the backend.");
            Assert.That(manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "SelectedOutputRoute must stay Speaker after dispose.");
        }

        [Test]
        public void When_reapply_after_headset_disconnect_expect_single_fallback_apply()
        {
            _backend.HeadsetAttached = true;
            _manager.SelectOutputRoute(AudioOutputRoute.Headset);
            var applyCountBeforeDisconnect = _backend.ApplyCount;
            _routeChanges.Clear();

            _backend.HeadsetAttached = false;
            _manager.ReapplySelectedOutputRoute();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Reapply after headset disconnect must fall back to Speaker.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountBeforeDisconnect + 1),
                "Reapply after headset disconnect must apply the Speaker fallback only once.");
            Assert.That(_routeChanges, Has.Count.EqualTo(1),
                "Reapply after headset disconnect must raise SelectedOutputRouteChanged once.");
        }

        [Test]
        public void When_android_route_reapply_without_active_audio_expect_no_restart_scheduled()
        {
            var delayCalls = 0;
            _androidManager = CreateAndroidManager(_backend, _ =>
            {
                delayCalls++;
                return Task.CompletedTask;
            });

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _androidManager.ReapplySelectedOutputRoute();

            Assert.That(delayCalls, Is.EqualTo(0),
                "Android audio restart must not be scheduled when no call audio is active.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Audio devices must not restart when no call audio is active.");
        }

        [Test]
        public void When_android_route_reapply_unchanged_expect_no_restart_scheduled()
        {
            var delayCalls = 0;
            _androidManager = CreateAndroidManager(_backend, _ =>
            {
                delayCalls++;
                return Task.CompletedTask;
            });
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            Assert.That(delayCalls, Is.EqualTo(1),
                "Selecting a new route while call audio is active must schedule an Android restart.");

            _backend.ApplyReturnsChanged = false;
            _androidManager.ReapplySelectedOutputRoute();

            Assert.That(delayCalls, Is.EqualTo(1),
                "Reapplying an unchanged route must not schedule another Android audio restart.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(1),
                "Reapplying an unchanged route must not restart audio devices again.");
        }

        [UnityTest]
        public IEnumerator When_android_route_changed_with_active_audio_expect_delayed_restart_runs()
        {
            var gate = new TaskCompletionSource<bool>();
            _androidManager = CreateAndroidManager(_backend, _ => gate.Task);
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Restart must wait for the route-change delay.");

            gate.SetResult(true);
            yield return null;

            Assert.That(_rtcSession.RestartCount, Is.EqualTo(1),
                "Completing the delay while call audio is active must restart audio devices once.");
        }

        [UnityTest]
        public IEnumerator When_disposed_during_android_route_restart_delay_expect_restart_cancelled()
        {
            var cancelled = false;
            var gate = new TaskCompletionSource<bool>();
            _androidManager = CreateAndroidManager(_backend, ct =>
            {
                ct.Register(() =>
                {
                    cancelled = true;
                    gate.TrySetCanceled(ct);
                });
                return gate.Task;
            });
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _androidManager.Dispose();
            _androidManager = null;
            yield return null;

            Assert.That(cancelled, Is.True,
                "Disposing the manager must cancel a pending Android route-change restart delay.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "A cancelled restart must never call back into RtcSession after dispose.");
        }

        [UnityTest]
        public IEnumerator When_android_route_changed_twice_during_delay_expect_only_latest_restart_runs()
        {
            var firstCancelled = false;
            var gates = new List<TaskCompletionSource<bool>>();
            _androidManager = CreateAndroidManager(_backend, ct =>
            {
                var tcs = new TaskCompletionSource<bool>();
                var index = gates.Count;
                gates.Add(tcs);
                ct.Register(() =>
                {
                    if (index == 0)
                    {
                        firstCancelled = true;
                    }

                    tcs.TrySetCanceled(ct);
                });
                return tcs.Task;
            });
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _androidManager.SelectOutputRoute(AudioOutputRoute.Speaker);

            Assert.That(firstCancelled, Is.True,
                "A second route change must cancel the pending restart from the first route change.");
            Assert.That(gates, Has.Count.EqualTo(2),
                "Each route change must schedule its own delay gate.");

            gates[1].SetResult(true);
            yield return null;

            Assert.That(_rtcSession.RestartCount, Is.EqualTo(1),
                "Only the latest route-change restart must run.");
        }

        [UnityTest]
        public IEnumerator When_call_audio_closes_during_android_route_restart_delay_expect_no_restart()
        {
            var gate = new TaskCompletionSource<bool>();
            _androidManager = CreateAndroidManager(_backend, _ => gate.Task);
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _rtcSession.SetNativeAudioPlaybackOpenForTests(false);
            gate.SetResult(true);
            yield return null;

            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Restart must not run after call audio closed during the route-change delay.");
        }

        [UnityTest]
        public IEnumerator When_audio_suspended_during_android_route_restart_delay_expect_no_restart()
        {
            var gate = new TaskCompletionSource<bool>();
            _androidManager = CreateAndroidManager(_backend, _ => gate.Task);
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _rtcSession.SetAudioPlaybackSuspended(true);
            gate.SetResult(true);
            yield return null;

            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Restart must not run while call audio is suspended in background.");
        }

        [UnityTest]
        public IEnumerator When_pending_android_route_restart_cancelled_expect_delay_cancelled_and_no_restart()
        {
            var cancelled = false;
            var gate = new TaskCompletionSource<bool>();
            _androidManager = CreateAndroidManager(_backend, ct =>
            {
                ct.Register(() =>
                {
                    cancelled = true;
                    gate.TrySetCanceled(ct);
                });
                return gate.Task;
            });
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _androidManager.CancelPendingOutputRouteRestart();
            yield return null;

            Assert.That(cancelled, Is.True,
                "Cancelling a pending Android route restart must cancel the delay token.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "A cancelled Android route restart must not restart audio devices.");
        }

        [UnityTest]
        public IEnumerator When_android_bt_headset_becomes_ready_after_polling_expect_restart_waits_for_readiness()
        {
            _backend.HeadsetAttached = true;
            var readyChecks = 0;
            _backend.IsRouteReadyHandler = route =>
            {
                Assert.That(route, Is.EqualTo(AudioOutputRoute.Headset));
                readyChecks++;
                return readyChecks >= 4;
            };

            var observedDelays = new List<int>();
            var pendingGates = new Queue<TaskCompletionSource<bool>>();
            _androidManager = CreateAndroidPollingManager(_backend, (ms, ct) =>
            {
                observedDelays.Add(ms);
                var tcs = new TaskCompletionSource<bool>();
                ct.Register(() => tcs.TrySetCanceled(ct));
                pendingGates.Enqueue(tcs);
                return tcs.Task;
            });
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Headset);

            // First 3 polls return not-ready (300ms elapsed); restart must not fire yet.
            for (var i = 0; i < 3; i++)
            {
                Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                    "Restart must wait while Bluetooth SCO is still negotiating.");
                Assert.That(pendingGates, Has.Count.EqualTo(1));
                pendingGates.Dequeue().SetResult(true);
                yield return null;
            }

            // On the 4th check the route reports ready and enters the post-ready settle wait.
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Restart must wait for the post-ready settle window.");
            Assert.That(pendingGates, Has.Count.EqualTo(1));
            pendingGates.Dequeue().SetResult(true);
            yield return null;

            Assert.That(_rtcSession.RestartCount, Is.EqualTo(1),
                "Restart must run once after Bluetooth route readiness and settle complete.");
            Assert.That(observedDelays, Is.EqualTo(new[]
            {
                StreamAudioDeviceManager.AndroidRoutePollIntervalMs,
                StreamAudioDeviceManager.AndroidRoutePollIntervalMs,
                StreamAudioDeviceManager.AndroidRoutePollIntervalMs,
                StreamAudioDeviceManager.AndroidRoutePostReadySettleMs,
            }));
        }

        [UnityTest]
        public IEnumerator When_android_route_never_reports_ready_expect_bounded_timeout_then_restart()
        {
            _backend.HeadsetAttached = true;
            _backend.IsRouteReadyHandler = _ => false;

            var pollCount = 0;
            _androidManager = CreateAndroidPollingManager(_backend, (ms, ct) =>
            {
                pollCount++;
                return Task.CompletedTask;
            });
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Headset);
            yield return null;

            var expectedPolls = StreamAudioDeviceManager.AndroidRouteReadyTimeoutMs
                                / StreamAudioDeviceManager.AndroidRoutePollIntervalMs;
            Assert.That(pollCount, Is.EqualTo(expectedPolls + 1),
                "Polling must stop after the bounded readiness timeout plus one settle delay.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(1),
                "Restart must still run once after the bounded readiness timeout expires.");
        }

        [UnityTest]
        public IEnumerator When_disposed_while_polling_android_route_readiness_expect_cancelled_without_restart()
        {
            _backend.HeadsetAttached = true;
            _backend.IsRouteReadyHandler = _ => false;

            var cancelled = false;
            var gate = new TaskCompletionSource<bool>();
            _androidManager = CreateAndroidPollingManager(_backend, (ms, ct) =>
            {
                ct.Register(() =>
                {
                    cancelled = true;
                    gate.TrySetCanceled(ct);
                });
                return gate.Task;
            });
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Headset);
            _androidManager.Dispose();
            _androidManager = null;
            yield return null;

            Assert.That(cancelled, Is.True,
                "Disposing while polling Android route readiness must cancel the poll wait.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Cancelled readiness polling must not restart audio devices.");
        }

        [Test]
        public void When_android_call_starts_with_headset_attached_expect_auto_switch_to_headset_and_reset_on_dispose()
        {
            var now = 0f;
            _androidManager = CreateAndroidTimedManager(_backend, () => now, _ => Task.CompletedTask);
            var changes = new List<(AudioOutputRoute previous, AudioOutputRoute current)>();
            _androidManager.SelectedOutputRouteChanged += (previous, current) => changes.Add((previous, current));

            _backend.HeadsetAttached = true;
            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Outside an active call, attaching a headset must not touch Android AudioManager.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0));

            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);
            _androidManager.Update();

            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "Starting an Android call with a headset attached must auto-switch to Headset.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Headset));
            Assert.That(_backend.ApplyCount, Is.EqualTo(1));
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(changes[0].previous, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(changes[0].current, Is.EqualTo(AudioOutputRoute.Headset));

            _androidManager.Dispose();
            _androidManager = null;
            Assert.That(_backend.ResetCount, Is.EqualTo(1),
                "Disposing after an automatic Android Headset switch must reset AudioManager state.");
        }

        [Test]
        public void When_android_headset_connects_and_disconnects_mid_call_expect_auto_switch_and_speaker_fallback()
        {
            var now = 0f;
            _androidManager = CreateAndroidTimedManager(_backend, () => now, _ => Task.CompletedTask);
            var changes = new List<(AudioOutputRoute previous, AudioOutputRoute current)>();
            _androidManager.SelectedOutputRouteChanged += (previous, current) => changes.Add((previous, current));
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_backend.ApplyCount, Is.EqualTo(0));

            // Headset connects mid-call; throttled until poll interval elapses.
            _backend.HeadsetAttached = true;
            now = StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds * 0.5f;
            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker));

            now = StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "Connecting a headset mid-call on Android must auto-switch to Headset.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Headset));
            Assert.That(changes, Has.Count.EqualTo(1));

            // User manually switches back to Speaker while headset remains connected; polling must not override it.
            _androidManager.SelectOutputRoute(AudioOutputRoute.Speaker);
            changes.Clear();
            var applyCountOnSpeaker = _backend.ApplyCount;

            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Manual Speaker selection while headset remains attached must not be reverted by polling.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountOnSpeaker));

            // User switches to Headset, then headset disconnects mid-call -> automatic fallback to Speaker.
            _androidManager.SelectOutputRoute(AudioOutputRoute.Headset);
            changes.Clear();
            _backend.HeadsetAttached = false;
            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Disconnecting the headset mid-call must automatically fall back to Speaker.");
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(changes[0].previous, Is.EqualTo(AudioOutputRoute.Headset));
            Assert.That(changes[0].current, Is.EqualTo(AudioOutputRoute.Speaker));

            // Reconnecting the headset later in the same call auto-switches to Headset again.
            changes.Clear();
            _backend.HeadsetAttached = true;
            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "Reconnecting a headset mid-call must auto-switch back to Headset.");
            Assert.That(changes, Has.Count.EqualTo(1));
        }

        [Test]
        public void When_android_explicit_speaker_selected_before_call_with_headset_expect_call_start_keeps_speaker()
        {
            var now = 0f;
            _androidManager = CreateAndroidTimedManager(_backend, () => now, _ => Task.CompletedTask);
            _backend.HeadsetAttached = true;

            _androidManager.SelectOutputRoute(AudioOutputRoute.Speaker);
            var applyCountAfterExplicit = _backend.ApplyCount;

            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);
            _androidManager.Update();

            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "An explicit pre-call Speaker selection must not be overwritten when call audio starts with an already-attached headset.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterExplicit));
        }

        [Test]
        public void When_android_headset_disconnects_in_call_expect_next_call_with_headset_still_auto_switches()
        {
            var now = 0f;
            _androidManager = CreateAndroidTimedManager(_backend, () => now, _ => Task.CompletedTask);
            var changes = new List<(AudioOutputRoute previous, AudioOutputRoute current)>();
            _androidManager.SelectedOutputRouteChanged += (previous, current) => changes.Add((previous, current));

            // Call 1 starts with headset attached -> auto-switches to Headset.
            _backend.HeadsetAttached = true;
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);
            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset));
            Assert.That(_backend.LastAppliedExplicit, Is.False);

            // Headset disconnects mid-call -> automatic fallback to Speaker without locking explicit state.
            _backend.HeadsetAttached = false;
            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_backend.LastAppliedExplicit, Is.False,
                "Automatic disconnect fallback must apply Speaker as non-explicit so future auto-switch stays enabled.");

            // Call 1 ends and poll resets.
            _rtcSession.SetNativeAudioPlaybackOpenForTests(false);
            _androidManager.Update();

            // Headset reconnects before Call 2 starts -> Call 2 must auto-switch to Headset again.
            changes.Clear();
            _backend.HeadsetAttached = true;
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);
            _androidManager.Update();

            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "A subsequent Android call with a headset attached must still auto-switch after a previous disconnect fallback.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Headset));
            Assert.That(_backend.LastAppliedExplicit, Is.False);
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(changes[0], Is.EqualTo((AudioOutputRoute.Speaker, AudioOutputRoute.Headset)));
        }

        [Test]
        public void When_selecting_speaker_after_headset_disconnect_fallback_expect_explicit_speaker_applied()
        {
            _backend.HeadsetAttached = true;
            _manager.SelectOutputRoute(AudioOutputRoute.Headset);
            _routeChanges.Clear();

            _backend.HeadsetAttached = false;
            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Headset disconnect must fall back to Speaker.");
            Assert.That(_backend.LastAppliedExplicit, Is.False,
                "Headset disconnect fallback must apply Speaker as non-explicit.");
            var applyCountAfterFallback = _backend.ApplyCount;
            _routeChanges.Clear();

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);

            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterFallback + 1),
                "Explicitly selecting Speaker after an automatic disconnect fallback must still apply the loudspeaker force.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_backend.LastAppliedExplicit, Is.True);
            Assert.That(_routeChanges, Is.Empty,
                "Explicitly selecting Speaker when already on Speaker must not raise a duplicate event.");

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterFallback + 1),
                "A repeated explicit Speaker selection must be a no-op.");
        }

        [Test]
        public void When_android_headset_connects_mid_call_after_explicit_speaker_expect_switch_to_headset_and_speaker_can_reapply()
        {
            var now = 0f;
            _androidManager = CreateAndroidTimedManager(_backend, () => now, _ => Task.CompletedTask);
            var changes = new List<(AudioOutputRoute previous, AudioOutputRoute current)>();
            _androidManager.SelectedOutputRouteChanged += (previous, current) => changes.Add((previous, current));
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.SelectOutputRoute(AudioOutputRoute.Speaker);
            _androidManager.Update();
            changes.Clear();

            // Newly connecting a headset mid-call takes over (matching iOS NewDeviceAvailable behavior).
            _backend.HeadsetAttached = true;
            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();

            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "Connecting a headset mid-call on Android must switch to Headset even after an earlier Speaker choice.");
            Assert.That(_backend.LastAppliedExplicit, Is.False);
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(changes[0], Is.EqualTo((AudioOutputRoute.Speaker, AudioOutputRoute.Headset)));

            // Choosing Speaker while the headset stays attached restores Speaker and keeps it across polls.
            changes.Clear();
            _androidManager.SelectOutputRoute(AudioOutputRoute.Speaker);
            var applyCountOnSpeaker = _backend.ApplyCount;

            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();

            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountOnSpeaker),
                "Selecting Speaker while the headset stays attached must not be reverted by polling.");
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(changes[0], Is.EqualTo((AudioOutputRoute.Headset, AudioOutputRoute.Speaker)));
        }

        [Test]
        public void When_android_media_usage_mode_with_headset_connect_and_disconnect_expect_no_communication_route_and_playback_restarts()
        {
            var now = 0f;
            _androidManager = CreateAndroidTimedManager(_backend, () => now, _ => Task.CompletedTask);
            _androidManager.SetAndroidAudioUsageMode(AndroidAudioUsageMode.Media);
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);

            _androidManager.Update();
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Media mode must not apply communication output routing when playback starts.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Media mode must not restart playback before any headset connection change.");

            _backend.HeadsetAttached = true;
            _backend.MediaHeadsetAttached = true;
            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();

            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Connecting a headset in Media mode must not enter MODE_IN_COMMUNICATION or setCommunicationDevice.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(1),
                "Connecting a media headset in Media mode must reopen native playback onto the new OS route.");
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Media mode must not switch call-route state to Headset.");

            _backend.HeadsetAttached = false;
            _backend.MediaHeadsetAttached = false;
            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();

            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Disconnecting a headset in Media mode must not apply communication speaker routing.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(2),
                "Disconnecting a media headset in Media mode must reopen native playback onto speaker.");
        }

        [Test]
        public void When_android_media_usage_mode_and_headset_already_attached_on_join_expect_no_communication_route_or_restart()
        {
            var now = 0f;
            _backend.HeadsetAttached = true;
            _backend.MediaHeadsetAttached = true;
            _androidManager = CreateAndroidTimedManager(_backend, () => now, _ => Task.CompletedTask);
            _androidManager.SetAndroidAudioUsageMode(AndroidAudioUsageMode.Media);

            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);
            _androidManager.Update();

            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Joining in Media mode with an already-connected headset must not apply communication routing.");
            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Joining in Media mode with an already-connected headset must not trigger an immediate restart.");
        }

        [Test]
        public void When_android_media_usage_mode_tracks_a2dp_separately_from_sco_expect_sco_drop_does_not_restart_early()
        {
            var now = 0f;
            _backend.HeadsetAttached = true;
            _backend.MediaHeadsetAttached = true;
            _androidManager = CreateAndroidTimedManager(_backend, () => now, _ => Task.CompletedTask);
            _androidManager.SetAndroidAudioUsageMode(AndroidAudioUsageMode.Media);
            _rtcSession.SetNativeAudioPlaybackOpenForTests(true);
            _androidManager.Update();

            // HFP SCO drops before A2DP on dual-profile Bluetooth headsets (e.g. AirPods).
            _backend.HeadsetAttached = false;
            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();

            Assert.That(_rtcSession.RestartCount, Is.EqualTo(0),
                "Dropping HFP SCO while A2DP is still attached must not restart Media playback prematurely.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Media mode must never apply communication routing when SCO drops.");

            _backend.MediaHeadsetAttached = false;
            now += StreamAudioDeviceManager.AndroidHeadsetPollIntervalSeconds;
            _androidManager.Update();

            Assert.That(_rtcSession.RestartCount, Is.EqualTo(1),
                "Dropping A2DP in Media mode must trigger the Media playback reopen.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Media mode must not apply communication routing when A2DP drops.");
        }

        [Test]
        public void When_switching_to_android_media_usage_mode_after_voice_route_expect_backend_reset_and_select_ignored()
        {
            _androidManager = CreateAndroidTimedManager(_backend, () => 0f, _ => Task.CompletedTask);
            var changes = new List<(AudioOutputRoute previous, AudioOutputRoute current)>();
            _androidManager.SelectedOutputRouteChanged += (prev, curr) => changes.Add((prev, curr));

            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            Assert.That(_backend.ApplyCount, Is.EqualTo(1));
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece));
            changes.Clear();

            _androidManager.SetAndroidAudioUsageMode(AndroidAudioUsageMode.Media);

            Assert.That(_backend.ResetCount, Is.EqualTo(1),
                "Switching to Media mode must reset previously applied communication routing.");
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Switching to Media mode must reset stored route state back to Speaker.");
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(changes[0], Is.EqualTo((AudioOutputRoute.Earpiece, AudioOutputRoute.Speaker)));

            _backend.EarpieceSupported = false;
            _backend.HeadsetAttached = false;
            Assert.DoesNotThrow(() => _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece),
                "SelectOutputRoute(Earpiece) must be a no-op while Media usage mode is active even without a receiver.");
            Assert.DoesNotThrow(() => _androidManager.SelectOutputRoute(AudioOutputRoute.Headset),
                "SelectOutputRoute(Headset) must be a no-op while Media usage mode is active even without a headset.");
            _androidManager.ReapplySelectedOutputRoute();
            Assert.That(_backend.ApplyCount, Is.EqualTo(1),
                "SelectOutputRoute and ReapplySelectedOutputRoute must be no-ops while Media usage mode is active.");

            _backend.EarpieceSupported = true;
            _androidManager.SetAndroidAudioUsageMode(AndroidAudioUsageMode.VoiceCommunication);
            _androidManager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            Assert.That(_backend.ApplyCount, Is.EqualTo(2),
                "Returning to VoiceCommunication mode must restore communication output route selection.");
            Assert.That(_androidManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece));
        }

        [Test]
        public void When_external_route_change_to_headset_arrives_expect_update_syncs_and_raises_event()
        {
            _backend.HeadsetAttached = true;
            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Headset);

            _manager.Update();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "An external OS route change to Headset must update SelectedOutputRoute on Update().");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Syncing an external OS route change must not call Apply back into the backend.");
            Assert.That(_routeChanges, Has.Count.EqualTo(1),
                "An external OS route change must raise SelectedOutputRouteChanged once.");
            Assert.That(_routeChanges[0].previous, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_routeChanges[0].current, Is.EqualTo(AudioOutputRoute.Headset));
        }

        [Test]
        public void When_external_route_change_to_headset_arrives_expect_getter_syncs_before_update()
        {
            _backend.HeadsetAttached = true;
            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Headset);

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "Reading SelectedOutputRoute must consume a pending external OS route change.");
            Assert.That(_routeChanges, Has.Count.EqualTo(1));
            Assert.That(_routeChanges[0].previous, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_routeChanges[0].current, Is.EqualTo(AudioOutputRoute.Headset));
        }

        [Test]
        public void When_headset_connects_after_explicit_speaker_expect_selecting_speaker_again_applies()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);
            Assert.That(_backend.ApplyCount, Is.EqualTo(1));

            _backend.HeadsetAttached = true;
            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Headset);
            _manager.Update();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset));
            _routeChanges.Clear();

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Selecting Speaker after an external switch to Headset must restore Speaker.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(2),
                "Selecting Speaker after an external switch to Headset must not be treated as a no-op.");
            Assert.That(_routeChanges, Has.Count.EqualTo(1));
            Assert.That(_routeChanges[0].previous, Is.EqualTo(AudioOutputRoute.Headset));
            Assert.That(_routeChanges[0].current, Is.EqualTo(AudioOutputRoute.Speaker));
        }

        [Test]
        public void When_selecting_route_after_external_sync_following_explicit_selection_expect_backend_applied()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);
            Assert.That(_backend.ApplyCount, Is.EqualTo(1));

            _backend.HeadsetAttached = true;
            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Headset);
            _manager.Update();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset));
            _routeChanges.Clear();

            // Re-selecting the externally synced route must apply to the backend without raising a duplicate event.
            _manager.SelectOutputRoute(AudioOutputRoute.Headset);

            Assert.That(_backend.ApplyCount, Is.EqualTo(2),
                "Selecting the externally synced route must apply to the native backend instead of returning early.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Headset));
            Assert.That(_backend.LastAppliedExplicit, Is.True);
            Assert.That(_routeChanges, Is.Empty,
                "Re-selecting the already reported route must not raise SelectedOutputRouteChanged.");

            // Repeated explicit selection is a no-op.
            _manager.SelectOutputRoute(AudioOutputRoute.Headset);
            Assert.That(_backend.ApplyCount, Is.EqualTo(2));

            // External disconnect back to Speaker also clears explicit state so Speaker can be explicitly forced.
            _backend.HeadsetAttached = false;
            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Speaker);
            _manager.Update();
            _routeChanges.Clear();

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);

            Assert.That(_backend.ApplyCount, Is.EqualTo(3),
                "Explicitly selecting Speaker after an external disconnect fallback must apply the loudspeaker force.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_backend.LastAppliedExplicit, Is.True);
            Assert.That(_routeChanges, Is.Empty);
        }

        [Test]
        public void When_external_headset_route_change_arrives_without_headset_attached_expect_ignored()
        {
            _backend.HeadsetAttached = false;
            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Headset);

            _manager.Update();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "A stale external Headset route change after disconnect must be ignored.");
            Assert.That(_routeChanges, Is.Empty);
        }

        [Test]
        public void When_external_route_change_matches_explicit_selected_route_expect_reselect_reapplies_backend()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);
            Assert.That(_backend.ApplyCount, Is.EqualTo(1));
            Assert.That(_backend.LastAppliedExplicit, Is.True);

            // Simulate a native bounce (e.g. Speaker -> Headset -> Speaker between frames)
            // where native cleared its explicit flag and recorded Speaker.
            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Speaker);
            _manager.Update();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_backend.ApplyCount, Is.EqualTo(1),
                "Consuming an external route change must not apply back to the backend.");
            Assert.That(_routeChanges, Is.Empty,
                "Consuming an external route matching SelectedOutputRoute must not raise a duplicate event.");

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);

            Assert.That(_backend.ApplyCount, Is.EqualTo(2),
                "Re-selecting Speaker after an external route notification must reapply the explicit loudspeaker force.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_backend.LastAppliedExplicit, Is.True);
            Assert.That(_routeChanges, Is.Empty);

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);
            Assert.That(_backend.ApplyCount, Is.EqualTo(2),
                "A repeated explicit Speaker selection after reapply must be a no-op.");
        }

        [Test]
        public void When_stale_external_headset_route_change_arrives_after_explicit_speaker_expect_reselect_reapplies_backend()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);
            Assert.That(_backend.ApplyCount, Is.EqualTo(1));

            _backend.HeadsetAttached = false;
            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Headset);
            _manager.Update();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "A stale external Headset route change must keep Speaker as SelectedOutputRoute.");
            Assert.That(_routeChanges, Is.Empty);

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);

            Assert.That(_backend.ApplyCount, Is.EqualTo(2),
                "Re-selecting Speaker after a stale external route notification must restore explicit native state.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_backend.LastAppliedExplicit, Is.True);
            Assert.That(_routeChanges, Is.Empty);
        }

        [Test]
        public void When_external_route_change_arrives_after_dispose_expect_ignored()
        {
            _backend.HeadsetAttached = true;
            var disposedManager = _manager;
            disposedManager.Dispose();
            _manager = null;

            _backend.EnqueueExternalRouteChange(AudioOutputRoute.Headset);
            disposedManager.Update();

            Assert.That(disposedManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker));
            Assert.That(_routeChanges, Is.Empty);
            Assert.That(_backend.ResetCount, Is.EqualTo(0),
                "Dispose before explicit selection must still leave native state untouched.");
        }

        [Test]
        public void When_editor_backend_expect_speaker_only_and_other_routes_ignored()
        {
            _editorManager = CreateManager(SpeakerOnlyAudioOutputRouteBackend.Instance);

            Assert.That(_editorManager.AvailableOutputRoutes, Is.EqualTo(new[] { AudioOutputRoute.Speaker }),
                "Editor and desktop must expose Speaker as the only output route.");
            Assert.That(_editorManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Editor and desktop must stay on Speaker.");

            Assert.DoesNotThrow(() => _editorManager.SelectOutputRoute(AudioOutputRoute.Speaker),
                "Selecting Speaker on Editor must succeed.");
            Assert.DoesNotThrow(() => _editorManager.SelectOutputRoute(AudioOutputRoute.Earpiece),
                "Selecting Earpiece on Editor must be a documented no-op.");
            Assert.DoesNotThrow(() => _editorManager.SelectOutputRoute(AudioOutputRoute.Headset),
                "Selecting Headset on Editor must be a documented no-op.");
            Assert.That(_editorManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Editor no-op selections must leave SelectedOutputRoute as Speaker.");
        }

        private StreamAudioDeviceManager CreateManager(IAudioOutputRouteBackend backend)
            => new StreamAudioDeviceManager(
                _rtcSession,
                _client,
                _logs,
                new SilentMicrophoneAdapter(),
                () => 0f,
                () => false,
                backend);

        private StreamAudioDeviceManager CreateAndroidManager(
            IAudioOutputRouteBackend backend,
            Func<CancellationToken, Task> restartDelay)
            => CreateAndroidTimedManager(backend, () => 0f, restartDelay);

        private StreamAudioDeviceManager CreateAndroidTimedManager(
            IAudioOutputRouteBackend backend,
            Func<float> getTime,
            Func<CancellationToken, Task> restartDelay)
            => new StreamAudioDeviceManager(
                _rtcSession,
                _client,
                _logs,
                new SilentMicrophoneAdapter(),
                getTime,
                () => false,
                backend,
                () => true,
                restartDelay);

        private StreamAudioDeviceManager CreateAndroidPollingManager(
            IAudioOutputRouteBackend backend,
            Func<int, CancellationToken, Task> pollDelay)
            => new StreamAudioDeviceManager(
                _rtcSession,
                _client,
                _logs,
                new SilentMicrophoneAdapter(),
                () => 0f,
                () => false,
                backend,
                () => true,
                androidRouteRestartDelay: null,
                androidRoutePollDelay: pollDelay);

        private sealed class SpyRtcSession : RtcSession
        {
            public int RestartCount { get; private set; }

            public SpyRtcSession(ISfuWebSocketFactory sfuWebSocketFactory, ILogs logs)
                : base(
                    sfuWebSocketFactory: sfuWebSocketFactory,
                    httpClientFactory: _ => null,
                    logs: logs,
                    serializer: Substitute.For<ISerializer>(),
                    timeService: Substitute.For<ITimeService>(),
                    lowLevelClient: null,
                    config: Substitute.For<IStreamClientConfig>(),
                    networkMonitor: Substitute.For<INetworkMonitor>())
            {
            }

            internal override void RestartAudioDevicesAfterResume()
            {
                RestartCount++;
            }
        }

        private sealed class FakeAudioOutputRouteBackend : IAudioOutputRouteBackend
        {
            public bool HeadsetAttached { get; set; }

            public bool? MediaHeadsetAttached { get; set; }

            public bool EarpieceSupported { get; set; } = true;

            public bool ApplyReturnsChanged { get; set; } = true;

            public Func<AudioOutputRoute, bool> IsRouteReadyHandler { get; set; }

            public AudioOutputRoute LastApplied { get; private set; } = AudioOutputRoute.Speaker;

            public bool LastAppliedExplicit { get; private set; }

            public int ApplyCount { get; private set; }

            public int ResetCount { get; private set; }

            public bool IsSpeakerOnly => false;

            public bool SupportsEarpiece => EarpieceSupported;

            public bool IsHeadsetAttached => HeadsetAttached;

            public bool IsMediaHeadsetAttached => MediaHeadsetAttached ?? HeadsetAttached;

            public bool Apply(AudioOutputRoute route, bool isExplicit = true)
            {
                LastApplied = route;
                LastAppliedExplicit = isExplicit;
                ApplyCount++;
                return ApplyReturnsChanged;
            }

            public bool IsRouteReady(AudioOutputRoute route)
                => IsRouteReadyHandler == null || IsRouteReadyHandler(route);

            public void EnqueueExternalRouteChange(AudioOutputRoute route)
            {
                _externalRouteChanges.Enqueue(route);
            }

            public bool TryConsumeExternalRouteChange(out AudioOutputRoute activeRoute)
            {
                if (_externalRouteChanges.Count > 0)
                {
                    activeRoute = _externalRouteChanges.Dequeue();
                    return true;
                }

                activeRoute = AudioOutputRoute.Speaker;
                return false;
            }

            public void Reset()
            {
                ResetCount++;
            }

            private readonly Queue<AudioOutputRoute> _externalRouteChanges = new Queue<AudioOutputRoute>();
        }

        private sealed class SilentMicrophoneAdapter : IMicrophoneAdapter
        {
            public string[] Devices => Array.Empty<string>();
            public int OutputSampleRate => 48000;
            public UnityEngine.AudioClip Start(string deviceName, bool loop, int lengthSec, int frequency) => null;
            public void End(string deviceName) { }
            public bool IsRecording(string deviceName) => false;
            public int GetPosition(string deviceName) => 0;
        }

        private ILogs _logs;
        private IInternalStreamVideoClient _client;
        private FakeAudioOutputRouteBackend _backend;
        private SpyRtcSession _rtcSession;
        private StreamAudioDeviceManager _manager;
        private StreamAudioDeviceManager _editorManager;
        private StreamAudioDeviceManager _androidManager;
        private List<(AudioOutputRoute previous, AudioOutputRoute current)> _routeChanges;
    }
}
#endif
