using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using StreamVideo.Core;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.ExampleProject.UIToolkit.Views;
using UnityEngine;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

namespace StreamVideo.ExampleProject.UIToolkit.Screens
{
    /// <summary>
    /// Active call: participant grid, call duration, and call controls.
    /// Shows "Joining..." until the call is started, then renders participants.
    /// </summary>
    internal sealed class CallScreen : ScreenBase
    {
        public CallScreen(VideoChatApp app, VisualElement root)
            : base(app, root)
        {
            _timerContainer = root.Q("call-timer");
            _timerLabel = root.Q<Label>("timer-label");
            _joiningLabel = root.Q<Label>("joining-label");
            _stage = root.Q("stage");
            _tilesContainer = root.Q("tiles");
            _bottomBar = root.Q("bottom-bar");
            _flipCameraButton = root.Q<Button>("flip-camera-button");
            _livestreamStatusPill = root.Q("livestream-status-pill");
            _livestreamStatusLabel = root.Q<Label>("livestream-status-label");

            _micButton = root.Q<Button>("mic-button");
            _micIcon = root.Q("mic-icon");
            _viewerAudioMuteButton = root.Q<Button>("viewer-audio-mute-button");
            _cameraButton = root.Q<Button>("camera-button");
            _cameraIcon = root.Q("camera-icon");
            _shareButton = root.Q<Button>("share-button");
            _livestreamDrawerButton = root.Q<Button>("livestream-drawer-button");
            _audioTuningButton = root.Q<Button>("audio-tuning-button");
            _audioTuningDrawer = new AudioTuningDrawer(root.Q("audio-tuning-drawer"), () => SetAudioTuningDrawerOpen(false));

            _meetingLive = root.Q("meeting-live");
            _meetingLiveTitle = root.Q<Label>("meeting-live-title");
            _meetingLiveDetails = root.Q("meeting-live-details");
            _meetingLiveChevron = root.Q("meeting-live-chevron");
            _callIdLabel = root.Q<Label>("call-id-label");

            _waitingOverlay = root.Q("waiting-overlay");
            _waitingBadgeLabel = root.Q<Label>("waiting-badge-label");
            _waitingTitleLabel = root.Q<Label>("waiting-title-label");
            _waitingNoticeLabel = root.Q<Label>("waiting-notice-label");
            _waitingCallIdLabel = root.Q<Label>("waiting-call-id-label");
            _waitingParticipantsLabel = root.Q<Label>("waiting-participants-label");
            _waitingJoinAheadLabel = root.Q<Label>("waiting-join-ahead-label");
            _waitingHlsLabel = root.Q<Label>("waiting-hls-label");
            _waitingErrorLabel = root.Q<Label>("waiting-error-label");
            _waitingAutoJoinToggle = root.Q<Toggle>("waiting-auto-join-toggle");
            _waitingAutoWatchToggle = root.Q<Toggle>("waiting-auto-watch-toggle");
            _waitingJoinButton = root.Q<Button>("waiting-join-button");

            _endedOverlay = root.Q("ended-overlay");
            _endedCallIdLabel = root.Q<Label>("ended-call-id-label");
            _endedBackButton = root.Q<Button>("ended-back-button");

            _livestreamDrawer = root.Q("livestream-drawer");
            _drawerCallIdLabel = root.Q<Label>("drawer-call-id-label");
            _drawerStateLabel = root.Q<Label>("drawer-state-label");
            _drawerParticipantsLabel = root.Q<Label>("drawer-participants-label");
            _drawerLiveStartedLabel = root.Q<Label>("drawer-live-started-label");
            _drawerEgressLabel = root.Q<Label>("drawer-egress-label");
            _drawerFlagsLabel = root.Q<Label>("drawer-flags-label");
            _drawerCopyHlsButton = root.Q<Button>("drawer-copy-hls-button");
            _drawerFeedbackLabel = root.Q<Label>("drawer-feedback-label");
            _drawerHostControls = root.Q("drawer-host-controls");
            _goLiveOptionsRow = root.Q("go-live-options-row");
            _stopLiveOptionsRow = root.Q("stop-live-options-row");
            _optStartHlsToggle = root.Q<Toggle>("opt-start-hls-toggle");
            _optStartRecordingToggle = root.Q<Toggle>("opt-start-recording-toggle");
            _optContinueHlsToggle = root.Q<Toggle>("opt-continue-hls-toggle");
            _optContinueRecordingToggle = root.Q<Toggle>("opt-continue-recording-toggle");
            _goLiveButton = root.Q<Button>("go-live-button");
            _hlsToggleButton = root.Q<Button>("hls-toggle-button");
            _recordingToggleButton = root.Q<Button>("recording-toggle-button");
            _listRecordingsButton = root.Q<Button>("list-recordings-button");
            _recordingsListLabel = root.Q<Label>("recordings-list-label");

            _effectsButton = root.Q<Button>("effects-button");
            _effectsMenu = root.Q("effects-menu");
            _effectNoneButton = root.Q<Button>("effect-none");
            _effectBlurButton = root.Q<Button>("effect-blur");

            _audioRouteButton = root.Q<Button>("audio-route-button");
            _audioRouteIcon = root.Q("audio-route-icon");
            _audioRouteMenu = root.Q("audio-route-menu");
            _routeSpeakerButton = root.Q<Button>("route-speaker");
            _routeEarpieceButton = root.Q<Button>("route-earpiece");
            _routeHeadsetButton = root.Q<Button>("route-headset");

            _callRoot = root.Q("call-screen") ?? root;
            _screenSharePanel = root.Q("screen-share-panel");
            _screenShareVideo = root.Q("screen-share-video");
            _screenShareLabel = root.Q<Label>("screen-share-label");
            _screenShareSurface = new VideoSurface(_screenShareVideo, VideoFitMode.Contain);

            _sharingBanner = root.Q("sharing-banner");
            _sharingStopButton = root.Q<Button>("sharing-stop-button");

            root.Q<Button>("leave-button").clicked += App.LeaveCall;
            root.Q<Button>("meeting-live-toggle").clicked += ToggleMeetingLiveDetails;
            root.Q<Button>("copy-call-id-button").clicked += () => GUIUtility.systemCopyBuffer = _callIdLabel.text;
            root.Q<Button>("waiting-copy-id-button").clicked += () => GUIUtility.systemCopyBuffer = _waitingCallIdLabel.text;
            root.Q<Button>("drawer-copy-id-button").clicked += () => GUIUtility.systemCopyBuffer = _drawerCallIdLabel.text;
            root.Q<Button>("drawer-close-button").clicked += () => SetLivestreamDrawerOpen(false);
            _livestreamDrawerButton.clicked += ToggleLivestreamDrawer;
            _audioTuningButton.clicked += ToggleAudioTuningDrawer;
            _drawerCopyHlsButton.clicked += OnCopyHlsUrlClicked;
            _goLiveButton.clicked += OnGoLiveClicked;
            _hlsToggleButton.clicked += OnHlsToggleClicked;
            _recordingToggleButton.clicked += OnRecordingToggleClicked;
            _listRecordingsButton.clicked += OnListRecordingsClicked;
            _waitingJoinButton.clicked += OnWaitingJoinClicked;
            _endedBackButton.clicked += App.LeaveCall;
            _waitingAutoJoinToggle.RegisterValueChangedCallback(evt =>
            {
                _autoJoinOnLiveStarted = evt.newValue;
                if (_watchedCall != null && _call == null)
                {
                    if (VideoChatApp.IsCallEnded(_watchedCall))
                    {
                        ShowEnded(_watchedCall.Id);
                        return;
                    }

                    if (_autoJoinOnLiveStarted && !_watchedCall.Backstage)
                    {
                        TryJoinWatchedCallAsync();
                    }
                }
            });
            _waitingAutoWatchToggle.RegisterValueChangedCallback(evt => App.AutoWatchOnStopLive = evt.newValue);
            _viewerAudioMuteButton.clicked += ToggleViewerAudioMute;
            _flipCameraButton.clicked += App.SwitchCamera;
            _micButton.clicked += App.ToggleMicrophone;
            _cameraButton.clicked += App.ToggleCamera;
            _shareButton.clicked += OnShareClicked;
            _sharingStopButton.clicked += OnStopSharingClicked;
            _effectsButton.clicked += ToggleEffectsMenu;
            _effectNoneButton.clicked += () => SetBlur(null);
            _effectBlurButton.clicked += () => SetBlur(BackgroundFilter.Blur());
            _audioRouteButton.clicked += ToggleAudioRouteMenu;
            _routeSpeakerButton.clicked += () => SelectAudioOutputRoute(AudioOutputRoute.Speaker);
            _routeEarpieceButton.clicked += () => SelectAudioOutputRoute(AudioOutputRoute.Earpiece);
            _routeHeadsetButton.clicked += () => SelectAudioOutputRoute(AudioOutputRoute.Headset);
        }

        /// <summary>
        /// Show the screen while the call connection is being established. The call duration starts counting from now.
        /// </summary>
        public void ShowJoining(string callId)
        {
            Unbind();

            App.RefreshCapturePermissions();
            _callIdLabel.text = callId;
            _joiningLabel.text = "Joining...";
            _joiningLabel.RemoveFromClassList(HiddenClass);
            _meetingLive.AddToClassList(HiddenClass);
            SetMeetingLiveExpanded(false);
            _lastFlipCameraPermission = App.HasCameraCapturePermission;

            _callDuration.Restart();
            SubscribeAudioOutputRoute();
            UpdateRoleControls();
            UpdateAudioRouteControls();
            UpdateLivestreamUi();
            SetVisible();
        }

        /// <summary>
        /// Show a transitional state while a livestream viewer re-fetches call state after the host stopped live.
        /// </summary>
        public void ShowRewatching(string callId, string message = "Returning to backstage...")
        {
            Unbind(preserveViewerAudioMute: App.IsLivestreamViewer);

            _callIdLabel.text = callId;
            _joiningLabel.text = message;
            _joiningLabel.RemoveFromClassList(HiddenClass);
            _meetingLive.AddToClassList(HiddenClass);
            SetMeetingLiveExpanded(false);

            SubscribeAudioOutputRoute();
            UpdateRoleControls();
            UpdateAudioRouteControls();
            UpdateLivestreamUi();
            SetVisible();
        }

        /// <summary>
        /// Show the dedicated ended state for a livestream viewer when the livestream has ended.
        /// </summary>
        public void ShowEnded(string callId)
        {
            Unbind();
            App.SetKeepScreenAwake(false);

            _isEnded = true;
            _callDuration.Stop();
            _callIdLabel.text = callId ?? string.Empty;
            _joiningLabel.AddToClassList(HiddenClass);
            _meetingLive.AddToClassList(HiddenClass);
            SetMeetingLiveExpanded(false);

            var hasCallId = !string.IsNullOrEmpty(callId);
            _endedCallIdLabel.text = hasCallId ? "Call ID: " + callId : string.Empty;
            _endedCallIdLabel.EnableInClassList(HiddenClass, !hasCallId);
            _endedOverlay.RemoveFromClassList(HiddenClass);

            UpdateEndedUi();
            UpdateRoleControls();
            UpdateAudioRouteControls();
            UpdateLivestreamUi();
            SetVisible();
        }

