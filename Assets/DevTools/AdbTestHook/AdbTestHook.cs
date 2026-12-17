using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.ExampleProject.UIToolkit;
using UnityEngine;

namespace StreamVideo.DevTools
{
    /// <summary>
    /// Probe and command channel for call-recovery device runs of the UI Toolkit sample.
    /// The assembly compiles only with <c>STREAM_VIDEO_ADB_TEST_HOOK</c> in a development build or the Editor,
    /// and it lives outside <c>Packages/StreamVideo</c>, so it never ships to customers.
    /// The host sends a command by appending one line, <c>&lt;id&gt; &lt;cmd&gt; [0|1]</c>, to <see cref="CommandFileName"/>
    /// in <see cref="Application.persistentDataPath"/>. Every new line is applied once, in order.
    /// </summary>
    internal sealed class AdbTestHook : MonoBehaviour
    {
        public const string CommandFileName = "adbtest-cmd";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            var host = new GameObject(nameof(AdbTestHook));
            DontDestroyOnLoad(host);
            host.AddComponent<AdbTestHook>();
        }

        private const float HeartbeatIntervalSeconds = 2f;
        private const float CommandPollIntervalSeconds = 0.25f;
        private const float FindAppIntervalSeconds = 1f;
        private const int MaxCommandLineLength = 128;

        // Process death clears the field. Recovery joins this id with no UI tap.
        private const string LastCallIdPrefKey = "stream.video.devtools.adbtest.lastCallId";

        private readonly Dictionary<string, IStreamVideoCallParticipant> _watched
            = new Dictionary<string, IStreamVideoCallParticipant>();

        private VideoChatApp _app;
        private IStreamCall _call;
        private string _commandFilePath;
        private long _commandFileOffset;
        private string _lastCallId = "";
        private volatile string _callState = "Unknown";
        private float _nextHeartbeat;
        private float _nextCommandPoll;
        private float _nextFindApp;
        private bool _paused;
        private bool _joinBusy;
        private bool _leaveBusy;
        private bool _leaveDuringJoin;
        private bool _loggedHeartbeatFailure;
        private bool _loggedReadFailure;

        private void Awake()
        {
            _commandFilePath = Path.Combine(Application.persistentDataPath, CommandFileName);

            // Commands left over from an earlier run must not replay on start.
            _commandFileOffset = ReadCommandFileLength();
            _lastCallId = ReadStoredCallId();
            Application.logMessageReceivedThreaded += OnUnityLog;
        }

        private void Update()
        {
            if (_app == null)
            {
                TryBindApp();
                return;
            }

            if (Time.unscaledTime >= _nextCommandPoll)
            {
                _nextCommandPoll = Time.unscaledTime + CommandPollIntervalSeconds;
                PollCommandFile();
            }

            Heartbeat();
        }

        private void OnApplicationPause(bool paused)
        {
            _paused = paused;
            Debug.Log("ADBTEST event name=pause value=" + Bit(paused));
        }

        private void OnDestroy()
        {
            Application.logMessageReceivedThreaded -= OnUnityLog;
            UnbindCall();

            var client = _app != null ? _app.Client : null;
            if (client != null)
            {
                client.CallStarted -= OnCallStarted;
                client.CallEnded -= OnCallEnded;
            }
        }

        private void TryBindApp()
        {
            if (Time.unscaledTime < _nextFindApp)
            {
                return;
            }

            _nextFindApp = Time.unscaledTime + FindAppIntervalSeconds;
#if UNITY_2023_1_OR_NEWER
            var app = FindAnyObjectByType<VideoChatApp>();
#else
            var app = FindObjectOfType<VideoChatApp>();
#endif
            if (app == null || app.Client == null)
            {
                return;
            }

            _app = app;
            _app.Client.CallStarted += OnCallStarted;
            _app.Client.CallEnded += OnCallEnded;
            if (_app.Client.ActiveCall != null)
            {
                OnCallStarted(_app.Client.ActiveCall);
            }

            Debug.Log("ADBTEST event name=hook-ready commandFile=" + _commandFilePath);
        }

