#if STREAM_VIDEO_ADB_TEST_HOOK
using System;
using System.Collections.Generic;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Scripting;
#endif

namespace StreamVideo.ExampleProject.UIToolkit
{
    /// <summary>
    /// Sample-only probe and Android broadcast hook for a call-recovery device run.
    /// The type is compiled only when <c>STREAM_VIDEO_ADB_TEST_HOOK</c> is set.
    /// Do not set that define on a player that ships. On an Android player the receiver is
    /// exported so <c>adb</c> can reach it, and the broadcast token is a public constant, so any
    /// other app on the device can mute, leave, and join while the define is on.
    /// <c>STREAM_DEBUG_ENABLED</c> does not include it. The broadcast receiver is Android player only.
    /// <c>AndroidJavaProxy</c> implements the Java listener. The receiver itself is
    /// <c>io.getstream.video.unity.adbtest.AdbTestReceiver</c>, because <c>BroadcastReceiver</c> is a class.
    /// </summary>
    internal sealed class AdbTestHook
    {
        public AdbTestHook(VideoChatApp app)
        {
            _app = app;
            Debug.Log("ADBTEST event name=probe-ready");
#if UNITY_ANDROID && !UNITY_EDITOR
            _lastCallId = ReadStoredCallId();
            Application.logMessageReceived += OnUnityLog;
            Application.logMessageReceivedThreaded += OnUnityLog;
#endif
        }

        public void Tick()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            TryRegister();
            Drain();
            ContinueJoin();
#endif
            Heartbeat();
        }

        public void OnApplicationPause(bool paused)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _paused = paused;
#endif
            Debug.Log("ADBTEST event name=pause value=" + Bit(paused));
        }

        public void OnJoinStarting(string callId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_disposed)
            {
                return;
            }

            if (!string.IsNullOrEmpty(callId))
            {
                _lastCallId = callId;
                RememberCallId(callId);
            }

            _joinsInFlight++;
#endif
        }

        public void OnJoinFinished()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_disposed || _joinsInFlight <= 0)
            {
                return;
            }

            _joinsInFlight--;
#endif
        }

        public void OnLeaveCallInvoked()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            NoteLeaveFromOutside();
#endif
        }

        public void OnCallBound(IStreamCall call)
        {
            Unbind();
            if (call == null)
            {
                return;
            }

            _call = call;
            _call.ParticipantJoined += OnParticipantJoined;
            _call.ParticipantLeft += OnParticipantLeft;
            var participants = call.Participants;
            for (var i = 0; i < participants.Count; i++)
            {
                Watch(participants[i]);
            }

            _nextHeartbeat = Time.unscaledTime;
        }

        public void OnCallUnbound() => Unbind();

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
#if UNITY_ANDROID && !UNITY_EDITOR
            Application.logMessageReceived -= OnUnityLog;
            Application.logMessageReceivedThreaded -= OnUnityLog;
            Unregister();
#endif
            Unbind();
        }

        private const float HeartbeatIntervalSeconds = 2f;

        private readonly VideoChatApp _app;
        private readonly Dictionary<string, IStreamVideoCallParticipant> _watched
            = new Dictionary<string, IStreamVideoCallParticipant>();

        private IStreamCall _call;
        private float _nextHeartbeat;
        private bool _disposed;
        private bool _loggedHeartbeatFailure;