        /// <summary>
        /// Show the Waiting / Backstage overlay for a livestream viewer watching via <see cref="IStreamVideoClient.GetCallAsync(StreamCallType, string)"/>.
        /// </summary>
        public void ShowWatching(IStreamCall watchedCall, bool autoJoinIfAlreadyLive = true, string notice = null)
        {
            if (VideoChatApp.IsCallEnded(watchedCall))
            {
                ShowEnded(watchedCall.Id);
                return;
            }

            Unbind(preserveViewerAudioMute: IsVisible && App.IsLivestreamViewer);
            App.SetKeepScreenAwake(true);

            _watchedCall = watchedCall;
            _callIdLabel.text = watchedCall != null ? watchedCall.Id : string.Empty;
            _joiningLabel.AddToClassList(HiddenClass);
            _meetingLive.AddToClassList(HiddenClass);
            SetMeetingLiveExpanded(false);

            SetWaitingNotice(notice);
            SetWaitingError(null);
            _waitingAutoJoinToggle.SetValueWithoutNotify(_autoJoinOnLiveStarted);
            _waitingAutoWatchToggle.SetValueWithoutNotify(App.AutoWatchOnStopLive);
            _waitingOverlay.RemoveFromClassList(HiddenClass);

            SubscribeLivestreamEvents(watchedCall);
            SubscribeAudioOutputRoute();
            _callDuration.Restart();

            UpdateRoleControls();
            UpdateAudioRouteControls();
            UpdateLivestreamUi();
            SetVisible();

            if (autoJoinIfAlreadyLive && watchedCall != null && !watchedCall.Backstage && _autoJoinOnLiveStarted)
            {
                TryJoinWatchedCallAsync();
            }
        }

        public void Bind(IStreamCall call)
        {
            var preserveViewerAudioMute = App.IsLivestreamViewer && _watchedCall != null;
            Unbind(preserveViewerAudioMute);

            App.RefreshCapturePermissions();
            _call = call;
            _callIdLabel.text = call.Id;
            _joiningLabel.AddToClassList(HiddenClass);
            _waitingOverlay.AddToClassList(HiddenClass);

            if (_viewerAudioMuted)
            {
                App.Client?.PauseMobileAudioPlayback();
            }

            foreach (var participant in call.Participants)
            {
                AddParticipant(participant);
            }

            _call.ParticipantJoined += OnParticipantJoined;
            _call.ParticipantLeft += OnParticipantLeft;
            _call.ParticipantTrackAdded += OnParticipantTrackAdded;
            _call.SortedParticipantsUpdated += OnSortedParticipantsUpdated;
            SubscribeLivestreamEvents(_call);
            SubscribeAudioOutputRoute();
            UpdateRoleControls();
            UpdateBlurControls();
            UpdateAudioRouteControls();
            UpdateLivestreamUi();
        }

        protected override void OnHide()
        {
            Unbind();
            _callDuration.Stop();
        }

        protected override void OnUpdate()
        {
            if (_isEnded)
            {
                return;
            }

            UpdateTimerLabel();

            var client = App.Client;
            var hasCameraPermission = App.HasCameraCapturePermission;
            var hasMicPermission = App.HasMicrophoneCapturePermission;
            CallControls.UpdateDeviceButton(_cameraButton, _cameraIcon, client.VideoDeviceManager.IsEnabled,
                "icon--videocam", "icon--videocam-off", isAvailable: hasCameraPermission);
            CallControls.UpdateDeviceButton(_micButton, _micIcon, client.AudioDeviceManager.IsEnabled,
                "icon--mic", "icon--mic-off", isAvailable: hasMicPermission);
            if (_lastFlipCameraPermission != hasCameraPermission)
            {
                _lastFlipCameraPermission = hasCameraPermission;
                UpdateRoleControls();
            }

            UpdateLivestreamUi();
            _audioTuningDrawer.Update();

            if (_call == null)
            {
                HideScreenShareUi();
                UpdateBlurControls();
                UpdateAudioRouteControlsOnFrame();
                return;
            }

            UpdateScreenShareControls();
            UpdateRemoteScreenShare();

            if (App.IsLivestreamViewer)
            {
                var waitingForHostVideo = _tiles.Count == 0 && !_isPresenting;
                _joiningLabel.text = "Waiting for host video...";
                _joiningLabel.EnableInClassList(HiddenClass, !waitingForHostVideo);
            }
            else
            {
                _joiningLabel.AddToClassList(HiddenClass);
            }

            var isAlone = _tiles.Count <= 1;
            var showMeetingLive = !App.IsLivestreamViewer && isAlone && !_isPresenting && !_livestreamDrawerOpen && !_audioTuningDrawerOpen;
            _meetingLive.EnableInClassList(HiddenClass, !showMeetingLive);
            if (showMeetingLive)
            {
                _meetingLiveTitle.text = App.IsLivestream
                    ? (_call.Backstage ? "Your Livestream is Ready!" : "Your Livestream is Live!")
                    : "Your Meeting is Live!";
            }

            UpdateBlurControls();
            UpdateAudioRouteControlsOnFrame();

            foreach (var tile in _tiles.Values)
            {
                tile.Update(highlightSpeaker: !isAlone);
            }

            var stageSize = _stage.contentRect.size;
            var tileArea = GetTileArea();
            if (_isLayoutDirty || tileArea != _lastStageSize || stageSize != _lastCallStageSize)
            {
                _isLayoutDirty = false;
                _lastStageSize = tileArea;
                _lastCallStageSize = stageSize;
                LayoutTiles(tileArea);
            }
        }

        private const float TileGap = 8;
        private const float BottomBarHeight = 72f;
        private const float AudioRoutePollIntervalSeconds = 1f;
        private const string SelectedClass = "is-selected";
        private const string LiveClass = "is-live";
        private const string DangerClass = "is-danger";
        private const string OffClass = "is-off";
        private const string PresentingClass = "call--presenting";
        private const string ScreenShareLabelBelowBannerClass = "screen-share-panel__label--below-banner";

        private readonly VisualElement _timerContainer;
        private readonly Label _timerLabel;
        private readonly Label _joiningLabel;
        private readonly VisualElement _stage;
        private readonly VisualElement _callRoot;
        private readonly VisualElement _tilesContainer;
        private readonly VisualElement _bottomBar;
        private readonly Button _flipCameraButton;
        private readonly VisualElement _livestreamStatusPill;
        private readonly Label _livestreamStatusLabel;
        private readonly Button _micButton;
        private readonly VisualElement _micIcon;
        private readonly Button _viewerAudioMuteButton;
        private readonly Button _cameraButton;
        private readonly VisualElement _cameraIcon;
        private readonly Button _shareButton;
        private readonly Button _livestreamDrawerButton;
        private readonly Button _audioTuningButton;
        private readonly AudioTuningDrawer _audioTuningDrawer;
        private readonly VisualElement _meetingLive;
        private readonly Label _meetingLiveTitle;
        private readonly VisualElement _meetingLiveDetails;
        private readonly VisualElement _meetingLiveChevron;
        private readonly Label _callIdLabel;
        private readonly VisualElement _waitingOverlay;
        private readonly Label _waitingBadgeLabel;
        private readonly Label _waitingTitleLabel;
        private readonly Label _waitingNoticeLabel;
        private readonly Label _waitingCallIdLabel;
        private readonly Label _waitingParticipantsLabel;
        private readonly Label _waitingJoinAheadLabel;
        private readonly Label _waitingHlsLabel;
        private readonly Label _waitingErrorLabel;
        private readonly Toggle _waitingAutoJoinToggle;
        private readonly Toggle _waitingAutoWatchToggle;
        private readonly Button _waitingJoinButton;
        private readonly VisualElement _endedOverlay;
        private readonly Label _endedCallIdLabel;
        private readonly Button _endedBackButton;
        private readonly VisualElement _livestreamDrawer;
        private readonly Label _drawerCallIdLabel;
        private readonly Label _drawerStateLabel;
        private readonly Label _drawerParticipantsLabel;
        private readonly Label _drawerLiveStartedLabel;
        private readonly Label _drawerEgressLabel;
        private readonly Label _drawerFlagsLabel;
        private readonly Button _drawerCopyHlsButton;
        private readonly Label _drawerFeedbackLabel;
        private readonly VisualElement _drawerHostControls;
        private readonly VisualElement _goLiveOptionsRow;
        private readonly VisualElement _stopLiveOptionsRow;
        private readonly Toggle _optStartHlsToggle;
        private readonly Toggle _optStartRecordingToggle;
        private readonly Toggle _optContinueHlsToggle;
        private readonly Toggle _optContinueRecordingToggle;
        private readonly Button _goLiveButton;
        private readonly Button _hlsToggleButton;
        private readonly Button _recordingToggleButton;
        private readonly Button _listRecordingsButton;
        private readonly Label _recordingsListLabel;
        private readonly Button _effectsButton;
        private readonly VisualElement _effectsMenu;
        private readonly Button _effectNoneButton;
        private readonly Button _effectBlurButton;
        private readonly Button _audioRouteButton;
        private readonly VisualElement _audioRouteIcon;
        private readonly VisualElement _audioRouteMenu;
        private readonly Button _routeSpeakerButton;
        private readonly Button _routeEarpieceButton;
        private readonly Button _routeHeadsetButton;
        private readonly VisualElement _screenSharePanel;
        private readonly VisualElement _screenShareVideo;
        private readonly Label _screenShareLabel;
        private readonly VideoSurface _screenShareSurface;
        private readonly VisualElement _sharingBanner;
        private readonly Button _sharingStopButton;

        // Keyed by session ID because a single user can join from multiple devices
        private readonly Dictionary<string, CallParticipantTile> _tiles = new Dictionary<string, CallParticipantTile>();
        private readonly Stopwatch _callDuration = new Stopwatch();

        private IStreamCall _call;
        private IStreamCall _watchedCall;
        private IStreamCall _livestreamEventsCall;
        private IStreamAudioDeviceManager _audioDeviceManager;
        private AudioOutputRoute _selectedOutputRoute = AudioOutputRoute.Speaker;
        private float _nextAudioRoutePollTime;
        private bool _isUpdatingAudioRouteControls;
        private bool _isLayoutDirty;
        private bool _isMeetingLiveExpanded;
        private bool _effectsOpen;
        private bool _audioRouteMenuOpen;
        private bool _livestreamDrawerOpen;
        private bool _audioTuningDrawerOpen;
        private bool _isEnded;
        private bool _autoJoinOnLiveStarted = true;
        private bool _viewerJoinInFlight;
        private bool _viewerAudioMuted;
        private bool _livestreamActionInFlight;
        private bool _isPresenting;
        private bool _shareActionInFlight;
        private bool? _lastFlipCameraPermission;
        private Vector2 _lastStageSize;
        private Vector2 _lastCallStageSize;

        private IStreamVideoCallParticipant _boundScreenShareParticipant;
        private IDisposable _screenShareBinding;

        private IStreamCall CurrentLivestreamCall => _call ?? _watchedCall;

        private void Unbind(bool preserveViewerAudioMute = false)
        {
            if (_call != null)
            {
                _call.ParticipantJoined -= OnParticipantJoined;
                _call.ParticipantLeft -= OnParticipantLeft;
                _call.ParticipantTrackAdded -= OnParticipantTrackAdded;
                _call.SortedParticipantsUpdated -= OnSortedParticipantsUpdated;
                _call = null;
            }

            UnsubscribeLivestreamEvents();
            _watchedCall = null;
            _viewerJoinInFlight = false;
            _livestreamActionInFlight = false;

            UnsubscribeAudioOutputRoute();
            if (!preserveViewerAudioMute)
            {
                SetViewerAudioMuted(false);
            }

            foreach (var tile in _tiles.Values)
            {
                tile.Dispose();
            }

            _tiles.Clear();
            _effectsOpen = false;
            _audioRouteMenuOpen = false;
            _livestreamDrawerOpen = false;
            SetAudioTuningDrawerOpen(false);
            _isEnded = false;
            _waitingOverlay.AddToClassList(HiddenClass);
            _endedOverlay.AddToClassList(HiddenClass);
            _livestreamDrawer.AddToClassList(HiddenClass);
            _livestreamStatusPill.AddToClassList(HiddenClass);
            SetWaitingNotice(null);
            SetWaitingError(null);
            SetDrawerFeedback(null);
            SetRecordingsListText(null);
            ClearScreenShareBinding();
            HideScreenShareUi();
            UpdateEndedUi();
            UpdateRoleControls();
            UpdateBlurControls();
            UpdateAudioRouteControls();
        }

