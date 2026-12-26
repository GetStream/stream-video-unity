using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using StreamVideo.Core;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.ExampleProject.UIToolkit.Views;
using UnityEngine;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;
using RawImage = UnityEngine.UI.RawImage;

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
            _timerLabel = root.Q<Label>("timer-label");
            _joiningLabel = root.Q<Label>("joining-label");
            _stage = root.Q("stage");
            _tilesContainer = root.Q("tiles");
            _flipCameraButton = root.Q<Button>("flip-camera-button");

            _micButton = root.Q<Button>("mic-button");
            _micIcon = root.Q("mic-icon");
            _cameraButton = root.Q<Button>("camera-button");
            _cameraIcon = root.Q("camera-icon");
            _shareButton = root.Q<Button>("share-button");

            _meetingLive = root.Q("meeting-live");
            _meetingLiveDetails = root.Q("meeting-live-details");
            _meetingLiveChevron = root.Q("meeting-live-chevron");
            _callIdLabel = root.Q<Label>("call-id-label");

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
            _joiningLabel.RemoveFromClassList(HiddenClass);
            _meetingLive.AddToClassList(HiddenClass);
            SetMeetingLiveExpanded(false);
            _flipCameraButton.EnableInClassList(HiddenClass, !App.CanSwitchCamera());
            _lastFlipCameraPermission = App.HasCameraCapturePermission;

            _callDuration.Restart();
            SubscribeAudioOutputRoute();
            UpdateAudioRouteControls();
            SetVisible();
        }

        public void Bind(IStreamCall call)
        {
            Unbind();

            App.RefreshCapturePermissions();
            _call = call;
            _callIdLabel.text = call.Id;
            _joiningLabel.AddToClassList(HiddenClass);

            foreach (var participant in call.Participants)
            {
                AddParticipant(participant);
            }

            _call.ParticipantJoined += OnParticipantJoined;
            _call.ParticipantLeft += OnParticipantLeft;
            _call.SortedParticipantsUpdated += OnSortedParticipantsUpdated;
            SubscribeAudioOutputRoute();
            UpdateBlurControls();
            UpdateAudioRouteControls();
        }

        protected override void OnHide()
        {
            Unbind();
            _callDuration.Stop();
        }

        protected override void OnUpdate()
        {
            _timerLabel.text = FormatDuration(_callDuration.Elapsed);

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
                _flipCameraButton.EnableInClassList(HiddenClass, !App.CanSwitchCamera());
            }

            if (_call == null)
            {
                HideScreenShareUi();
                UpdateBlurControls();
                UpdateAudioRouteControlsOnFrame();
                return;
            }

            UpdateScreenShareControls();
            UpdateRemoteScreenShare();

            var isAlone = _tiles.Count <= 1;
            _meetingLive.EnableInClassList(HiddenClass, !isAlone || _isPresenting);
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
        private const string PresentingClass = "call--presenting";
        private const string ScreenShareLabelBelowBannerClass = "screen-share-panel__label--below-banner";

        private readonly Label _timerLabel;
        private readonly Label _joiningLabel;
        private readonly VisualElement _stage;
        private readonly VisualElement _callRoot;
        private readonly VisualElement _tilesContainer;
        private readonly Button _flipCameraButton;
        private readonly Button _micButton;
        private readonly VisualElement _micIcon;
        private readonly Button _cameraButton;
        private readonly VisualElement _cameraIcon;
        private readonly Button _shareButton;
        private readonly VisualElement _meetingLive;
        private readonly VisualElement _meetingLiveDetails;
        private readonly VisualElement _meetingLiveChevron;
        private readonly Label _callIdLabel;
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
        private IStreamAudioDeviceManager _audioDeviceManager;
        private AudioOutputRoute _selectedOutputRoute = AudioOutputRoute.Speaker;
        private float _nextAudioRoutePollTime;
        private bool _isUpdatingAudioRouteControls;
        private bool _isLayoutDirty;
        private bool _isMeetingLiveExpanded;
        private bool _effectsOpen;
        private bool _audioRouteMenuOpen;
        private bool _isPresenting;
        private bool _shareActionInFlight;
        private bool? _lastFlipCameraPermission;
        private Vector2 _lastStageSize;
        private Vector2 _lastCallStageSize;

        private GameObject _screenShareTargetHost;
        private RawImage _screenShareTarget;
        private StreamScreenShareTrack _boundScreenShareTrack;

        private void Unbind()
        {
            if (_call != null)
            {
                _call.ParticipantJoined -= OnParticipantJoined;
                _call.ParticipantLeft -= OnParticipantLeft;
                _call.SortedParticipantsUpdated -= OnSortedParticipantsUpdated;
                _call = null;
            }

            UnsubscribeAudioOutputRoute();

            foreach (var tile in _tiles.Values)
            {
                tile.Dispose();
            }

            _tiles.Clear();
            _effectsOpen = false;
            _audioRouteMenuOpen = false;
            ClearScreenShareBinding();
            HideScreenShareUi();
            UpdateBlurControls();
            UpdateAudioRouteControls();
        }

        private void OnParticipantJoined(IStreamVideoCallParticipant participant) => AddParticipant(participant);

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
            if (_tiles.ContainsKey(participant.SessionId))
            {
                return;
            }

            var root = App.ParticipantTileAsset.Instantiate();
            root.AddToClassList("call__tile");
            _tilesContainer.Add(root);

            _tiles.Add(participant.SessionId, new CallParticipantTile(participant, root, App));
            _isLayoutDirty = true;
        }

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
                _screenShareSurface.SetSource(null, 0);
                return;
            }

            SetPresenting(true);
            _screenShareLabel.text = GetDisplayName(sharer) + " presenting";

            var track = sharer.ScreenShareTrack;
            if (!ReferenceEquals(track, _boundScreenShareTrack))
            {
                // Destroy the previous RawImage so the old track stops writing into the shared surface.
                ClearScreenShareBinding();
                _boundScreenShareTrack = track;
                if (track != null)
                {
                    track.SetRenderTarget(GetOrCreateScreenShareTarget());
                }
            }

            var texture = track != null && _screenShareTarget != null ? _screenShareTarget.texture : null;
            _screenShareSurface.SetSource(texture, 0);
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
            _screenShareSurface.SetSource(null, 0);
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

        /// <summary>
        /// <see cref="StreamScreenShareTrack"/> writes the received texture into a uGUI <see cref="RawImage"/>.
        /// UI Toolkit has no RawImage, so we keep an inactive one as a texture holder and read the texture from it every frame.
        /// </summary>
        private RawImage GetOrCreateScreenShareTarget()
        {
            if (_screenShareTarget != null)
            {
                return _screenShareTarget;
            }

            _screenShareTargetHost = new GameObject("ScreenShare", typeof(RectTransform));
            _screenShareTargetHost.SetActive(false);
            _screenShareTargetHost.transform.SetParent(App.transform, worldPositionStays: false);
            _screenShareTarget = _screenShareTargetHost.AddComponent<RawImage>();
            return _screenShareTarget;
        }

        private void ClearScreenShareBinding()
        {
            _boundScreenShareTrack = null;
            if (_screenShareTargetHost != null)
            {
                Object.Destroy(_screenShareTargetHost);
                _screenShareTargetHost = null;
                _screenShareTarget = null;
            }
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
                UpdateAudioRouteControls();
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
            var available = _call != null && _call.IsBackgroundFilterSupported;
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
            if (App.Client?.AudioDeviceManager == null)
            {
                return;
            }

            _audioRouteMenuOpen = !_audioRouteMenuOpen;
            if (_audioRouteMenuOpen)
            {
                _effectsOpen = false;
                UpdateBlurControls();
            }

            UpdateAudioRouteControls();
        }

        private void SelectAudioOutputRoute(AudioOutputRoute route)
        {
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
            if (audioDeviceManager == null)
            {
                _audioRouteMenuOpen = false;
                _selectedOutputRoute = AudioOutputRoute.Speaker;
                _audioRouteButton.EnableInClassList(SelectedClass, false);
                _audioRouteMenu.AddToClassList(HiddenClass);
                return;
            }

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
    }
}