#if UNITY_ANDROID && !UNITY_EDITOR
        private const string ActionName = "io.getstream.video.unity.ADB_TEST";

        // Public on purpose. A signature permission would block adb. Not a secret.
        private const string Token = "stream-adb-test";
        private const int MaxQueuedCommands = 32;
        private const float JoinAfterLeaveTimeoutSeconds = 15f;

        // Process death clears the field. Recovery joins this id with no UI tap.
        // A missing value still fails the command with no-call-id.
        private const string LastCallIdPrefKey = "stream.video.example.adbtest.lastCallId";

        private readonly object _gate = new object();
        private readonly Queue<PendingCommand> _pending = new Queue<PendingCommand>();

        private const string ReceiverClass = "io.getstream.video.unity.adbtest.AdbTestReceiver";

        private BroadcastProxy _proxy;
        private AndroidJavaObject _receiver;
        private string _lastCallId = "";
        private string _callState = "Unknown";
        private int _joinsInFlight;
        private bool _joinAfterLeave;
        private bool _ownsNextLeave;
        private bool _leftActiveCall;
        private float _joinAfterLeaveWaited;
        private bool _paused;
        private bool _registered;
        private bool _loggedRegisterFailure;
        private bool _droppedCommand;
        private float _nextRegisterAttempt;

        private struct PendingCommand
        {
            public bool Rejected;
            public bool ParseFailed;
            public string Cmd;
            public bool HasEnabled;
            public bool Enabled;
        }

        private static string ReadStoredCallId()
        {
            try
            {
                return PlayerPrefs.GetString(LastCallIdPrefKey, "");
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                return "";
            }
        }

        private static void RememberCallId(string callId)
        {
            try
            {
                if (PlayerPrefs.GetString(LastCallIdPrefKey, "") == callId)
                {
                    return;
                }

                PlayerPrefs.SetString(LastCallIdPrefKey, callId);
                PlayerPrefs.Save();
            }
            catch (Exception exception)
            {
                // This process still has the id in memory. command-failed would stop the run.
                Debug.LogException(exception);
            }
        }

        private void TryRegister()
        {
            if (_registered || _disposed || Time.unscaledTime < _nextRegisterAttempt)
            {
                return;
            }

            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if (activity == null)
                    {
                        return;
                    }

                    EnsureReceiver();

                    using (var filter = new AndroidJavaObject("android.content.IntentFilter", ActionName))
                    {
                        if (SdkInt() >= 33)
                        {
                            using (var context = new AndroidJavaClass("android.content.Context"))
                            {
                                var exported = context.GetStatic<int>("RECEIVER_EXPORTED");
                                DisposeJava(activity.Call<AndroidJavaObject>(
                                    "registerReceiver", _receiver, filter, exported));
                            }
                        }
                        else
                        {
                            DisposeJava(activity.Call<AndroidJavaObject>("registerReceiver", _receiver, filter));
                        }
                    }
                }

                _registered = true;
                Debug.Log("ADBTEST event name=hook-ready");
            }
            catch (Exception exception)
            {
                _nextRegisterAttempt = Time.unscaledTime + HeartbeatIntervalSeconds;
                if (!_loggedRegisterFailure)
                {
                    _loggedRegisterFailure = true;
                    CommandFailed("register", exception.Message);
                }
            }
        }

        private void EnsureReceiver()
        {
            if (_receiver != null)
            {
                return;
            }

            var proxy = new BroadcastProxy(this);
            var receiver = new AndroidJavaObject(ReceiverClass);
            try
            {
                receiver.Call("setListener", proxy);
            }
            catch
            {
                receiver.Dispose();
                throw;
            }

            _proxy = proxy;
            _receiver = receiver;
        }

        private void Unregister()
        {
            if (!_registered || _receiver == null)
            {
                ReleaseReceiver();
                return;
            }

            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    if (activity != null)
                    {
                        activity.Call("unregisterReceiver", _receiver);
                    }
                }
            }
            catch (Exception exception)
            {
                CommandFailed("unregister", exception.Message);
            }
            finally
            {
                ReleaseReceiver();
            }
        }

        private void ReleaseReceiver()
        {
            _proxy = null;
            if (_receiver != null)
            {
                _receiver.Dispose();
                _receiver = null;
            }

            _registered = false;
        }

        private void Drain()
        {
            var dropped = false;
            lock (_gate)
            {
                if (_droppedCommand)
                {
                    _droppedCommand = false;
                    dropped = true;
                }
            }

            if (dropped)
            {
                CommandFailed("queue", "full");
            }

            while (true)
            {
                PendingCommand command;
                lock (_gate)
                {
                    if (_pending.Count == 0)
                    {
                        return;
                    }

                    command = _pending.Dequeue();
                }

                Apply(command);
            }
        }

        // LeaveCall is async void. The catch in Join never sees a leave that fails after it returns.
        // Stop waiting once the call is gone, another leave cancels the request, or 15 seconds of
        // foreground time pass while the call is still up. Otherwise a later UI leave would rejoin.
        private void ContinueJoin()
        {
            if (!_joinAfterLeave || _disposed)
            {
                return;
            }

            if (_app.Client == null)
            {
                ClearPendingJoin();
                CommandFailed("join", "no-client");
                return;
            }

            if (string.IsNullOrEmpty(_lastCallId))
            {
                ClearPendingJoin();
                CommandFailed("join", "no-call-id");
                return;
            }

            if (_joinsInFlight <= 0 && _app.Client.ActiveCall == null)
            {
                ClearPendingJoin();
                try
                {
                    _app.JoinCallAsync(_lastCallId, false);
                }
                catch (Exception exception)
                {
                    CommandFailed("join", exception.Message);
                }

                return;
            }

            // The frame after resume can report the whole time in the background. Count at most
            // half a second of that frame so a Home press does not burn the wait.
            var step = Time.unscaledDeltaTime;
            if (step > 0.5f)
            {
                step = 0.5f;
            }

            if (step > 0f)
            {
                _joinAfterLeaveWaited += step;
            }

            if (_joinAfterLeaveWaited >= JoinAfterLeaveTimeoutSeconds)
            {
                ClearPendingJoin();
                CommandFailed("join", "leave-timeout");
                return;
            }

            // The first LeaveCall only cancels when ActiveCall is still null. If that join then
            // becomes the active call, leave the call that exists. One attempt.
            if (_joinsInFlight <= 0 && _app.Client.ActiveCall != null && !_leftActiveCall)
            {
                _leftActiveCall = true;
                BeginLeaveForJoin();
            }
        }

        private void NoteLeaveFromOutside()
        {
            if (!_joinAfterLeave)
            {
                return;
            }

            if (_ownsNextLeave)
            {
                _ownsNextLeave = false;
                return;
            }

            ClearPendingJoin();
            CommandFailed("join", "cancelled");
        }

        private void BeginLeaveForJoin()
        {
            _ownsNextLeave = true;
            try
            {
                _app.LeaveCall();
            }
            catch (Exception exception)
            {
                ClearPendingJoin();
                CommandFailed("join", exception.Message);
            }
        }

        private void ClearPendingJoin()
        {
            _joinAfterLeave = false;
            _ownsNextLeave = false;
            _leftActiveCall = false;
            _joinAfterLeaveWaited = 0f;
        }

        private void Apply(PendingCommand command)
        {
            if (command.Rejected)
            {
                Debug.Log("ADBTEST event name=rejected");
                return;
            }

            if (command.ParseFailed)
            {
                CommandFailed("broadcast", "bad-extras");
                return;
            }

            var cmd = SanitizeCmd(command.Cmd);
            switch (cmd)
            {
                case "status":
                    Debug.Log("ADBTEST event name=command cmd=status enabled=na");
                    LogLocal();
                    break;
                case "audio":
                    SetTrackEnabled(cmd, true, command.HasEnabled, command.Enabled);
                    break;
                case "video":
                    SetTrackEnabled(cmd, false, command.HasEnabled, command.Enabled);
                    break;
                case "leave":
                    Leave();
                    break;
                case "join":
                    Join();
                    break;
                case "flip-camera":
                    FlipCamera();
                    break;
                default:
                    CommandFailed(cmd, "unknown-cmd");
                    break;
            }
        }

        private void SetTrackEnabled(string cmd, bool audio, bool hasEnabled, bool enabled)
        {
            if (_app.Client == null)
            {
                CommandFailed(cmd, "no-client");
                return;
            }

            if (!hasEnabled)
            {
                CommandFailed(cmd, "missing-enabled");
                return;
            }

            Debug.Log("ADBTEST event name=command cmd=" + cmd + " enabled=" + Bit(enabled));
            try
            {
                if (audio)
                {
                    _app.Client.AudioDeviceManager.SetEnabled(enabled);
                }
                else
                {
                    _app.Client.VideoDeviceManager.SetEnabled(enabled);
                }
            }
            catch (Exception exception)
            {
                CommandFailed(cmd, exception.Message);
            }
        }

        private void Leave()
        {
            if (_app.Client == null)
            {
                CommandFailed("leave", "no-client");
                return;
            }

            // Clear before LeaveCall. Otherwise this leave is treated as a later cancel and the
            // join logs command-failed even though leave is the command we are running.
            ClearPendingJoin();
            Debug.Log("ADBTEST event name=command cmd=leave enabled=na");
            try
            {
                _app.LeaveCall();
            }
            catch (Exception exception)
            {
                CommandFailed("leave", exception.Message);
            }
        }

        private void Join()
        {
            if (_app.Client == null)
            {
                CommandFailed("join", "no-client");
                return;
            }

            if (string.IsNullOrEmpty(_lastCallId))
            {
                CommandFailed("join", "no-call-id");
                return;
            }

            Debug.Log("ADBTEST event name=command cmd=join enabled=na");
            if (_app.Client.ActiveCall != null || _joinsInFlight > 0)
            {
                _joinAfterLeave = true;
                _joinAfterLeaveWaited = 0f;
                _leftActiveCall = _app.Client.ActiveCall != null;
                BeginLeaveForJoin();
                return;
            }

            ClearPendingJoin();
            try
            {
                _app.JoinCallAsync(_lastCallId, false);
            }
            catch (Exception exception)
            {
                CommandFailed("join", exception.Message);
            }
        }

        private void FlipCamera()
        {
            if (_app.Client == null)
            {
                CommandFailed("flip-camera", "no-client");
                return;
            }

            Debug.Log("ADBTEST event name=command cmd=flip-camera enabled=na");
            try
            {
                _app.SwitchCamera();
            }
            catch (Exception exception)
            {
                CommandFailed("flip-camera", exception.Message);
            }
        }

        private void LogLocal()
        {
            var client = _app.Client;
            var call = _call;
            var callId = call != null ? call.Id : _lastCallId;
            if (callId == null)
            {
                callId = "";
            }

            var local = FindLocal(call);
            var session = local != null && local.SessionId != null ? local.SessionId : "";
            var audioWanted = client != null && client.AudioDeviceManager.IsEnabled;
            var videoWanted = client != null && client.VideoDeviceManager.IsEnabled;
            Debug.Log(
                "ADBTEST local call=" + callId
                + " state=" + _callState
                + " session=" + session
                + " audioWanted=" + Bit(audioWanted)
                + " videoWanted=" + Bit(videoWanted)
                + " audio=" + Bit(local != null && local.IsAudioEnabled)
                + " video=" + Bit(local != null && local.IsVideoEnabled)
                + " paused=" + Bit(_paused));
        }

        private void OnUnityLog(string message, string stackTrace, LogType type)
        {
            string state;
            if (TryReadCallState(message, out state))
            {
                _callState = state;
            }
        }

        private void EnqueueRejected() => Enqueue(new PendingCommand { Rejected = true });

        private void EnqueueParseFailed() => Enqueue(new PendingCommand { ParseFailed = true });

        private void EnqueueCommand(string cmd, bool hasEnabled, bool enabled)
        {
            Enqueue(new PendingCommand
            {
                Cmd = cmd,
                HasEnabled = hasEnabled,
                Enabled = enabled
            });
        }

        private void Enqueue(PendingCommand command)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                if (_pending.Count >= MaxQueuedCommands)
                {
                    _droppedCommand = true;
                    return;
                }

                _pending.Enqueue(command);
            }
        }

        // Called on the process that delivered the broadcast. Reads the intent, then queues a plain
        // command. Unity player APIs run later from VideoChatApp.Update.
        private void OnBroadcast(AndroidJavaObject intent)
        {
            if (intent == null || _disposed)
            {
                return;
            }

            try
            {
                var token = intent.Call<string>("getStringExtra", "token");
                if (!string.Equals(token, Token, StringComparison.Ordinal))
                {
                    EnqueueRejected();
                    return;
                }

                var cmd = intent.Call<string>("getStringExtra", "cmd");
                var hasEnabled = intent.Call<bool>("hasExtra", "enabled");
                var enabled = hasEnabled && intent.Call<bool>("getBooleanExtra", "enabled", false);
                EnqueueCommand(cmd, hasEnabled, enabled);
            }
            catch
            {
                EnqueueParseFailed();
            }
        }

        private static int SdkInt()
        {
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
            {
                return version.GetStatic<int>("SDK_INT");
            }
        }

        private static void DisposeJava(AndroidJavaObject value)
        {
            if (value != null)
            {
                value.Dispose();
            }
        }

        private static string SanitizeCmd(string cmd)
        {
            if (string.IsNullOrEmpty(cmd) || cmd.Length > 32)
            {
                return "invalid";
            }

            for (var i = 0; i < cmd.Length; i++)
            {
                var character = cmd[i];
                var ok = (character >= 'a' && character <= 'z') || character == '-';
                if (!ok)
                {
                    return "invalid";
                }
            }

            return cmd;
        }

        private static IStreamVideoCallParticipant FindLocal(IStreamCall call)
        {
            if (call == null)
            {
                return null;
            }

            var participants = call.Participants;
            for (var i = 0; i < participants.Count; i++)
            {
                var participant = participants[i];
                if (participant != null && participant.IsLocalParticipant)
                {
                    return participant;
                }
            }

            return null;
        }

        // RtcSession.CallState is internal. The SDK already logs each change at info.
        // The UI Toolkit sample creates its client with StreamLogLevel.All, so this line is present.
        internal static bool TryReadCallState(string message, out string state)
        {
            state = null;
            if (string.IsNullOrEmpty(message))
            {
                return false;
            }

            const string fromMarker = "Call state changed from: `";
            var from = message.IndexOf(fromMarker, StringComparison.Ordinal);
            if (from < 0)
            {
                return false;
            }

            const string toMarker = " to: `";
            var to = message.IndexOf(toMarker, from + fromMarker.Length, StringComparison.Ordinal);
            if (to < 0)
            {
                return false;
            }

            var start = to + toMarker.Length;
            var end = message.IndexOf('`', start);
            if (end <= start)
            {
                return false;
            }

            state = message.Substring(start, end - start);
            return state.Length > 0 && state.IndexOf(' ') < 0;
        }

        [Preserve]
        private sealed class BroadcastProxy : AndroidJavaProxy
        {
            public BroadcastProxy(AdbTestHook owner)
                : base("io.getstream.video.unity.adbtest.AdbTestReceiver$Listener")
            {
                _owner = owner;
            }

            [Preserve]
            public void onReceive(AndroidJavaObject intent) => _owner.OnBroadcast(intent);

            private readonly AdbTestHook _owner;
        }