        private void OnParticipantJoined(IStreamVideoCallParticipant participant) => AddParticipant(participant);

        private void OnParticipantTrackAdded(IStreamVideoCallParticipant participant, IStreamTrack track)
        {
            if (_call == null || participant == null)
            {
                return;
            }

            AddParticipant(participant);
        }

        private void OnParticipantLeft(string sessionId, string userId)
        {
            if (_tiles.TryGetValue(sessionId, out var tile))
            {
                tile.Dispose();
                _tiles.Remove(sessionId);
                _isLayoutDirty = true;
            }
        }

        private void OnSortedParticipantsUpdated() => _isLayoutDirty = true;

        private void AddParticipant(IStreamVideoCallParticipant participant)
        {
            if (participant == null || _tiles.ContainsKey(participant.SessionId))
            {
                return;
            }

            if (ShouldSkipParticipantTile(participant))
            {
                return;
            }

            var root = App.ParticipantTileAsset.Instantiate();
            root.AddToClassList("call__tile");
            _tilesContainer.Add(root);

            var tile = new CallParticipantTile(participant, root, App);
            tile.SetAudioMuted(_viewerAudioMuted);
            _tiles.Add(participant.SessionId, tile);
            _isLayoutDirty = true;
        }

        private bool ShouldSkipParticipantTile(IStreamVideoCallParticipant participant)
        {
            if (!App.IsLivestream)
            {
                return false;
            }

            if (participant.IsLocalParticipant)
            {
                return App.IsLivestreamViewer && !HasPublishedOrReceivedMedia(participant);
            }

            return !HasPublishedOrReceivedMedia(participant);
        }

        private static bool HasPublishedOrReceivedMedia(IStreamVideoCallParticipant participant)
            => participant.VideoTrack != null
               || participant.AudioTrack != null
               || participant.ScreenShareTrack != null
               || participant.ScreenShareAudioTrack != null
               || participant.IsVideoEnabled
               || participant.IsAudioEnabled
               || participant.IsScreenSharing;

        /// <summary>
        /// Arrange tiles in a grid whose cells are as close to square as possible.
        /// This gives a vertical stack in portrait and a side-by-side layout in landscape.
        /// </summary>
        private void LayoutTiles(Vector2 area)
        {
            var count = _tiles.Count;
            if (count == 0 || !(area.x > 0) || !(area.y > 0))
            {
                return;
            }

            var columns = 1;
            var bestScore = float.MaxValue;
            for (var candidate = 1; candidate <= count; candidate++)
            {
                var rows = Mathf.CeilToInt(count / (float)candidate);
                var cellWidth = (area.x - TileGap * (candidate - 1)) / candidate;
                var cellHeight = (area.y - TileGap * (rows - 1)) / rows;
                if (cellWidth <= 0 || cellHeight <= 0)
                {
                    continue;
                }

                var emptyCells = rows * candidate - count;
                var score = Mathf.Abs(Mathf.Log(cellWidth / cellHeight)) + emptyCells * 0.1f;
                if (score < bestScore)
                {
                    bestScore = score;
                    columns = candidate;
                }
            }

            var rowCount = Mathf.CeilToInt(count / (float)columns);
            var width = (area.x - TileGap * (columns - 1)) / columns;
            var height = (area.y - TileGap * (rowCount - 1)) / rowCount;

            var index = 0;
            foreach (var tile in GetOrderedTiles())
            {
                var row = index / columns;
                var column = index % columns;
                var itemsInRow = Mathf.Min(columns, count - row * columns);

                // Center the last row when it is not full
                var rowOffset = (area.x - (itemsInRow * width + TileGap * (itemsInRow - 1))) / 2f;

                var style = tile.Root.style;
                style.left = rowOffset + column * (width + TileGap);
                style.top = row * (height + TileGap);
                style.width = width;
                style.height = height;
                index++;
            }
        }

        /// <summary>
        /// Remote participants in the SDK's sorted order, local participant last
        /// </summary>
        private IEnumerable<CallParticipantTile> GetOrderedTiles()
        {
            var sorted = _call.SortedParticipants
                .Where(p => !p.IsLocalParticipant)
                .Select(p => _tiles.TryGetValue(p.SessionId, out var tile) ? tile : null)
                .Where(t => t != null)
                .ToList();

            foreach (var tile in _tiles.Values)
            {
                if (!sorted.Contains(tile) && !tile.Participant.IsLocalParticipant)
                {
                    sorted.Add(tile);
                }
            }

            sorted.AddRange(_tiles.Values.Where(t => t.Participant.IsLocalParticipant));
            return sorted;
        }

        private Vector2 GetTileArea()
        {
            if (!_isPresenting)
            {
                return _tilesContainer.contentRect.size;
            }

            var stageSize = _stage.contentRect.size;
            return new Vector2(stageSize.x, Mathf.Max(0f, stageSize.y * 0.5f - TileGap));
        }

        private void UpdateScreenShareControls()
        {
            if (App.IsLivestreamViewer)
            {
                _shareButton.AddToClassList(HiddenClass);
                _sharingBanner.AddToClassList(HiddenClass);
                _screenShareLabel.EnableInClassList(ScreenShareLabelBelowBannerClass, false);
                return;
            }

            var supported = _call.IsScreenShareSupported;
            _shareButton.EnableInClassList(HiddenClass, !supported);

            var canShare = supported
                && _call.HasPermissions(OwnCapability.ScreenShare)
                && _call.Settings?.Screensharing?.Enabled == true;
            _shareButton.SetEnabled(canShare);

            var isSharing = _call.IsLocalScreenSharing;
            _shareButton.EnableInClassList(SelectedClass, isSharing);
            _sharingBanner.EnableInClassList(HiddenClass, !isSharing);
            _screenShareLabel.EnableInClassList(ScreenShareLabelBelowBannerClass, isSharing);
        }

        /// <summary>
        /// Show the first remote screenshare in <see cref="IStreamCall.SortedParticipants"/> order.
        /// Only one share is shown.
        /// </summary>
        private void UpdateRemoteScreenShare()
        {
            IStreamVideoCallParticipant sharer = null;
            foreach (var participant in _call.SortedParticipants)
            {
                if (!participant.IsLocalParticipant && participant.IsScreenSharing)
                {
                    sharer = participant;
                    break;
                }
            }

            if (sharer == null)
            {
                SetPresenting(false);
                ClearScreenShareBinding();
                return;
            }

            SetPresenting(true);
            _screenShareLabel.text = GetDisplayName(sharer) + " presenting";

            if (!ReferenceEquals(sharer, _boundScreenShareParticipant))
            {
                ClearScreenShareBinding();
                _boundScreenShareParticipant = sharer;
                _screenShareBinding = sharer.SetScreenShareRenderTarget(_screenShareSurface.TargetImage);
            }
        }

        private void SetPresenting(bool isPresenting)
        {
            if (_isPresenting == isPresenting)
            {
                return;
            }

            _isPresenting = isPresenting;
            ApplyPresentingLayout(isPresenting);
            _isLayoutDirty = true;
        }

        /// <summary>
        /// The call template root owns the presenting class. The instance wrapper is outside that stylesheet.
        /// Inline tile offsets keep the stacked layout even if the USS ancestor match does not apply.
        /// </summary>
        private void ApplyPresentingLayout(bool isPresenting)
        {
            _screenSharePanel.EnableInClassList(HiddenClass, !isPresenting);
            Root.EnableInClassList(PresentingClass, isPresenting);
            _callRoot.EnableInClassList(PresentingClass, isPresenting);
            _tilesContainer.style.top = isPresenting ? Length.Percent(50) : 0;
            _tilesContainer.style.marginTop = isPresenting ? TileGap : 0;
        }

        private void HideScreenShareUi()
        {
            _shareButton.AddToClassList(HiddenClass);
            _shareButton.EnableInClassList(SelectedClass, false);
            _shareButton.SetEnabled(false);
            _sharingBanner.AddToClassList(HiddenClass);
            _screenShareLabel.EnableInClassList(ScreenShareLabelBelowBannerClass, false);
            SetPresenting(false);
            ClearScreenShareBinding();
        }