        private void OnCallStarted(IStreamCall call)
        {
            UnbindCall();
            if (call == null)
            {
                return;
            }

            if (!string.IsNullOrEmpty(call.Id))
            {
                _lastCallId = call.Id;
                RememberCallId(call.Id);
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

        private void OnCallEnded(IStreamCall call) => UnbindCall();

        private void PollCommandFile()
        {
            // A join after a leave must start once the leave has finished. Later lines wait in the file.
            if (_leaveBusy)
            {
                return;
            }

            var pending = ReadUnreadCommands();
            if (pending == null)
            {
                return;
            }

            var start = 0;
            while (!_leaveBusy)
            {
                // A line without its newline is still being appended. Read it again on the next poll.
                var end = Array.IndexOf(pending, (byte)'\n', start);
                if (end < 0)
                {
                    return;
                }

                var line = Encoding.UTF8.GetString(pending, start, end - start).Trim();
                _commandFileOffset += end + 1 - start;
                start = end + 1;
                if (line.Length == 0)
                {
                    continue;
                }

                string cmd;
                bool hasEnabled;
                bool enabled;
                if (line.Length > MaxCommandLineLength || !TryParseCommand(line, out cmd, out hasEnabled, out enabled))
                {
                    CommandFailed("file", "bad-format");
                    continue;
                }

                Apply(cmd, hasEnabled, enabled);
            }
        }

        private byte[] ReadUnreadCommands()
        {
            try
            {
                if (!File.Exists(_commandFilePath))
                {
                    _commandFileOffset = 0;
                    return null;
                }

                using (var stream = new FileStream(_commandFilePath, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    _loggedReadFailure = false;
                    var length = stream.Length;

                    // The host deleted or truncated the file to start over.
                    if (length < _commandFileOffset)
                    {
                        _commandFileOffset = 0;
                    }

                    if (length == _commandFileOffset)
                    {
                        return null;
                    }

                    stream.Seek(_commandFileOffset, SeekOrigin.Begin);
                    var buffer = new byte[length - _commandFileOffset];
                    var read = 0;
                    while (read < buffer.Length)
                    {
                        var count = stream.Read(buffer, read, buffer.Length - read);
                        if (count <= 0)
                        {
                            break;
                        }

                        read += count;
                    }

                    if (read < buffer.Length)
                    {
                        Array.Resize(ref buffer, read);
                    }

                    return buffer;
                }
            }
            catch (Exception exception)
            {
                if (!_loggedReadFailure)
                {
                    _loggedReadFailure = true;
                    CommandFailed("file", exception.Message);
                }

                return null;
            }
        }

        private long ReadCommandFileLength()
        {
            try
            {
                var file = new FileInfo(_commandFilePath);
                return file.Exists ? file.Length : 0;
            }
            catch (Exception exception)
            {
                CommandFailed("file", exception.Message);
                return 0;
            }
        }

        private void Apply(string cmd, bool hasEnabled, bool enabled)
        {
            switch (cmd)
            {
                case "status":
                    Debug.Log("ADBTEST event name=command cmd=status enabled=na");
                    LogLocal();
                    LogRemotes();
                    break;
                case "audio":
                    SetTrackEnabled(cmd, true, hasEnabled, enabled);
                    break;
                case "video":
                    SetTrackEnabled(cmd, false, hasEnabled, enabled);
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
            if (!hasEnabled)
            {
                CommandFailed(cmd, "missing-enabled");
                return;
            }

            var client = _app.Client;
            if (client == null)
            {
                CommandFailed(cmd, "no-client");
                return;
            }

            Debug.Log("ADBTEST event name=command cmd=" + cmd + " enabled=" + Bit(enabled));
            try
            {
                if (audio)
                {
                    client.AudioDeviceManager.SetEnabled(enabled);
                }
                else
                {
                    client.VideoDeviceManager.SetEnabled(enabled);
                }
            }
            catch (Exception exception)
            {
                CommandFailed(cmd, exception.Message);
            }
        }

        private async void Leave()
        {
            var client = _app.Client;
            if (client == null)
            {
                CommandFailed("leave", "no-client");
                return;
            }

            Debug.Log("ADBTEST event name=command cmd=leave enabled=na");
            _leaveDuringJoin = _joinBusy;
            var activeCall = client.ActiveCall;
            if (activeCall == null)
            {
                // Still joining. VideoChatApp.LeaveCall cancels the join.
                try
                {
                    _app.LeaveCall();
                }
                catch (Exception exception)
                {
                    CommandFailed("leave", exception.Message);
                }

                return;
            }

            // Awaited here, not through the async void VideoChatApp.LeaveCall, so the queue knows when it ends.
            // LeaveAsync logs its failures instead of throwing. VideoChatApp.OnCallEnded resets the UI.
            // ActiveCall stays set after a failed join, so the outcome is read from _call, which CallEnded clears.
            _leaveBusy = true;
            try
            {
                await activeCall.LeaveAsync();
                if (_call != null)
                {
                    CommandFailed("leave", "leave-failed");
                }
            }
            catch (Exception exception)
            {
                CommandFailed("leave", exception.Message);
            }
            finally
            {
                _leaveBusy = false;
            }
        }

        private async void Join()
        {
            var client = _app.Client;
            if (client == null)
            {
                CommandFailed("join", "no-client");
                return;
            }

            if (string.IsNullOrEmpty(_lastCallId))
            {
                CommandFailed("join", "no-call-id");
                return;
            }

            if (_joinBusy)
            {
                CommandFailed("join", "busy");
                return;
            }

            var callId = _lastCallId;
            Debug.Log("ADBTEST event name=command cmd=join enabled=na");
            _joinBusy = true;
            _leaveDuringJoin = false;
            try
            {
                // LeaveAsync and VideoChatApp.JoinCallAsync log their failures instead of throwing,
                // so each step is checked through _call. ActiveCall cannot be used: a failed join leaves it set.
                // Only CallStarted after a successful join sets _call, and CallEnded clears it.
                // VideoChatApp.OnCallEnded resets the UI.
                var activeCall = client.ActiveCall;
                if (activeCall != null)
                {
                    await activeCall.LeaveAsync();
                    if (_leaveDuringJoin)
                    {
                        return;
                    }

                    if (_call != null)
                    {
                        CommandFailed("join", "leave-failed");
                        return;
                    }
                }

                // A UI join still in flight can make this join fail. That is reported as not-joined.
                await _app.JoinCallAsync(callId, false);
                var joinedCall = _call;
                if (!_leaveDuringJoin && (joinedCall == null || joinedCall.Id != callId))
                {
                    CommandFailed("join", "not-joined");
                }
            }
            catch (Exception exception)
            {
                CommandFailed("join", exception.Message);
            }
            finally
            {
                _joinBusy = false;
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

        private void Heartbeat()
        {
            if (_call == null || Time.unscaledTime < _nextHeartbeat)
            {
                return;
            }

            _nextHeartbeat = Time.unscaledTime + HeartbeatIntervalSeconds;
            try
            {
                LogLocal();
                LogRemotes();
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

        private void LogLocal()
        {
            var client = _app.Client;
            var call = _call;
            var callId = (call != null ? call.Id : _lastCallId) ?? "";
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

        private void LogRemotes()
        {
            if (_call == null)
            {
                return;
            }

            var participants = _call.Participants;
            for (var i = 0; i < participants.Count; i++)
            {
                var participant = participants[i];
                if (participant == null || participant.IsLocalParticipant)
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

        private void OnParticipantJoined(IStreamVideoCallParticipant participant)
        {
            if (participant == null || participant.IsLocalParticipant)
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
            // The participant is already gone from the call, so only the watched set tells a remote session apart.
            if (!Unwatch(sessionId))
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
            if (participant == null || participant.IsLocalParticipant ||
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

        private bool Unwatch(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId) || !_watched.TryGetValue(sessionId, out var participant))
            {
                return false;
            }

            participant.TrackAdded -= OnTrackAdded;
            participant.TrackIsEnabledChanged -= OnTrackEnabled;
            _watched.Remove(sessionId);
            return true;
        }

        private void UnbindCall()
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
            if (participant == null || participant.IsLocalParticipant)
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

        private void OnUnityLog(string message, string stackTrace, LogType type)
        {
            string state;
            if (TryReadCallState(message, out state))
            {
                _callState = state;
            }
        }

        private static bool TryParseCommand(string content, out string cmd, out bool hasEnabled, out bool enabled)
        {
            cmd = null;
            hasEnabled = false;
            enabled = false;

            var parts = content.Trim().Split(' ');
            if (parts.Length < 2 || parts.Length > 3 || parts[0].Length == 0 || !IsCommandWord(parts[1]))
            {
                return false;
            }

            cmd = parts[1];
            if (parts.Length == 3)
            {
                if (parts[2] != "0" && parts[2] != "1")
                {
                    return false;
                }

                hasEnabled = true;
                enabled = parts[2] == "1";
            }

            return true;
        }

        private static bool IsCommandWord(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 32)
            {
                return false;
            }

            for (var i = 0; i < value.Length; i++)
            {
                var character = value[i];
                if ((character < 'a' || character > 'z') && character != '-')
                {
                    return false;
                }
            }

            return true;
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

        // RtcSession.CallState is internal. The SDK already logs each change at info.
        // The UI Toolkit sample creates its client with StreamLogLevel.All, so this line is present.
        private static bool TryReadCallState(string message, out string state)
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

        private static void CommandFailed(string cmd, string error)
        {
            if (string.IsNullOrEmpty(error))
            {
                error = "error";
            }

            error = error.Replace("\r", " ").Replace("\n", " ");
            if (error.Length > 180)
            {
                error = error.Substring(0, 180);
            }

            Debug.Log("ADBTEST event name=command-failed cmd=" + cmd + " error=" + error);
        }

        private static string Bit(bool value) => value ? "1" : "0";
    }
}