#else
        private void LogRemotes()
        {
            var participants = _call.Participants;
            for (var i = 0; i < participants.Count; i++)
            {
                var participant = participants[i];
                if (participant == null || IsLocalUser(participant.UserId))
                {
                    continue;
                }

                var audioTrack = participant.AudioTrack;
                var videoTrack = participant.VideoTrack;
                Debug.Log(
                    "ADBTEST remote user=" + participant.UserId
                    + " session=" + participant.SessionId
                    + " audio=" + Bit(participant.IsAudioEnabled)
                    + " video=" + Bit(participant.IsVideoEnabled)
                    + " audioTrack=" + Bit(audioTrack != null)
                    + " videoTrack=" + Bit(videoTrack != null)
                    + " audioEnabled=" + Bit(audioTrack != null && audioTrack.IsEnabled)
                    + " videoEnabled=" + Bit(videoTrack != null && videoTrack.IsEnabled)
                    + " videoPausedByServer=" + Bit(videoTrack != null && videoTrack.IsPausedByServer));
            }
        }
#endif

        private void Heartbeat()
        {
            if (_call == null || Time.unscaledTime < _nextHeartbeat)
            {
                return;
            }

            _nextHeartbeat = Time.unscaledTime + HeartbeatIntervalSeconds;
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                LogLocal();
#else
                LogRemotes();
#endif
            }
            catch (Exception exception)
            {
                if (_loggedHeartbeatFailure)
                {
                    return;
                }

                _loggedHeartbeatFailure = true;
                CommandFailed("heartbeat", exception.Message);
            }
        }

        private void OnParticipantJoined(IStreamVideoCallParticipant participant)
        {
            if (participant == null || IsLocalUser(participant.UserId))
            {
                return;
            }

            Debug.Log(
                "ADBTEST event name=participant-joined user=" + participant.UserId
                + " session=" + participant.SessionId);
            Watch(participant);
        }

        private void OnParticipantLeft(string sessionId, string userId)
        {
            Unwatch(sessionId);
            if (IsLocalUser(userId))
            {
                return;
            }

            Debug.Log("ADBTEST event name=participant-left user=" + userId + " session=" + sessionId);
        }

        private void OnTrackAdded(IStreamVideoCallParticipant participant, IStreamTrack track)
            => LogTrack("track-added", participant, track, false, false);

        private void OnTrackEnabled(IStreamVideoCallParticipant participant, IStreamTrack track)
            => LogTrack("track-enabled", participant, track, true, track != null && track.IsEnabled);

        private void Watch(IStreamVideoCallParticipant participant)
        {
            if (participant == null || IsLocalUser(participant.UserId) ||
                string.IsNullOrEmpty(participant.SessionId) || _watched.ContainsKey(participant.SessionId))
            {
                return;
            }

            participant.TrackAdded += OnTrackAdded;
            participant.TrackIsEnabledChanged += OnTrackEnabled;
            _watched.Add(participant.SessionId, participant);
            OnTrackAdded(participant, participant.AudioTrack);
            OnTrackAdded(participant, participant.VideoTrack);
        }

        private void Unwatch(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId) || !_watched.TryGetValue(sessionId, out var participant))
            {
                return;
            }

            participant.TrackAdded -= OnTrackAdded;
            participant.TrackIsEnabledChanged -= OnTrackEnabled;
            _watched.Remove(sessionId);
        }

        private void Unbind()
        {
            if (_call != null)
            {
                _call.ParticipantJoined -= OnParticipantJoined;
                _call.ParticipantLeft -= OnParticipantLeft;
                _call = null;
            }

            var sessionIds = new List<string>(_watched.Keys);
            for (var i = 0; i < sessionIds.Count; i++)
            {
                Unwatch(sessionIds[i]);
            }
        }

        private void LogTrack(
            string eventName, IStreamVideoCallParticipant participant, IStreamTrack track, bool includeEnabled,
            bool enabled)
        {
            if (participant == null || IsLocalUser(participant.UserId))
            {
                return;
            }

            var kind = TrackKind(participant, track);
            if (kind == null)
            {
                return;
            }

            var line = "ADBTEST event name=" + eventName
                + " user=" + participant.UserId
                + " session=" + participant.SessionId
                + " kind=" + kind;
            if (includeEnabled)
            {
                line += " enabled=" + Bit(enabled);
            }

            Debug.Log(line);
        }

        private bool IsLocalUser(string userId)
        {
            var client = _app.Client;
            var localId = client != null && client.LocalUser != null ? client.LocalUser.Id : null;
            return !string.IsNullOrEmpty(localId) && string.Equals(localId, userId, StringComparison.Ordinal);
        }

        private static string TrackKind(IStreamVideoCallParticipant participant, IStreamTrack track)
        {
            if (participant == null || track == null)
            {
                return null;
            }

            if (ReferenceEquals(track, participant.AudioTrack))
            {
                return "audio";
            }

            if (ReferenceEquals(track, participant.VideoTrack))
            {
                return "video";
            }

            return null;
        }

        private static void CommandFailed(string cmd, string error)
        {
            if (string.IsNullOrEmpty(cmd))
            {
                cmd = "invalid";
            }

            Debug.Log("ADBTEST event name=command-failed cmd=" + cmd + " error=" + OneLine(error));
        }

        private static string OneLine(string error)
        {
            if (string.IsNullOrEmpty(error))
            {
                return "error";
            }

            error = error.Replace("\r", " ").Replace("\n", " ").Replace("stream-adb-test", "token");
            if (error.Length > 180)
            {
                error = error.Substring(0, 180);
            }

            return error;
        }

        private static string Bit(bool value) => value ? "1" : "0";
    }
}
#endif
