using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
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
    /// <c>join</c> may also take a call id and an optional create flag: <c>&lt;id&gt; join &lt;callId&gt; [0|1]</c>.
    /// iOS cannot append, so the host writes one whole line to <c>adbtest-action</c> instead.
    /// Every <c>ADBTEST</c> line is also appended to <see cref="EventsFileName"/> so the host can
    /// copy a small probe file instead of the Unity session log.
    /// </summary>
    internal sealed class AdbTestHook : MonoBehaviour
    {
        public const string CommandFileName = "adbtest-cmd";
        public const string EventsFileName = "adbtest-events";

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
        private MediaProbe _probe;
        private string _actionPath;
        private bool _commandFailed;
        private string _commandFilePath;
        private string _eventsPath;
        private long _commandFileOffset;
        private bool _loggedEventWriteFailure;
        private string _lastCallId = "";
        private float _nextHeartbeat;
        private float _nextCommandPoll;
        private float _nextFindApp;
        private bool _paused;
        private bool _joinBusy;
        private bool _leaveBusy;
        private bool _leaveDuringJoin;
        private int _pendingAction;
        private bool _loggedHeartbeatFailure;
        private bool _loggedReadFailure;

        private void Awake()
        {
            _commandFilePath = Path.Combine(Application.persistentDataPath, CommandFileName);
            _eventsPath = Path.Combine(Application.persistentDataPath, EventsFileName);
            ResetEventsFile();
            _actionPath = Path.Combine(Application.persistentDataPath, "adbtest-action");
            try
            {
                File.Delete(_actionPath);
            }
            catch (IOException) { _actionPath = null; }
            catch (UnauthorizedAccessException) { _actionPath = null; }

            // Commands left over from an earlier run must not replay on start.
            _commandFileOffset = ReadCommandFileLength();
            _lastCallId = ReadStoredCallId();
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
                PollAction();
            }

            Heartbeat();
            _probe.Tick(_call);
        }

        private void OnApplicationPause(bool paused)
        {
            _paused = paused;
            _probe?.Pause(paused);
            ProbeLog("ADBTEST event name=pause value=" + Bit(paused));
        }

        private void OnDestroy()
        {
            if (_probe != null)
            {
                _probe.StateChanged -= OnCallingStateChanged;
                _probe.Dispose();
            }

            UnbindCall();

            var client = _app != null ? _app.Client : null;
            if (client != null)
            {
                client.CallJoined -= OnCallStarted;
                client.CallLeft -= OnCallLeft;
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
            _probe = new MediaProbe(app.Client);
            _probe.StateChanged += OnCallingStateChanged;
            _app.Client.CallJoined += OnCallStarted;
            _app.Client.CallLeft += OnCallLeft;
            if (_app.Client.ActiveCall != null)
            {
                OnCallStarted(_app.Client.ActiveCall);
            }

            ProbeLog("ADBTEST event name=hook-ready");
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

        private void OnCallLeft(IStreamCall call, CallLeaveReason reason) => UnbindCall();

        // Unlike adb shell, devicectl can only copy whole files. Consume a single complete command
        // and echo its sequence in the snapshot so neither platform can pass on pre-action data.
        private void PollAction()
        {
            if (!File.Exists(_actionPath))
                return;

            string line;
            try
            {
                if (new FileInfo(_actionPath).Length > MaxCommandLineLength)
                {
                    File.Delete(_actionPath);
                    CommandFailed("file", "bad-format");
                    return;
                }
                line = File.ReadAllText(_actionPath);
                if (!line.EndsWith("\n", StringComparison.Ordinal))
                    return;
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }

            if (!TryParseCommand(line, out var cmd, out var hasEnabled, out var enabled, out var callId, out var create) ||
                !int.TryParse(line.Split(' ')[0], out var action) || action <= 0 ||
                !(cmd is "status" or "flip-camera" or "audio" or "video" or "join" or "leave"
                    or "go-away" or "drop-sfu"))
            {
                try { File.Delete(_actionPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return;
            }

            // Keep the file until join or leave can start, so a busy player does not drop the command.
            if ((cmd is "join" or "leave") && (_joinBusy || _leaveBusy))
                return;

            try
            {
                File.Delete(_actionPath);
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }

            _commandFailed = false;
            _pendingAction = action;
            Apply(cmd, hasEnabled, enabled, callId, create);
            if (cmd is not "join" and not "leave")
                FinishAction();
        }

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
                string callId;
                bool create;
                if (line.Length > MaxCommandLineLength ||
                    !TryParseCommand(line, out cmd, out hasEnabled, out enabled, out callId, out create))
                {
                    CommandFailed("file", "bad-format");
                    continue;
                }

                Apply(cmd, hasEnabled, enabled, callId, create);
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
                    CommandFailed("file", exception.GetType().Name);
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
                CommandFailed("file", exception.GetType().Name);
                return 0;
            }
        }

        private void Apply(string cmd, bool hasEnabled, bool enabled, string callId = null, bool create = false)
        {
            switch (cmd)
            {
                case "status":
                    ProbeLog("ADBTEST event name=command cmd=status enabled=na");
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
                    Join(callId, create);
                    break;
                case "flip-camera":
                    FlipCamera();
                    break;
                case "go-away":
                    InjectSfuRecovery(cmd, dropSocket: false);
                    break;
                case "drop-sfu":
                    InjectSfuRecovery(cmd, dropSocket: true);
                    break;
                default:
                    CommandFailed("file", "unknown-cmd");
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

            ProbeLog("ADBTEST event name=command cmd=" + cmd + " enabled=" + Bit(enabled));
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
                CommandFailed(cmd, exception.GetType().Name);
            }
        }

        private async void Leave()
        {
            var client = _app.Client;
            if (client == null)
            {
                CommandFailed("leave", "no-client");
                FinishAction();
                return;
            }

            ProbeLog("ADBTEST event name=command cmd=leave enabled=na");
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
                    CommandFailed("leave", exception.GetType().Name);
                }

                FinishAction();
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
                CommandFailed("leave", exception.GetType().Name);
            }
            finally
            {
                _leaveBusy = false;
                FinishAction();
            }
        }

        private async void Join(string requestedId, bool create)
        {
            var client = _app.Client;
            if (client == null)
            {
                CommandFailed("join", "no-client");
                FinishAction();
                return;
            }

            var callId = string.IsNullOrEmpty(requestedId) ? _lastCallId : requestedId;
            if (string.IsNullOrEmpty(callId))
            {
                CommandFailed("join", "no-call-id");
                FinishAction();
                return;
            }

            if (_joinBusy)
            {
                CommandFailed("join", "busy");
                FinishAction();
                return;
            }

            _lastCallId = callId;
            ProbeLog("ADBTEST event name=command cmd=join enabled=na");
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
                await _app.JoinCallAsync(callId, create);
                var joinedCall = _call;
                if (!_leaveDuringJoin && (joinedCall == null || joinedCall.Id != callId))
                {
                    CommandFailed("join", "not-joined");
                }
            }
            catch (Exception exception)
            {
                CommandFailed("join", exception.GetType().Name);
            }
            finally
            {
                _joinBusy = false;
                FinishAction();
            }
        }

        private void FinishAction()
        {
            if (_pendingAction <= 0 || _probe == null)
            {
                return;
            }

            _probe.Acknowledge(_pendingAction, _commandFailed);
            _pendingAction = 0;
        }

        private void InjectSfuRecovery(string cmd, bool dropSocket)
        {
            var client = _app.Client;
            if (client == null)
            {
                CommandFailed(cmd, "no-client");
                return;
            }

            RtcSession session;
            try
            {
                session = ((IInternalStreamVideoClient)client).InternalLowLevelClient?.RtcSession;
            }
            catch (Exception exception)
            {
                CommandFailed(cmd, exception.GetType().Name);
                return;
            }

            if (session == null)
            {
                CommandFailed(cmd, "no-session");
                return;
            }

            if (session.CallState != CallingState.Joined)
            {
                CommandFailed(cmd, "not-joined");
                return;
            }

            // Log the command before the seam runs. GoAway and drop both change calling state
            // synchronously, and that change writes its own ADBTEST local line.
            ProbeLog("ADBTEST event name=command cmd=" + cmd + " enabled=na");
            var accepted = dropSocket ? session.DebugDropSfuSocket() : session.DebugReceiveGoAway();
            if (!accepted)
            {
                CommandFailed(cmd, "no-session");
                return;
            }

            LogLocal();
        }

        private void OnCallingStateChanged()
        {
            if (_probe == null || _app == null)
            {
                return;
            }

            try
            {
                LogLocal();
            }
            catch (Exception exception)
            {
                CommandFailed("state", exception.GetType().Name);
            }
        }

        private void FlipCamera()
        {
            if (_app.Client == null)
            {
                CommandFailed("flip-camera", "no-client");
                return;
            }

            ProbeLog("ADBTEST event name=command cmd=flip-camera enabled=na");
            try
            {
                var before = _app.Client.VideoDeviceManager.SelectedDevice;
                _app.SwitchCamera();
                if (_app.Client.VideoDeviceManager.SelectedDevice == before)
                    CommandFailed("flip-camera", "no-camera-change");
            }
            catch (Exception exception)
            {
                CommandFailed("flip-camera", exception.GetType().Name);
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
                CommandFailed("heartbeat", exception.GetType().Name);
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
            ProbeLog(
                "ADBTEST local call=" + MediaProbe.Alias(callId)
                + " state=" + _probe.State
                + " session=" + MediaProbe.Alias(session)
                + " sfu=" + MediaProbe.Alias(_probe.SfuHost)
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
                ProbeLog(
                    "ADBTEST remote user=" + MediaProbe.Alias(participant.UserId)
                    + " session=" + MediaProbe.Alias(participant.SessionId)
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

            ProbeLog(
                "ADBTEST event name=participant-joined user=" + MediaProbe.Alias(participant.UserId)
                + " session=" + MediaProbe.Alias(participant.SessionId));
            Watch(participant);
        }

        private void OnParticipantLeft(string sessionId, string userId)
        {
            // The participant is already gone from the call, so only the watched set tells a remote session apart.
            if (!Unwatch(sessionId))
            {
                return;
            }

            ProbeLog("ADBTEST event name=participant-left user=" + MediaProbe.Alias(userId)
                + " session=" + MediaProbe.Alias(sessionId));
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
                + " user=" + MediaProbe.Alias(participant.UserId)
                + " session=" + MediaProbe.Alias(participant.SessionId)
                + " kind=" + kind;
            if (includeEnabled)
            {
                line += " enabled=" + Bit(enabled);
            }

            ProbeLog(line);
        }

        private static bool TryParseCommand(string content, out string cmd, out bool hasEnabled, out bool enabled,
            out string callId, out bool create)
        {
            cmd = null;
            hasEnabled = false;
            enabled = false;
            callId = null;
            create = false;

            var parts = content.Trim().Split(' ');
            if (parts.Length < 2 || parts.Length > 4 || parts[0].Length == 0 || !IsCommandWord(parts[1]))
            {
                return false;
            }

            cmd = parts[1];
            if (cmd == "join")
            {
                if (parts.Length == 2)
                {
                    return true;
                }

                if (!IsCallId(parts[2]))
                {
                    return false;
                }

                callId = parts[2];
                if (parts.Length == 3)
                {
                    return true;
                }

                if (parts[3] != "0" && parts[3] != "1")
                {
                    return false;
                }

                create = parts[3] == "1";
                return true;
            }

            if (parts.Length == 4)
            {
                return false;
            }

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

        private static bool IsCallId(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 64)
            {
                return false;
            }

            for (var i = 0; i < value.Length; i++)
            {
                var character = value[i];
                var letter = (character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z');
                var digit = character >= '0' && character <= '9';
                if (!letter && !digit && character != '-' && character != '_')
                {
                    return false;
                }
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

        private string ReadStoredCallId()
        {
            try
            {
                return PlayerPrefs.GetString(LastCallIdPrefKey, "");
            }
            catch (Exception)
            {
                ProbeLogWarning("ADBTEST event name=preferences-read-failed");
                return "";
            }
        }

        private void RememberCallId(string callId)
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
            catch (Exception)
            {
                // This process still has the id in memory. command-failed would stop the run.
                ProbeLogWarning("ADBTEST event name=preferences-write-failed");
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

        private void CommandFailed(string cmd, string error)
        {
            _commandFailed = true;
            ProbeLog("ADBTEST event name=command-failed cmd=" + cmd + " error=" + error);
        }

        private void ProbeLog(string line)
        {
            Debug.Log(line);
            AppendEvent(line);
        }

        private void ProbeLogWarning(string line)
        {
            Debug.LogWarning(line);
            AppendEvent(line);
        }

        private void ResetEventsFile()
        {
            try
            {
                File.WriteAllText(_eventsPath, "");
            }
            catch (IOException)
            {
                _eventsPath = null;
            }
            catch (UnauthorizedAccessException)
            {
                _eventsPath = null;
            }
        }

        private void AppendEvent(string line)
        {
            if (string.IsNullOrEmpty(_eventsPath) || string.IsNullOrEmpty(line))
            {
                return;
            }

            try
            {
                var stamp = DateTime.Now.ToString("M/d/yyyy h:mm:ss tt", CultureInfo.InvariantCulture);
                File.AppendAllText(_eventsPath, "[" + stamp + "] " + line + "\n");
                _loggedEventWriteFailure = false;
            }
            catch (Exception)
            {
                if (_loggedEventWriteFailure)
                {
                    return;
                }

                _loggedEventWriteFailure = true;
                Debug.LogWarning("ADBTEST event name=events-write-failed");
            }
        }

        private static string Bit(bool value) => value ? "1" : "0";
    }
}