        private async void OnShareClicked()
        {
            if (_shareActionInFlight || _call == null)
            {
                return;
            }

            _shareActionInFlight = true;
            try
            {
                if (_call.IsLocalScreenSharing)
                {
                    await _call.StopScreenShareAsync();
                }
                else
                {
                    await _call.StartScreenShareAsync();
                }
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
            finally
            {
                _shareActionInFlight = false;
            }
        }

        private async void OnStopSharingClicked()
        {
            if (_shareActionInFlight || _call == null)
            {
                return;
            }

            _shareActionInFlight = true;
            try
            {
                await _call.StopScreenShareAsync();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
            finally
            {
                _shareActionInFlight = false;
            }
        }

        private void ClearScreenShareBinding()
        {
            _screenShareBinding?.Dispose();
            _screenShareBinding = null;
            _boundScreenShareParticipant = null;
        }

        private static string GetDisplayName(IStreamVideoCallParticipant participant)
            => string.IsNullOrEmpty(participant.Name) ? participant.UserId : participant.Name;

        private void ToggleEffectsMenu()
        {
            if (_call == null || !_call.IsBackgroundFilterSupported)
            {
                return;
            }

            _effectsOpen = !_effectsOpen;
            if (_effectsOpen)
            {
                _audioRouteMenuOpen = false;
                _livestreamDrawerOpen = false;
                SetAudioTuningDrawerOpen(false);
                UpdateAudioRouteControls();
                UpdateLivestreamDrawerVisibility();
            }

            UpdateBlurControls();
        }

        private void SetBlur(BackgroundFilter filter)
        {
            if (_call == null)
            {
                return;
            }

            _call.SetBackgroundFilter(filter);
            UpdateBlurControls();
        }

        /// <summary>
        /// One blur action, the SDK default. The highlight follows <see cref="IStreamCall.ActiveBackgroundFilter"/>,
        /// so an internal quality change does not move it.
        /// </summary>
        private void UpdateBlurControls()
        {
            var available = !App.IsLivestreamViewer && _call != null && _call.IsBackgroundFilterSupported;
            if (!available)
            {
                _effectsOpen = false;
            }

            _effectsButton.EnableInClassList(HiddenClass, !available);
            _effectsButton.EnableInClassList(SelectedClass, available && _effectsOpen);
            _effectsMenu.EnableInClassList(HiddenClass, !available || !_effectsOpen);
            if (!available)
            {
                return;
            }

            PlaceFloatingMenu(_effectsMenu);
            var blurOn = _call.ActiveBackgroundFilter != null;
            _effectNoneButton.EnableInClassList(SelectedClass, !blurOn);
            _effectBlurButton.EnableInClassList(SelectedClass, blurOn);
        }

        private void SubscribeAudioOutputRoute()
        {
            if (App.IsLivestreamViewer)
            {
                UnsubscribeAudioOutputRoute();
                return;
            }

            var audioDeviceManager = App.Client?.AudioDeviceManager;
            if (audioDeviceManager == null || ReferenceEquals(_audioDeviceManager, audioDeviceManager))
            {
                return;
            }

            UnsubscribeAudioOutputRoute();
            _audioDeviceManager = audioDeviceManager;
            _audioDeviceManager.SelectedOutputRouteChanged += OnSelectedOutputRouteChanged;
        }

        private void UnsubscribeAudioOutputRoute()
        {
            if (_audioDeviceManager == null)
            {
                return;
            }

            _audioDeviceManager.SelectedOutputRouteChanged -= OnSelectedOutputRouteChanged;
            _audioDeviceManager = null;
        }

        private void OnSelectedOutputRouteChanged(AudioOutputRoute previousRoute, AudioOutputRoute currentRoute)
        {
            if (_isUpdatingAudioRouteControls)
            {
                return;
            }

            UpdateAudioRouteControls();
        }

        private void ToggleAudioRouteMenu()
        {
            if (App.IsLivestreamViewer || _isEnded || App.Client?.AudioDeviceManager == null)
            {
                return;
            }

            _audioRouteMenuOpen = !_audioRouteMenuOpen;
            if (_audioRouteMenuOpen)
            {
                _effectsOpen = false;
                _livestreamDrawerOpen = false;
                SetAudioTuningDrawerOpen(false);
                UpdateBlurControls();
                UpdateLivestreamDrawerVisibility();
            }

            UpdateAudioRouteControls();
        }

        private void SelectAudioOutputRoute(AudioOutputRoute route)
        {
            if (App.IsLivestreamViewer || _isEnded)
            {
                return;
            }

            var audioDeviceManager = App.Client?.AudioDeviceManager;
            if (audioDeviceManager == null)
            {
                return;
            }

            _audioRouteMenuOpen = false;
            _isUpdatingAudioRouteControls = true;
            try
            {
                audioDeviceManager.SelectOutputRoute(route);
            }
            catch (InvalidOperationException e)
            {
                Debug.LogWarning($"Audio output route '{route}' is no longer available: {e.Message}");
            }
            finally
            {
                _isUpdatingAudioRouteControls = false;
            }

            UpdateAudioRouteControls();
        }

        // IStreamAudioDeviceManager checks headset disconnects lazily on SelectedOutputRoute / AvailableOutputRoutes
        // and has no accessory attach/detach event, so poll at a low interval only while the menu is open or Headset is active.
        private void UpdateAudioRouteControlsOnFrame()
        {
            if (App.IsLivestreamViewer || _isEnded)
            {
                return;
            }

            if (_audioRouteMenuOpen)
            {
                PlaceFloatingMenu(_audioRouteMenu);
            }

            var shouldPoll = _audioRouteMenuOpen || _selectedOutputRoute == AudioOutputRoute.Headset;
            if (!shouldPoll || Time.unscaledTime < _nextAudioRoutePollTime)
            {
                return;
            }

            UpdateAudioRouteControls();
        }

        private void UpdateAudioRouteControls()
        {
            var audioDeviceManager = App.Client?.AudioDeviceManager;
            var available = !App.IsLivestreamViewer && !_isEnded && audioDeviceManager != null;
            if (!available)
            {
                _audioRouteMenuOpen = false;
                _selectedOutputRoute = AudioOutputRoute.Speaker;
                _audioRouteButton.AddToClassList(HiddenClass);
                _audioRouteButton.EnableInClassList(SelectedClass, false);
                _audioRouteMenu.AddToClassList(HiddenClass);
                return;
            }

            _audioRouteButton.RemoveFromClassList(HiddenClass);
            _isUpdatingAudioRouteControls = true;
            try
            {
                _nextAudioRoutePollTime = Time.unscaledTime + AudioRoutePollIntervalSeconds;

                IReadOnlyList<AudioOutputRoute> availableRoutes = null;
                if (_audioRouteMenuOpen)
                {
                    // Query AvailableOutputRoutes first so any headset disconnect fallback runs before reading SelectedOutputRoute.
                    availableRoutes = audioDeviceManager.AvailableOutputRoutes;
                }

                var selectedRoute = audioDeviceManager.SelectedOutputRoute;
                _selectedOutputRoute = selectedRoute;

                _audioRouteIcon.EnableInClassList("icon--speaker", selectedRoute == AudioOutputRoute.Speaker);
                _audioRouteIcon.EnableInClassList("icon--earpiece", selectedRoute == AudioOutputRoute.Earpiece);
                _audioRouteIcon.EnableInClassList("icon--headset", selectedRoute == AudioOutputRoute.Headset);

                _audioRouteButton.EnableInClassList(SelectedClass, _audioRouteMenuOpen);
                _audioRouteMenu.EnableInClassList(HiddenClass, !_audioRouteMenuOpen);
                if (!_audioRouteMenuOpen)
                {
                    return;
                }

                PlaceFloatingMenu(_audioRouteMenu);

                var hasSpeaker = false;
                var hasEarpiece = false;
                var hasHeadset = false;
                if (availableRoutes != null)
                {
                    for (var i = 0; i < availableRoutes.Count; i++)
                    {
                        switch (availableRoutes[i])
                        {
                            case AudioOutputRoute.Speaker:
                                hasSpeaker = true;
                                break;
                            case AudioOutputRoute.Earpiece:
                                hasEarpiece = true;
                                break;
                            case AudioOutputRoute.Headset:
                                hasHeadset = true;
                                break;
                        }
                    }
                }

                _routeSpeakerButton.SetEnabled(hasSpeaker);
                _routeEarpieceButton.SetEnabled(hasEarpiece);
                _routeHeadsetButton.SetEnabled(hasHeadset);

                _routeSpeakerButton.EnableInClassList(SelectedClass, selectedRoute == AudioOutputRoute.Speaker);
                _routeEarpieceButton.EnableInClassList(SelectedClass, selectedRoute == AudioOutputRoute.Earpiece);
                _routeHeadsetButton.EnableInClassList(SelectedClass, selectedRoute == AudioOutputRoute.Headset);
            }
            finally
            {
                _isUpdatingAudioRouteControls = false;
            }
        }

        /// <summary>
        /// Keeps a floating menu above the bottom bar and above the meeting card. The stage height does not change.
        /// </summary>
        private void PlaceFloatingMenu(VisualElement menu)
        {
            var lift = BottomBarHeight + 8f;
            if (!_meetingLive.ClassListContains(HiddenClass))
            {
                var cardHeight = _meetingLive.layout.height;
                if (float.IsNaN(cardHeight) || cardHeight < 1f)
                {
                    cardHeight = 52f;
                }

                lift += cardHeight + 8f;
            }

            menu.style.bottom = lift;
        }

        private void ToggleMeetingLiveDetails() => SetMeetingLiveExpanded(!_isMeetingLiveExpanded);

        private void SetMeetingLiveExpanded(bool isExpanded)
        {
            _isMeetingLiveExpanded = isExpanded;
            _meetingLiveDetails.EnableInClassList(HiddenClass, !isExpanded);
            _meetingLiveChevron.EnableInClassList("icon--expand-more", !isExpanded);
            _meetingLiveChevron.EnableInClassList("icon--expand-less", isExpanded);
        }

        private static string FormatDuration(TimeSpan duration)
            => duration.TotalHours >= 1
                ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
                : $"{duration.Minutes:00}:{duration.Seconds:00}";

        private void UpdateTimerLabel()
        {
            var liveCall = CurrentLivestreamCall;
            if (App.IsLivestream && liveCall != null && !liveCall.Backstage &&
                liveCall.Session != null &&
                liveCall.Session.LiveStartedAt is DateTimeOffset liveStartedAt &&
                liveStartedAt.Year > 1970)
            {
                var elapsed = DateTimeOffset.UtcNow - liveStartedAt;
                if (elapsed < TimeSpan.Zero)
                {
                    elapsed = TimeSpan.Zero;
                }

                _timerLabel.text = FormatDuration(elapsed);
                return;
            }

            _timerLabel.text = FormatDuration(_callDuration.Elapsed);
        }

        private void UpdateEndedUi()
        {
            _timerContainer.EnableInClassList(HiddenClass, _isEnded);
            _bottomBar.EnableInClassList(HiddenClass, _isEnded);
        }

        private void UpdateRoleControls()
        {
            var isViewer = App.IsLivestreamViewer;
            _flipCameraButton.EnableInClassList(HiddenClass, isViewer || _isEnded || !App.CanSwitchCamera());
            _micButton.EnableInClassList(HiddenClass, isViewer || _isEnded);
            _cameraButton.EnableInClassList(HiddenClass, isViewer || _isEnded);
            _viewerAudioMuteButton.EnableInClassList(HiddenClass, !isViewer || _isEnded);

            if (isViewer && !_isEnded)
            {
                _viewerAudioMuteButton.EnableInClassList(OffClass, _viewerAudioMuted);
            }

            _audioTuningButton.EnableInClassList(HiddenClass, isViewer || _isEnded);
            if (isViewer || _isEnded)
            {
                SetAudioTuningDrawerOpen(false);
            }
        }

        private void ToggleAudioTuningDrawer() => SetAudioTuningDrawerOpen(!_audioTuningDrawerOpen);

        private void SetAudioTuningDrawerOpen(bool isOpen)
        {
            _audioTuningDrawerOpen = isOpen;
            if (isOpen)
            {
                _effectsOpen = false;
                _audioRouteMenuOpen = false;
                _livestreamDrawerOpen = false;
                _meetingLive.AddToClassList(HiddenClass);
                UpdateBlurControls();
                UpdateAudioRouteControls();
                UpdateLivestreamDrawerVisibility();
                _audioTuningDrawer.SyncFromNative();
            }

            _audioTuningDrawer.SetOpen(isOpen);
            _audioTuningButton.EnableInClassList(SelectedClass, isOpen);
        }

        private void SubscribeLivestreamEvents(IStreamCall call)
        {
            UnsubscribeLivestreamEvents();
            if (call == null)
            {
                return;
            }

            _livestreamEventsCall = call;
            call.LiveStarted += OnCallLiveStarted;
            call.Updated += OnCallUpdated;
            call.HLSBroadcastingStarted += OnHlsBroadcastingStarted;
            call.HLSBroadcastingStopped += OnHlsBroadcastingStopped;
            call.HLSBroadcastingFailed += OnHlsBroadcastingFailed;
            call.RecordingStarted += OnRecordingStarted;
            call.RecordingStopped += OnRecordingStopped;
            call.RecordingReady += OnRecordingReady;
            call.RecordingFailed += OnRecordingFailed;
        }

        private void UnsubscribeLivestreamEvents()
        {
            var call = _livestreamEventsCall;
            if (call == null)
            {
                return;
            }

            _livestreamEventsCall = null;
            call.LiveStarted -= OnCallLiveStarted;
            call.Updated -= OnCallUpdated;
            call.HLSBroadcastingStarted -= OnHlsBroadcastingStarted;
            call.HLSBroadcastingStopped -= OnHlsBroadcastingStopped;
            call.HLSBroadcastingFailed -= OnHlsBroadcastingFailed;
            call.RecordingStarted -= OnRecordingStarted;
            call.RecordingStopped -= OnRecordingStopped;
            call.RecordingReady -= OnRecordingReady;
            call.RecordingFailed -= OnRecordingFailed;
        }

        private void OnCallLiveStarted()
        {
            if (_watchedCall != null && _call == null && VideoChatApp.IsCallEnded(_watchedCall))
            {
                ShowEnded(_watchedCall.Id);
                return;
            }

            SetDrawerFeedback("Livestream went live.");
            UpdateLivestreamUi();

            if (_watchedCall != null && _call == null && _autoJoinOnLiveStarted)
            {
                TryJoinWatchedCallAsync();
            }
        }

        private void OnCallUpdated()
        {
            if (_watchedCall != null && _call == null)
            {
                if (VideoChatApp.IsCallEnded(_watchedCall))
                {
                    ShowEnded(_watchedCall.Id);
                    return;
                }

                if (!_watchedCall.Backstage && _autoJoinOnLiveStarted)
                {
                    TryJoinWatchedCallAsync();
                }
            }

            UpdateLivestreamUi();
        }

        private void OnHlsBroadcastingStarted()
        {
            SetDrawerFeedback("HLS broadcasting started.");
            UpdateLivestreamUi();
        }

        private void OnHlsBroadcastingStopped()
        {
            SetDrawerFeedback("HLS broadcasting stopped.");
            UpdateLivestreamUi();
        }

        private void OnHlsBroadcastingFailed()
        {
            SetDrawerFeedback("HLS broadcasting failed.");
            UpdateLivestreamUi();
        }

        private void OnRecordingStarted(CallRecordingEvent recordingEvent)
        {
            SetDrawerFeedback(FormatRecordingFeedback("Recording started", recordingEvent));
            UpdateLivestreamUi();
        }

        private void OnRecordingStopped(CallRecordingEvent recordingEvent)
        {
            SetDrawerFeedback(FormatRecordingFeedback("Recording stopped", recordingEvent));
            UpdateLivestreamUi();
        }

        private void OnRecordingReady(CallRecording recording)
        {
            var name = recording != null && !string.IsNullOrEmpty(recording.Filename)
                ? recording.Filename
                : "ready";
            SetDrawerFeedback("Recording ready: " + name);
            UpdateLivestreamUi();
        }

        private void OnRecordingFailed(CallRecordingEvent recordingEvent)
        {
            SetDrawerFeedback(FormatRecordingFeedback("Recording failed", recordingEvent));
            UpdateLivestreamUi();
        }

        private static string FormatRecordingFeedback(string prefix, CallRecordingEvent recordingEvent)
        {
            var type = recordingEvent?.RecordingType.Value;
            return string.IsNullOrEmpty(type) ? prefix + "." : $"{prefix} ({type}).";
        }

        private void OnWaitingJoinClicked()
        {
            TryJoinWatchedCallAsync();
        }

        private async void TryJoinWatchedCallAsync()
        {
            var watchedCall = _watchedCall;
            if (watchedCall == null || _call != null || _viewerJoinInFlight)
            {
                return;
            }

            if (VideoChatApp.IsCallEnded(watchedCall))
            {
                ShowEnded(watchedCall.Id);
                return;
            }

            _viewerJoinInFlight = true;
            SetWaitingError(null);
            UpdateWaitingOverlay(watchedCall);

            try
            {
                await App.JoinWatchedLivestreamAsync(watchedCall);
            }
            catch (OperationCanceledException)
            {
            }
            catch (StreamApiException e)
            {
                if (_watchedCall == watchedCall && _call == null)
                {
                    if (VideoChatApp.IsCallEnded(watchedCall))
                    {
                        ShowEnded(watchedCall.Id);
                        return;
                    }

                    SetWaitingError(FormatApiException(e));
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (_watchedCall == watchedCall && _call == null)
                {
                    if (VideoChatApp.IsCallEnded(watchedCall))
                    {
                        ShowEnded(watchedCall.Id);
                        return;
                    }

                    SetWaitingError("Could not join livestream: " + e.Message);
                }
            }
            finally
            {
                _viewerJoinInFlight = false;
                if (_watchedCall == watchedCall && _call == null)
                {
                    if (VideoChatApp.IsCallEnded(watchedCall))
                    {
                        ShowEnded(watchedCall.Id);
                    }
                    else
                    {
                        UpdateWaitingOverlay(watchedCall);
                    }
                }
            }
        }

        private void ToggleViewerAudioMute()
        {
            SetViewerAudioMuted(!_viewerAudioMuted);
        }

        private void SetViewerAudioMuted(bool muted)
        {
            if (_viewerAudioMuted == muted)
            {
                _viewerAudioMuteButton.EnableInClassList(OffClass, muted);
                return;
            }

            _viewerAudioMuted = muted;
            _viewerAudioMuteButton.EnableInClassList(OffClass, muted);

            if (muted)
            {
                App.Client?.PauseMobileAudioPlayback();
            }
            else
            {
                App.Client?.ResumeMobileAudioPlayback();
            }

            foreach (var tile in _tiles.Values)
            {
                tile.SetAudioMuted(muted);
            }
        }

        private void ToggleLivestreamDrawer()
        {
            if (!App.IsLivestream || CurrentLivestreamCall == null)
            {
                return;
            }

            SetLivestreamDrawerOpen(!_livestreamDrawerOpen);
        }

        private void SetLivestreamDrawerOpen(bool isOpen)
        {
            _livestreamDrawerOpen = isOpen;
            if (isOpen)
            {
                _effectsOpen = false;
                _audioRouteMenuOpen = false;
                SetAudioTuningDrawerOpen(false);
                _meetingLive.AddToClassList(HiddenClass);
                UpdateBlurControls();
                UpdateAudioRouteControls();
            }

            UpdateLivestreamDrawerVisibility();
            if (isOpen)
            {
                UpdateLivestreamUi();
            }
        }

        private void UpdateLivestreamDrawerVisibility()
        {
            var hasLivestream = App.IsLivestream && CurrentLivestreamCall != null;
            if (!hasLivestream)
            {
                _livestreamDrawerOpen = false;
            }

            _livestreamDrawerButton.EnableInClassList(HiddenClass, !hasLivestream);
            _livestreamDrawerButton.EnableInClassList(SelectedClass, hasLivestream && _livestreamDrawerOpen);
            _livestreamDrawer.EnableInClassList(HiddenClass, !hasLivestream || !_livestreamDrawerOpen);

            if (hasLivestream && _livestreamDrawerOpen)
            {
                PlaceFloatingMenu(_livestreamDrawer);
            }
        }

        private void UpdateLivestreamUi()
        {
            if (_watchedCall != null && _call == null && VideoChatApp.IsCallEnded(_watchedCall))
            {
                ShowEnded(_watchedCall.Id);
                return;
            }

            var call = CurrentLivestreamCall;
            var isLivestream = App.IsLivestream && call != null;

            _livestreamStatusPill.EnableInClassList(HiddenClass, !isLivestream);
            UpdateLivestreamDrawerVisibility();

            if (!isLivestream)
            {
                return;
            }

            var isLive = !call.Backstage;
            var count = call.ParticipantCount != null ? call.ParticipantCount.Total : 0u;
            _livestreamStatusPill.EnableInClassList(LiveClass, isLive);
            _livestreamStatusLabel.text = (isLive ? "LIVE" : "BACKSTAGE") + " · " + count;

            if (_watchedCall != null && _call == null)
            {
                UpdateWaitingOverlay(_watchedCall);
            }

            if (_livestreamDrawerOpen)
            {
                UpdateLivestreamDrawer(call);
            }
        }

        private void UpdateWaitingOverlay(IStreamCall watchedCall)
        {
            var isLive = !watchedCall.Backstage;
            _waitingBadgeLabel.text = isLive ? "LIVE" : "BACKSTAGE";
            _waitingBadgeLabel.EnableInClassList(LiveClass, isLive);
            _waitingCallIdLabel.text = watchedCall.Id;

            if (isLive)
            {
                _waitingTitleLabel.text = "Livestream is live!";
            }
            else if (watchedCall.StartsAt is DateTimeOffset startsAt &&
                startsAt.Year > 1970 && startsAt > DateTimeOffset.UtcNow)
            {
                var remaining = startsAt - DateTimeOffset.UtcNow;
                _waitingTitleLabel.text = "Starts in " + FormatDuration(remaining);
            }
            else
            {
                _waitingTitleLabel.text = "Waiting for host to go live...";
            }

            var count = watchedCall.ParticipantCount != null ? watchedCall.ParticipantCount.Total : 0u;
            _waitingParticipantsLabel.text = "Participants: " + count;
            _waitingJoinAheadLabel.text = "Join ahead: " + watchedCall.JoinAheadTimeSeconds + "s";
            _waitingHlsLabel.text = FormatHlsSummary(watchedCall);

            _waitingJoinButton.SetEnabled(!_viewerJoinInFlight);
            if (_viewerJoinInFlight)
            {
                _waitingJoinButton.text = "Joining...";
            }
            else
            {
                _waitingJoinButton.text = isLive || watchedCall.JoinAheadTimeSeconds > 0
                    ? "Join Stream"
                    : "Try Early Join";
            }
        }

        private void UpdateLivestreamDrawer(IStreamCall call)
        {
            PlaceFloatingMenu(_livestreamDrawer);

            _drawerCallIdLabel.text = call.Id;
            _drawerStateLabel.text = call.Backstage ? "State: Backstage" : "State: Live";

            var total = call.ParticipantCount != null ? call.ParticipantCount.Total : 0u;
            var anonymous = call.ParticipantCount != null ? call.ParticipantCount.Anonymous : 0u;
            _drawerParticipantsLabel.text = anonymous > 0
                ? $"Participants: {total} ({anonymous} anon)"
                : $"Participants: {total}";

            if (call.Session != null &&
                call.Session.LiveStartedAt is DateTimeOffset liveStartedAt &&
                liveStartedAt.Year > 1970)
            {
                _drawerLiveStartedLabel.text = "Live started: " + liveStartedAt.ToLocalTime().ToString("HH:mm:ss");
            }
            else
            {
                _drawerLiveStartedLabel.text = "Live started: -";
            }

            _drawerEgressLabel.text = FormatHlsSummary(call);
            _drawerFlagsLabel.text =
                $"Recording: {(call.Recording ? "On" : "Off")} | Captions: {(call.Captioning ? "On" : "Off")} | Transcribing: {(call.Transcribing ? "On" : "Off")}";

            var hasPlaylistUrl = !string.IsNullOrEmpty(call.Egress?.Hls?.PlaylistUrl);
            _drawerCopyHlsButton.SetEnabled(hasPlaylistUrl);
            _drawerCopyHlsButton.text = hasPlaylistUrl ? "Copy HLS Playlist URL" : "HLS Playlist URL unavailable";

            var canManageHost = _call != null && CanManageBroadcast(_call);
            _drawerHostControls.EnableInClassList(HiddenClass, !canManageHost);
            if (!canManageHost)
            {
                return;
            }

            var isBackstage = _call.Backstage;
            _goLiveOptionsRow.EnableInClassList(HiddenClass, !isBackstage);
            _stopLiveOptionsRow.EnableInClassList(HiddenClass, isBackstage);

            _goLiveButton.text = isBackstage ? "Go Live" : "Stop Live";
            _goLiveButton.EnableInClassList(DangerClass, !isBackstage);
            _goLiveButton.SetEnabled(!_livestreamActionInFlight);

            var hlsActive = IsHlsActive(_call);
            _hlsToggleButton.text = hlsActive ? "Stop HLS" : "Start HLS";
            _hlsToggleButton.SetEnabled(!_livestreamActionInFlight);

            _recordingToggleButton.text = _call.Recording ? "Stop Recording" : "Start Recording";
            _recordingToggleButton.SetEnabled(!_livestreamActionInFlight);
            _listRecordingsButton.SetEnabled(!_livestreamActionInFlight);
        }

        private async void OnGoLiveClicked()
        {
            var call = _call;
            if (_livestreamActionInFlight || call == null)
            {
                return;
            }

            _livestreamActionInFlight = true;
            UpdateLivestreamUi();

            try
            {
                if (call.Backstage)
                {
                    var options = _optStartHlsToggle.value || _optStartRecordingToggle.value
                        ? new GoLiveOptions
                        {
                            StartHls = _optStartHlsToggle.value,
                            StartRecording = _optStartRecordingToggle.value
                        }
                        : null;
                    await call.GoLiveAsync(options);
                    if (_call == call)
                    {
                        SetDrawerFeedback("Went live.");
                    }
                }
                else
                {
                    var options = _optContinueHlsToggle.value || _optContinueRecordingToggle.value
                        ? new StopLiveOptions
                        {
                            ContinueHls = _optContinueHlsToggle.value,
                            ContinueRecording = _optContinueRecordingToggle.value
                        }
                        : null;
                    await call.StopLiveAsync(options);
                    if (_call == call)
                    {
                        SetDrawerFeedback("Returned to backstage.");
                    }
                }
            }
            catch (StreamApiException e)
            {
                if (_call == call)
                {
                    SetDrawerFeedback(FormatApiException(e));
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (_call == call)
                {
                    SetDrawerFeedback("Go/Stop Live failed: " + e.Message);
                }
            }
            finally
            {
                _livestreamActionInFlight = false;
                if (_call == call)
                {
                    UpdateLivestreamUi();
                }
            }
        }

        private async void OnHlsToggleClicked()
        {
            var call = _call;
            if (_livestreamActionInFlight || call == null)
            {
                return;
            }

            _livestreamActionInFlight = true;
            UpdateLivestreamUi();

            try
            {
                if (IsHlsActive(call))
                {
                    await call.StopHLSAsync();
                    if (_call == call)
                    {
                        SetDrawerFeedback("Requested Stop HLS.");
                    }
                }
                else
                {
                    await call.StartHLSAsync();
                    if (_call == call)
                    {
                        SetDrawerFeedback("Requested Start HLS.");
                    }
                }
            }
            catch (StreamApiException e)
            {
                if (_call == call)
                {
                    SetDrawerFeedback(FormatApiException(e));
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (_call == call)
                {
                    SetDrawerFeedback("HLS action failed: " + e.Message);
                }
            }
            finally
            {
                _livestreamActionInFlight = false;
                if (_call == call)
                {
                    UpdateLivestreamUi();
                }
            }
        }

        private async void OnRecordingToggleClicked()
        {
            var call = _call;
            if (_livestreamActionInFlight || call == null)
            {
                return;
            }

            _livestreamActionInFlight = true;
            UpdateLivestreamUi();

            try
            {
                if (call.Recording)
                {
                    await call.StopRecordingAsync();
                    if (_call == call)
                    {
                        SetDrawerFeedback("Requested Stop Recording.");
                    }
                }
                else
                {
                    await call.StartRecordingAsync();
                    if (_call == call)
                    {
                        SetDrawerFeedback("Requested Start Recording.");
                    }
                }
            }
            catch (StreamApiException e)
            {
                if (_call == call)
                {
                    SetDrawerFeedback(FormatApiException(e));
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (_call == call)
                {
                    SetDrawerFeedback("Recording action failed: " + e.Message);
                }
            }
            finally
            {
                _livestreamActionInFlight = false;
                if (_call == call)
                {
                    UpdateLivestreamUi();
                }
            }
        }

        private async void OnListRecordingsClicked()
        {
            var call = _call;
            if (_livestreamActionInFlight || call == null)
            {
                return;
            }

            _livestreamActionInFlight = true;
            UpdateLivestreamUi();

            try
            {
                var recordings = await call.ListRecordingsAsync();
                if (_call != call)
                {
                    return;
                }

                if (recordings == null || recordings.Count == 0)
                {
                    SetRecordingsListText("No recordings found.");
                }
                else
                {
                    var sb = new StringBuilder();
                    sb.Append("Recordings (").Append(recordings.Count).Append("):");
                    for (var i = 0; i < recordings.Count; i++)
                    {
                        var filename = string.IsNullOrEmpty(recordings[i].Filename)
                            ? "(unnamed)"
                            : recordings[i].Filename;
                        sb.Append('\n').Append("- ").Append(filename);
                    }

                    SetRecordingsListText(sb.ToString());
                }
            }
            catch (StreamApiException e)
            {
                if (_call == call)
                {
                    var statusText = e.StatusCode.HasValue ? e.StatusCode.Value.ToString() : "error";
                    SetRecordingsListText("ListRecordings " + statusText + ": " +
                                          (string.IsNullOrEmpty(e.ErrorMessage) ? e.Message : e.ErrorMessage));
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (_call == call)
                {
                    SetRecordingsListText("ListRecordings failed: " + e.Message);
                }
            }
            finally
            {
                _livestreamActionInFlight = false;
                if (_call == call)
                {
                    UpdateLivestreamUi();
                }
            }
        }

        private void OnCopyHlsUrlClicked()
        {
            var playlistUrl = CurrentLivestreamCall?.Egress?.Hls?.PlaylistUrl;
            if (string.IsNullOrEmpty(playlistUrl))
            {
                return;
            }

            GUIUtility.systemCopyBuffer = playlistUrl;
            SetDrawerFeedback("Copied HLS playlist URL.");
        }

        private void SetWaitingNotice(string message)
        {
            var hasMessage = !string.IsNullOrEmpty(message);
            _waitingNoticeLabel.EnableInClassList(HiddenClass, !hasMessage);
            if (hasMessage)
            {
                _waitingNoticeLabel.text = message;
            }
        }

        private void SetWaitingError(string message)
        {
            var hasMessage = !string.IsNullOrEmpty(message);
            _waitingErrorLabel.EnableInClassList(HiddenClass, !hasMessage);
            if (hasMessage)
            {
                _waitingErrorLabel.text = message;
            }
        }

        private void SetDrawerFeedback(string message)
        {
            var hasMessage = !string.IsNullOrEmpty(message);
            _drawerFeedbackLabel.EnableInClassList(HiddenClass, !hasMessage);
            if (hasMessage)
            {
                _drawerFeedbackLabel.text = message;
            }
        }

        private void SetRecordingsListText(string text)
        {
            var hasText = !string.IsNullOrEmpty(text);
            _recordingsListLabel.EnableInClassList(HiddenClass, !hasText);
            if (hasText)
            {
                _recordingsListLabel.text = text;
            }
        }

        private static bool CanManageBroadcast(IStreamCall call)
            => call.HasPermissions(OwnCapability.JoinBackstage) ||
               call.HasPermissions(OwnCapability.StartBroadcastCall);

        private static bool IsHlsActive(IStreamCall call)
            => call.Egress != null &&
               (call.Egress.Broadcasting || !string.IsNullOrEmpty(call.Egress.Hls?.Status));

        private static string FormatHlsSummary(IStreamCall call)
        {
            var egress = call.Egress;
            if (egress == null)
            {
                return "HLS: Off";
            }

            var status = egress.Hls?.Status;
            var hasStatus = !string.IsNullOrEmpty(status);
            if (!egress.Broadcasting && !hasStatus)
            {
                return "HLS: Off";
            }

            var state = egress.Broadcasting ? "Broadcasting" : "Active";
            return hasStatus ? $"HLS: {state} ({status})" : $"HLS: {state}";
        }

        private static string FormatApiException(StreamApiException e)
        {
            var status = e.StatusCode.HasValue ? "HTTP " + e.StatusCode.Value : "API Error";
            var unrecoverable = e.Unrecoverable ? " (Unrecoverable)" : string.Empty;
            var detail = string.IsNullOrEmpty(e.ErrorMessage) ? e.Message : e.ErrorMessage;
            return status + unrecoverable + ": " + detail;
        }

        /// <summary>
        /// Live runtime audio-processing & iOS VPIO tuning drawer for A/B testing without rebuilding.
        /// </summary>
        private sealed class AudioTuningDrawer
        {
            private static readonly string[] AecNames = { "Off", "AEC3", "AECM" };
            private static readonly string[] NsNames = { "Off", "Low", "Mod", "High", "VeryHigh" };
            private static readonly int[] HighCutValues = { 0, 5000, 6000, 7500, 10000 };
            private static readonly string[] HighCutNames = { "Off", "5 kHz", "6 kHz", "7.5 kHz", "10 kHz" };

            private readonly VisualElement _root;
            private readonly Label _feedbackLabel;
            private readonly Label _rmsLine;
            private readonly Label _vadLine;
            private readonly Label _iosLine;
            private readonly VisualElement _vadFill;

            private readonly Toggle _apmToggle;
            private readonly Button _aecButton;
            private readonly Button _nsButton;
            private readonly Toggle _hpfToggle;
            private readonly Toggle _agcToggle;
            private readonly Slider _headroomSlider;
            private readonly Label _headroomLabel;
            private readonly Slider _maxGainSlider;
            private readonly Label _maxGainLabel;
            private readonly Slider _initGainSlider;
            private readonly Label _initGainLabel;
            private readonly Slider _maxNoiseSlider;
            private readonly Label _maxNoiseLabel;
            private readonly Slider _preGainSlider;
            private readonly Label _preGainLabel;
            private readonly Slider _postGainSlider;
            private readonly Label _postGainLabel;

            private readonly Toggle _gateToggle;
            private readonly Toggle _squeakGuardToggle;
            private readonly Slider _gateThrSlider;
            private readonly Label _gateThrLabel;
            private readonly Slider _gateAttenSlider;
            private readonly Label _gateAttenLabel;
            private readonly Slider _gateHoldSlider;
            private readonly Label _gateHoldLabel;
            private readonly Slider _gateReleaseSlider;
            private readonly Label _gateReleaseLabel;
            private readonly Button _highCutButton;

            private readonly Toggle _iosVoiceChatToggle;
            private readonly Toggle _iosVpioBypassToggle;
            private readonly Toggle _iosVpioAgcToggle;
            private readonly Slider _iosInputGainSlider;
            private readonly Label _iosInputGainLabel;
            private readonly Button _iosMicModeButton;

            private readonly Dictionary<string, Button> _presetButtons = new Dictionary<string, Button>();

            private AudioTuningSnapshot _config;
            private string _activePreset = "Proto Clean";
            private bool _isOpen;
            private bool _suppressCallbacks;
            private float _nextTelemetryPollTime;

            public AudioTuningDrawer(VisualElement root, Action onClose)
            {
                _root = root;
                if (_root == null)
                {
                    return;
                }

                var header = new VisualElement();
                header.AddToClassList("audio-tuning__header");
                var title = new Label("Audio Tuning (Live)");
                title.AddToClassList("audio-tuning__title");
                title.AddToClassList("font-semibold");
                header.Add(title);

                var actions = new VisualElement();
                actions.AddToClassList("audio-tuning__header-actions");
                var copyBtn = new Button(CopyCurrentSettingsToClipboard) { text = "Copy" };
                copyBtn.AddToClassList("btn");
                copyBtn.AddToClassList("audio-tuning__chip");
                var closeBtn = new Button(() => onClose?.Invoke()) { text = "X" };
                closeBtn.AddToClassList("btn");
                closeBtn.AddToClassList("audio-tuning__chip");
                actions.Add(copyBtn);
                actions.Add(closeBtn);
                header.Add(actions);
                _root.Add(header);

                _feedbackLabel = new Label(string.Empty);
                _feedbackLabel.AddToClassList("audio-tuning__feedback");
                _feedbackLabel.AddToClassList(HiddenClass);
                _root.Add(_feedbackLabel);

                var telemetryBox = new VisualElement();
                telemetryBox.AddToClassList("audio-tuning__telemetry");
                _rmsLine = new Label("In: -- dBFS | Out: -- dBFS | Gate: 0 dB");
                _rmsLine.AddToClassList("audio-tuning__telemetry-line");
                _vadLine = new Label("VAD Speech: 0.00 | HighBand (>1.2k): 0.00");
                _vadLine.AddToClassList("audio-tuning__telemetry-line");
                _iosLine = new Label("iOS: --");
                _iosLine.AddToClassList("audio-tuning__telemetry-line");
                var meterTrack = new VisualElement();
                meterTrack.AddToClassList("audio-tuning__meter-track");
                _vadFill = new VisualElement();
                _vadFill.AddToClassList("audio-tuning__meter-fill");
                meterTrack.Add(_vadFill);
                telemetryBox.Add(_rmsLine);
                telemetryBox.Add(_vadLine);
                telemetryBox.Add(_iosLine);
                telemetryBox.Add(meterTrack);
                _root.Add(telemetryBox);

                var scroll = new ScrollView();
                scroll.AddToClassList("audio-tuning__scroll");
                _root.Add(scroll);

                // Presets
                var presetTitle = new Label("1-Tap A/B Presets");
                presetTitle.AddToClassList("audio-tuning__section-title");
                presetTitle.AddToClassList("font-semibold");
                scroll.Add(presetTitle);

                var presetRow = new VisualElement();
                presetRow.AddToClassList("audio-tuning__presets");
                AddPresetButton(presetRow, "Proto Clean", CreateProtoCleanPreset);
                AddPresetButton(presetRow, "Old Main", CreateOldMainPreset);
                AddPresetButton(presetRow, "VPIO + Gate", CreateVpioPlusGatePreset);
                AddPresetButton(presetRow, "Max Kill", CreateMaxKillPreset);
                AddPresetButton(presetRow, "WebRTC Only", CreateWebRtcOnlyPreset);
                scroll.Add(presetRow);

                // iOS Hardware & Session
                var iosSection = CreateSection(scroll, "iOS Hardware & Session");
                _iosMicModeButton = new Button(() =>
                {
                    AudioTuningBridge.ShowIosMicModePicker();
                    SetFeedback("Opened iOS Mic Mode picker (try Voice Isolation).");
                }) { text = "Open iOS Mic Mode Picker (Voice Isolation)" };
                _iosMicModeButton.AddToClassList("btn");
                _iosMicModeButton.AddToClassList("livestream-drawer__secondary-btn");
                _iosMicModeButton.SetEnabled(AudioTuningBridge.IsIosDevice);
                iosSection.Add(_iosMicModeButton);

                _iosVoiceChatToggle = CreateToggle(iosSection, "AVAudioSession VoiceChat (vs VideoChat)", v =>
                {
                    _config.IosPreferVoiceChatMode = v;
                    ApplyCustom();
                });
                _iosVpioBypassToggle = CreateToggle(iosSection, "VPIO Bypass (disable HW AEC/NS/AGC)", v =>
                {
                    _config.IosVpioBypass = v;
                    ApplyCustom();
                });
                _iosVpioAgcToggle = CreateToggle(iosSection, "VPIO HW AGC Enabled", v =>
                {
                    _config.IosVpioEnableAgc = v;
                    ApplyCustom();
                });
                (_iosInputGainSlider, _iosInputGainLabel) = CreateSlider(iosSection, "iOS Input Gain", 0f, 1f, v =>
                {
                    AudioTuningBridge.SetIosInputGain(v);
                    _iosInputGainLabel.text = $"iOS Input Gain: {v:F2}";
                });

                // Neural Voice Gate & Squeak Removal
                var gateSection = CreateSection(scroll, "Neural Voice Gate & Squeak Guard (Post-AGC2)");
                _gateToggle = CreateToggle(gateSection, "Neural RNN-VAD Gate Enabled", v =>
                {
                    _config.GateEnabled = v;
                    ApplyCustom();
                });
                _squeakGuardToggle = CreateToggle(gateSection, "Squeak Guard (block >1.2 kHz non-vocal)", v =>
                {
                    _config.SqueakGuardEnabled = v;
                    ApplyCustom();
                });
                (_gateThrSlider, _gateThrLabel) = CreateSlider(gateSection, "Gate Speech Threshold", 0.10f, 0.90f, v =>
                {
                    _config.GateSpeechThreshold = v;
                    ApplyCustom();
                });
                (_gateAttenSlider, _gateAttenLabel) = CreateSlider(gateSection, "Gate Attenuation (dB)", -60f, 0f, v =>
                {
                    _config.GateAttenuationDb = Mathf.Round(v);
                    ApplyCustom();
                });
                (_gateHoldSlider, _gateHoldLabel) = CreateSlider(gateSection, "Gate Hold (ms)", 50f, 600f, v =>
                {
                    _config.GateHoldMs = Mathf.RoundToInt(v / 10f) * 10;
                    ApplyCustom();
                });
                (_gateReleaseSlider, _gateReleaseLabel) = CreateSlider(gateSection, "Gate Release (ms)", 30f, 500f, v =>
                {
                    _config.GateReleaseMs = Mathf.RoundToInt(v / 10f) * 10;
                    ApplyCustom();
                });
                _highCutButton = CreateCycleRow(gateSection, "High-Cut LPF (De-Squeak)", () =>
                {
                    var idx = Array.IndexOf(HighCutValues, _config.HighCutHz);
                    idx = (idx + 1) % HighCutValues.Length;
                    _config.HighCutHz = HighCutValues[idx];
                    ApplyCustom();
                });

                // WebRTC APM & AGC2
                var apmSection = CreateSection(scroll, "WebRTC APM & AGC2 Gain");
                _apmToggle = CreateToggle(apmSection, "APM Master Enabled", v =>
                {
                    _config.ApmEnabled = v;
                    ApplyCustom();
                });
                _aecButton = CreateCycleRow(apmSection, "Software AEC Mode", () =>
                {
                    _config.AecMode = (_config.AecMode + 1) % 3;
                    ApplyCustom();
                });
                _nsButton = CreateCycleRow(apmSection, "WebRTC Noise Suppression", () =>
                {
                    if (!_config.NsEnabled)
                    {
                        _config.NsEnabled = true;
                        _config.NsLevel = 0;
                    }
                    else if (_config.NsLevel < 3)
                    {
                        _config.NsLevel++;
                    }
                    else
                    {
                        _config.NsEnabled = false;
                    }
                    ApplyCustom();
                });
                _hpfToggle = CreateToggle(apmSection, "High-Pass Filter (80 Hz)", v =>
                {
                    _config.HpfEnabled = v;
                    ApplyCustom();
                });
                _agcToggle = CreateToggle(apmSection, "WebRTC AGC2 Adaptive Digital", v =>
                {
                    _config.AgcEnabled = v;
                    ApplyCustom();
                });
                (_headroomSlider, _headroomLabel) = CreateSlider(apmSection, "AGC2 Headroom dB (higher = quieter)", 1f, 18f, v =>
                {
                    _config.AgcHeadroomDb = Mathf.Round(v);
                    ApplyCustom();
                });
                (_maxGainSlider, _maxGainLabel) = CreateSlider(apmSection, "AGC2 Max Gain (dB)", 1f, 50f, v =>
                {
                    _config.AgcMaxGainDb = Mathf.Round(v);
                    if (_config.AgcInitialGainDb > _config.AgcMaxGainDb)
                    {
                        _config.AgcInitialGainDb = _config.AgcMaxGainDb;
                    }
                    ApplyCustom();
                });
                (_initGainSlider, _initGainLabel) = CreateSlider(apmSection, "AGC2 Initial Gain (dB)", 0f, 35f, v =>
                {
                    _config.AgcInitialGainDb = Mathf.Round(v);
                    ApplyCustom();
                });
                (_maxNoiseSlider, _maxNoiseLabel) = CreateSlider(apmSection, "AGC2 Max Output Noise (dBFS)", -75f, -30f, v =>
                {
                    _config.AgcMaxOutputNoiseDbfs = Mathf.Round(v);
                    ApplyCustom();
                });
                (_preGainSlider, _preGainLabel) = CreateSlider(apmSection, "Pre-APM Gain (dB)", -18f, 12f, v =>
                {
                    _config.PreGainDb = Mathf.Round(v);
                    ApplyCustom();
                });
                (_postGainSlider, _postGainLabel) = CreateSlider(apmSection, "Post-Gate Output Gain (dB)", -18f, 12f, v =>
                {
                    _config.PostGainDb = Mathf.Round(v);
                    ApplyCustom();
                });
            }

            public void SetOpen(bool isOpen)
            {
                _isOpen = isOpen;
                _root?.EnableInClassList(HiddenClass, !isOpen);
                if (isOpen)
                {
                    _nextTelemetryPollTime = 0f;
                }
            }

            public void SyncFromNative()
            {
                if (_root == null)
                {
                    return;
                }

                _config = AudioTuningBridge.GetConfig();
                RefreshControls();
                PollTelemetry();
            }

            public void Update()
            {
                if (!_isOpen || _root == null)
                {
                    return;
                }

                if (Time.unscaledTime >= _nextTelemetryPollTime)
                {
                    _nextTelemetryPollTime = Time.unscaledTime + 0.15f;
                    PollTelemetry();
                }
            }

            private void AddPresetButton(VisualElement parent, string name, Func<AudioTuningSnapshot> builder)
            {
                var btn = new Button(() =>
                {
                    _activePreset = name;
                    _config = builder();
                    AudioTuningBridge.ApplyConfig(_config);
                    RefreshControls();
                    SetFeedback($"Applied preset: {name}");
                }) { text = name };
                btn.AddToClassList("btn");
                btn.AddToClassList("audio-tuning__chip");
                _presetButtons[name] = btn;
                parent.Add(btn);
            }

            private void ApplyCustom()
            {
                if (_suppressCallbacks)
                {
                    return;
                }

                _activePreset = "Custom";
                AudioTuningBridge.ApplyConfig(_config);
                RefreshControls();
            }

            private void RefreshControls()
            {
                _suppressCallbacks = true;
                try
                {
                    foreach (var kv in _presetButtons)
                    {
                        kv.Value.EnableInClassList(SelectedClass, kv.Key == _activePreset);
                    }

                    _apmToggle.SetValueWithoutNotify(_config.ApmEnabled);
                    _aecButton.text = AecNames[Mathf.Clamp(_config.AecMode, 0, AecNames.Length - 1)];
                    var nsIdx = _config.NsEnabled ? Mathf.Clamp(_config.NsLevel, 0, 3) + 1 : 0;
                    _nsButton.text = NsNames[nsIdx];
                    _hpfToggle.SetValueWithoutNotify(_config.HpfEnabled);
                    _agcToggle.SetValueWithoutNotify(_config.AgcEnabled);

                    _headroomSlider.SetValueWithoutNotify(_config.AgcHeadroomDb);
                    _headroomLabel.text = $"AGC2 Headroom (higher = quieter): {_config.AgcHeadroomDb:F0} dB";
                    _maxGainSlider.SetValueWithoutNotify(_config.AgcMaxGainDb);
                    _maxGainLabel.text = $"AGC2 Max Gain: {_config.AgcMaxGainDb:F0} dB";
                    _initGainSlider.SetValueWithoutNotify(_config.AgcInitialGainDb);
                    _initGainLabel.text = $"AGC2 Initial Gain: {_config.AgcInitialGainDb:F0} dB";
                    _maxNoiseSlider.SetValueWithoutNotify(_config.AgcMaxOutputNoiseDbfs);
                    _maxNoiseLabel.text = $"AGC2 Max Output Noise: {_config.AgcMaxOutputNoiseDbfs:F0} dBFS";
                    _preGainSlider.SetValueWithoutNotify(_config.PreGainDb);
                    _preGainLabel.text = $"Pre-APM Gain: {_config.PreGainDb:+0;-0;0} dB";
                    _postGainSlider.SetValueWithoutNotify(_config.PostGainDb);
                    _postGainLabel.text = $"Post-Gate Output Gain: {_config.PostGainDb:+0;-0;0} dB";

                    _gateToggle.SetValueWithoutNotify(_config.GateEnabled);
                    _squeakGuardToggle.SetValueWithoutNotify(_config.SqueakGuardEnabled);
                    _gateThrSlider.SetValueWithoutNotify(_config.GateSpeechThreshold);
                    _gateThrLabel.text = $"Gate Speech Threshold: {_config.GateSpeechThreshold:F2}";
                    _gateAttenSlider.SetValueWithoutNotify(_config.GateAttenuationDb);
                    _gateAttenLabel.text = $"Gate Attenuation: {_config.GateAttenuationDb:F0} dB";
                    _gateHoldSlider.SetValueWithoutNotify(_config.GateHoldMs);
                    _gateHoldLabel.text = $"Gate Hold: {_config.GateHoldMs} ms";
                    _gateReleaseSlider.SetValueWithoutNotify(_config.GateReleaseMs);
                    _gateReleaseLabel.text = $"Gate Release: {_config.GateReleaseMs} ms";

                    var hcIdx = Array.IndexOf(HighCutValues, _config.HighCutHz);
                    _highCutButton.text = hcIdx >= 0 ? HighCutNames[hcIdx] : $"{_config.HighCutHz} Hz";

                    _iosVoiceChatToggle.SetValueWithoutNotify(_config.IosPreferVoiceChatMode);
                    _iosVpioBypassToggle.SetValueWithoutNotify(_config.IosVpioBypass);
                    _iosVpioAgcToggle.SetValueWithoutNotify(_config.IosVpioEnableAgc);
                }
                finally
                {
                    _suppressCallbacks = false;
                }
            }

            private void PollTelemetry()
            {
                var t = AudioTuningBridge.GetTelemetry();
                _rmsLine.text = $"In: {t.InputRmsDbfs:F1} dBFS | Out: {t.OutputRmsDbfs:F1} dBFS | Gate: {t.GateGainDb:F1} dB";
                _vadLine.text = $"VAD Speech: {t.SpeechProbability:F2} | HighBand (>1.2k): {t.HighBandRatio:F2}";

                var micModeName = t.IosActiveMicMode switch
                {
                    0 => "Standard",
                    1 => "WideSpectrum",
                    2 => "VoiceIsolation",
                    _ => "N/A"
                };
                var vpioStr = t.IosVpioBypassActual < 0 ? "N/A" : (t.IosVpioBypassActual == 0 ? "ON" : "BYPASS");
                var vpioAgcStr = t.IosVpioAgcActual < 0 ? "N/A" : (t.IosVpioAgcActual != 0 ? "ON" : "OFF");
                var gainStr = t.IosInputGain >= 0f ? $"{t.IosInputGain:F2}" : "N/A";
                _iosLine.text = $"iOS: VPIO={vpioStr} HWAGC={vpioAgcStr} Mic={micModeName} Gain={gainStr}";

                _vadFill.style.width = Length.Percent(Mathf.Clamp01(t.SpeechProbability) * 100f);
                _vadFill.EnableInClassList("is-gated", t.GateGainDb < -3f);

                _iosInputGainSlider.SetEnabled(t.IosInputGainSettable);
                if (t.IosInputGainSettable && t.IosInputGain >= 0f)
                {
                    _suppressCallbacks = true;
                    _iosInputGainSlider.SetValueWithoutNotify(t.IosInputGain);
                    _iosInputGainLabel.text = $"iOS Input Gain: {t.IosInputGain:F2}";
                    _suppressCallbacks = false;
                }
                else
                {
                    _iosInputGainLabel.text = "iOS Input Gain: (not settable on this route)";
                }
            }

            private void CopyCurrentSettingsToClipboard()
            {
                var t = AudioTuningBridge.GetTelemetry();
                var text =
                    $"Preset={_activePreset} APM={_config.ApmEnabled} AEC={AecNames[Mathf.Clamp(_config.AecMode, 0, 2)]} " +
                    $"NS={(_config.NsEnabled ? NsNames[Mathf.Clamp(_config.NsLevel, 0, 3) + 1] : "Off")} HPF={_config.HpfEnabled} " +
                    $"AGC={_config.AgcEnabled}(headroom={_config.AgcHeadroomDb:F0},max={_config.AgcMaxGainDb:F0},init={_config.AgcInitialGainDb:F0},noise={_config.AgcMaxOutputNoiseDbfs:F0}) " +
                    $"Pre={_config.PreGainDb:F0}dB Post={_config.PostGainDb:F0}dB " +
                    $"Gate={_config.GateEnabled}(thr={_config.GateSpeechThreshold:F2},atten={_config.GateAttenuationDb:F0}dB,hold={_config.GateHoldMs}ms,rel={_config.GateReleaseMs}ms,squeak={_config.SqueakGuardEnabled},lpf={_config.HighCutHz}Hz) " +
                    $"iOS(voiceChat={_config.IosPreferVoiceChatMode},vpioBypass={_config.IosVpioBypass}[actual={t.IosVpioBypassActual}],vpioAgc={_config.IosVpioEnableAgc}[actual={t.IosVpioAgcActual}],micMode={t.IosActiveMicMode})";
                GUIUtility.systemCopyBuffer = text;
                SetFeedback("Copied current audio settings to clipboard.");
            }

            private void SetFeedback(string message)
            {
                _feedbackLabel.text = message;
                _feedbackLabel.EnableInClassList(HiddenClass, string.IsNullOrEmpty(message));
            }

            private static VisualElement CreateSection(VisualElement parent, string title)
            {
                var sec = new VisualElement();
                sec.AddToClassList("audio-tuning__section");
                var lbl = new Label(title);
                lbl.AddToClassList("audio-tuning__section-title");
                lbl.AddToClassList("font-semibold");
                sec.Add(lbl);
                parent.Add(sec);
                return sec;
            }

            private static Toggle CreateToggle(VisualElement parent, string label, Action<bool> onChange)
            {
                var toggle = new Toggle(label);
                toggle.AddToClassList("audio-tuning__toggle");
                toggle.RegisterValueChangedCallback(evt => onChange(evt.newValue));
                parent.Add(toggle);
                return toggle;
            }

            private static (Slider, Label) CreateSlider(VisualElement parent, string label, float min, float max, Action<float> onChange)
            {
                var row = new VisualElement();
                row.AddToClassList("audio-tuning__slider-row");
                var lbl = new Label(label);
                lbl.AddToClassList("audio-tuning__slider-label");
                var slider = new Slider(min, max);
                slider.RegisterValueChangedCallback(evt => onChange(evt.newValue));
                row.Add(lbl);
                row.Add(slider);
                parent.Add(row);
                return (slider, lbl);
            }

            private static Button CreateCycleRow(VisualElement parent, string label, Action onClick)
            {
                var row = new VisualElement();
                row.AddToClassList("audio-tuning__cycle-row");
                var lbl = new Label(label);
                lbl.AddToClassList("audio-tuning__cycle-label");
                var btn = new Button(onClick) { text = "--" };
                btn.AddToClassList("btn");
                btn.AddToClassList("audio-tuning__chip");
                row.Add(lbl);
                row.Add(btn);
                parent.Add(row);
                return btn;
            }

            private static AudioTuningSnapshot CreateProtoCleanPreset() => new AudioTuningSnapshot
            {
                ApmEnabled = true,
                AecMode = 1, // AEC3
                NsEnabled = true,
                NsLevel = 2, // High
                HpfEnabled = true,
                AgcEnabled = true,
                AgcHeadroomDb = 9f,
                AgcMaxGainDb = 15f,
                AgcInitialGainDb = 6f,
                AgcMaxOutputNoiseDbfs = -58f,
                AgcFixedDigitalGainDb = 0f,
                PreGainDb = 0f,
                PostGainDb = 0f,
                GateEnabled = true,
                GateSpeechThreshold = 0.45f,
                GateAttenuationDb = -30f,
                GateHoldMs = 250,
                GateReleaseMs = 150,
                SqueakGuardEnabled = true,
                HighCutHz = 7500,
                IosVpioBypass = false,
                IosVpioEnableAgc = true,
                IosPreferVoiceChatMode = false,
            };

            private static AudioTuningSnapshot CreateOldMainPreset() => new AudioTuningSnapshot
            {
                ApmEnabled = true,
                AecMode = 2, // AECM
                NsEnabled = true,
                NsLevel = 3, // VeryHigh
                HpfEnabled = true,
                AgcEnabled = true,
                AgcHeadroomDb = 3f,
                AgcMaxGainDb = 50f,
                AgcInitialGainDb = 30f,
                AgcMaxOutputNoiseDbfs = -40f,
                AgcFixedDigitalGainDb = 0f,
                PreGainDb = 0f,
                PostGainDb = 0f,
                GateEnabled = false,
                GateSpeechThreshold = 0.45f,
                GateAttenuationDb = -30f,
                GateHoldMs = 250,
                GateReleaseMs = 150,
                SqueakGuardEnabled = false,
                HighCutHz = 0,
                IosVpioBypass = false,
                IosVpioEnableAgc = true,
                IosPreferVoiceChatMode = false,
            };

            private static AudioTuningSnapshot CreateVpioPlusGatePreset() => new AudioTuningSnapshot
            {
                ApmEnabled = true,
                AecMode = 0, // VPIO HW AEC only
                NsEnabled = false, // VPIO HW NS only
                NsLevel = 2,
                HpfEnabled = true,
                AgcEnabled = false, // VPIO HW AGC only
                AgcHeadroomDb = 9f,
                AgcMaxGainDb = 15f,
                AgcInitialGainDb = 6f,
                AgcMaxOutputNoiseDbfs = -58f,
                AgcFixedDigitalGainDb = 0f,
                PreGainDb = 0f,
                PostGainDb = -3f,
                GateEnabled = true,
                GateSpeechThreshold = 0.45f,
                GateAttenuationDb = -32f,
                GateHoldMs = 250,
                GateReleaseMs = 150,
                SqueakGuardEnabled = true,
                HighCutHz = 7500,
                IosVpioBypass = false,
                IosVpioEnableAgc = true,
                IosPreferVoiceChatMode = true,
            };

            private static AudioTuningSnapshot CreateMaxKillPreset() => new AudioTuningSnapshot
            {
                ApmEnabled = true,
                AecMode = 1, // AEC3
                NsEnabled = true,
                NsLevel = 3, // VeryHigh
                HpfEnabled = true,
                AgcEnabled = true,
                AgcHeadroomDb = 10f,
                AgcMaxGainDb = 10f,
                AgcInitialGainDb = 3f,
                AgcMaxOutputNoiseDbfs = -62f,
                AgcFixedDigitalGainDb = 0f,
                PreGainDb = 0f,
                PostGainDb = -2f,
                GateEnabled = true,
                GateSpeechThreshold = 0.55f,
                GateAttenuationDb = -42f,
                GateHoldMs = 220,
                GateReleaseMs = 120,
                SqueakGuardEnabled = true,
                HighCutHz = 6000,
                IosVpioBypass = false,
                IosVpioEnableAgc = true,
                IosPreferVoiceChatMode = true,
            };

            private static AudioTuningSnapshot CreateWebRtcOnlyPreset() => new AudioTuningSnapshot
            {
                ApmEnabled = true,
                AecMode = 1, // AEC3
                NsEnabled = true,
                NsLevel = 2, // High
                HpfEnabled = true,
                AgcEnabled = true,
                AgcHeadroomDb = 8f,
                AgcMaxGainDb = 20f,
                AgcInitialGainDb = 10f,
                AgcMaxOutputNoiseDbfs = -55f,
                AgcFixedDigitalGainDb = 0f,
                PreGainDb = 0f,
                PostGainDb = 0f,
                GateEnabled = true,
                GateSpeechThreshold = 0.45f,
                GateAttenuationDb = -30f,
                GateHoldMs = 250,
                GateReleaseMs = 150,
                SqueakGuardEnabled = true,
                HighCutHz = 7500,
                IosVpioBypass = true,
                IosVpioEnableAgc = false,
                IosPreferVoiceChatMode = false,
            };
        }
    }
}
