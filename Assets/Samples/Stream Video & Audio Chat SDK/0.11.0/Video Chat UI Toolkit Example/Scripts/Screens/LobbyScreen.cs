using System.Collections.Generic;
using System.Linq;
using StreamVideo.Core;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.ExampleProject.UIToolkit.Views;
using UnityEngine;
using UnityEngine.UIElements;

namespace StreamVideo.ExampleProject.UIToolkit.Screens
{
    /// <summary>
    /// Shown before starting or joining a call. Displays the local camera preview and lets the user toggle the microphone and camera.
    /// Desktop and the Editor also show device lists. A mobile player does not. The device state carries over into the call.
    /// </summary>
    internal sealed class LobbyScreen : ScreenBase
    {
        public LobbyScreen(VideoChatApp app, VisualElement root)
            : base(app, root)
        {
            _header = new AccountHeaderView(root.Q("header"), showCloseButton: true);
            _header.CloseClicked += App.ShowStartCall;

            _lobbyRoot = root.Q("lobby-screen") ?? root;
            _body = root.Q("body");
            _main = root.Q("main");
            _previewArea = root.Q("preview-area");
            _preview = root.Q("preview");
            _side = root.Q("side");
            _portraitIntro = root.Q(className: "lobby__intro--portrait");
            _titlePortrait = root.Q<Label>("title-portrait");
            _titleLandscape = root.Q<Label>("title-landscape");
            _errorLabel = root.Q<Label>("error-label");
            _joinButton = root.Q<Button>("join-button");

            _previewView = new ParticipantTileView(_preview);
            _previewView.SetHighlighted(true);

            _micButton = root.Q<Button>("mic-button");
            _micIcon = root.Q("mic-icon");
            _cameraButton = root.Q<Button>("camera-button");
            _cameraIcon = root.Q("camera-icon");

            _micButton.clicked += App.ToggleMicrophone;
            _cameraButton.clicked += App.ToggleCamera;
            _joinButton.clicked += OnJoinClicked;

            _microphoneDropdown = root.Q<DropdownField>("microphone-dropdown");
            _cameraDropdown = root.Q<DropdownField>("camera-dropdown");

            _microphoneDropdown.RegisterValueChangedCallback(_ => OnMicrophonePicked());
            _cameraDropdown.RegisterValueChangedCallback(_ => OnCameraPicked());

            _livestreamOptions = root.Q("livestream-options");
            _androidAudioMode = root.Q("android-audio-mode");
            _advancedSettings = root.Q("advanced-settings");
            _advancedSettingsToggle = root.Q<Button>("advanced-settings-toggle");
            _advancedSettingsChevron = root.Q("advanced-settings-chevron");
            _advancedSettingsContent = root.Q("advanced-settings-content");
            _highScalePublisherToggle = root.Q<Toggle>("high-scale-publisher-toggle");
            _highScalePublisherToggle.tooltip = HighScalePublisherTooltip;
            _androidAudioModeDropdown = root.Q<DropdownField>("android-audio-mode-dropdown");
            _androidAudioModeDropdown.choices = new List<string> { AudioModeVoiceLabel, AudioModeMediaLabel };

            _advancedSettingsToggle.clicked += ToggleAdvancedSettings;
            _highScalePublisherToggle.RegisterValueChangedCallback(evt => App.HintHighScalePublisher = evt.newValue);
            _androidAudioModeDropdown.RegisterValueChangedCallback(evt =>
            {
                var mode = evt.newValue == AudioModeMediaLabel
                    ? AndroidAudioUsageMode.Media
                    : AndroidAudioUsageMode.VoiceCommunication;
                App.SetAndroidAudioUsageMode(mode);
            });

            SetAdvancedSettingsExpanded(false);

            // UnityEngine.Application stays false in the Editor, including the Device Simulator.
            // Device.Application would hide the lists while simulating a phone.
            root.Q(className: "lobby__devices").EnableInClassList(HiddenClass, Application.isMobilePlatform);
        }

        public void Show(string callId, bool isNewCall, string error)
        {
            _callId = callId;
            _isNewCall = isNewCall;

            var isLivestreamHost = App.IsLivestreamHost;
            var title = isLivestreamHost
                ? "Set up your livestream"
                : isNewCall ? "Set up your call" : "Set up your call\nbefore joining";
            _titlePortrait.text = title;
            _titleLandscape.text = title;
            _joinButton.text = isLivestreamHost
                ? "Start Livestream"
                : isNewCall ? "Start Call" : "Join Call";

            var showAndroidAudioMode = isLivestreamHost && App.IsAndroidAudioModeSupported;
            _lobbyRoot.EnableInClassList(LivestreamClass, isLivestreamHost);
            _livestreamOptions.EnableInClassList(HiddenClass, !isLivestreamHost);
            _androidAudioMode.EnableInClassList(HiddenClass, !showAndroidAudioMode);
            _advancedSettings.EnableInClassList(AdvancedWithDividerClass, showAndroidAudioMode);
            if (string.IsNullOrEmpty(error))
            {
                SetAdvancedSettingsExpanded(false);
            }

            _highScalePublisherToggle.SetValueWithoutNotify(App.HintHighScalePublisher);
            _androidAudioModeDropdown.SetValueWithoutNotify(
                App.SelectedAndroidAudioUsageMode == AndroidAudioUsageMode.Media
                    ? AudioModeMediaLabel
                    : AudioModeVoiceLabel);

            _errorLabel.text = error ?? string.Empty;
            _errorLabel.EnableInClassList(HiddenClass, string.IsNullOrEmpty(error));

            if (!IsVisible)
            {
                App.Client.AudioDeviceManager.SelectedDeviceChanged += OnMicrophoneChanged;
                App.Client.VideoDeviceManager.SelectedDeviceChanged += OnCameraChanged;
            }

            RefreshMicrophones();
            RefreshCameras();

            SetVisible();
        }

        protected override void OnHide()
        {
            App.Client.AudioDeviceManager.SelectedDeviceChanged -= OnMicrophoneChanged;
            App.Client.VideoDeviceManager.SelectedDeviceChanged -= OnCameraChanged;
        }

        protected override void OnUpdate()
        {
            var client = App.Client;
            var userName = App.LocalUserName;
            _header.SetUser(userName, App.ConnectFailed);

            var hasCameraPermission = App.HasCameraCapturePermission;
            var hasMicPermission = App.HasMicrophoneCapturePermission;
            var isCameraEnabled = hasCameraPermission && client.VideoDeviceManager.IsEnabled;
            var isMicEnabled = hasMicPermission && client.AudioDeviceManager.IsEnabled;
            CallControls.UpdateDeviceButton(_cameraButton, _cameraIcon, isCameraEnabled, "icon--videocam",
                "icon--videocam-off", isAvailable: hasCameraPermission);
            CallControls.UpdateDeviceButton(_micButton, _micIcon, isMicEnabled, "icon--mic",
                "icon--mic-off", isAvailable: hasMicPermission);
            _cameraDropdown.SetEnabled(hasCameraPermission && _cameras.Count > 0);
            _microphoneDropdown.SetEnabled(hasMicPermission && _microphones.Count > 0);

            // Same upright preview used in a call. It is 16x16 until the camera delivers a frame.
            var preview = client.VideoDeviceManager.GetLocalPreviewTexture();
            var hasFrame = preview != null && preview.width > 16 && preview.height > 16;
            _previewView.SetName(userName);
            _previewView.SetVideo(hasFrame ? preview : null, 0, isCameraEnabled);
            _previewView.SetAudio(isMicEnabled, isSpeaking: false);

            UpdatePreviewSize();
        }

        // Height to width ratio of the lobby preview tile (370×264)
        private const float PreviewAspect = 264f / 370f;
        private const float MinPreviewHeight = 140;
        private const string AudioModeVoiceLabel = "VoiceCommunication";
        private const string AudioModeMediaLabel = "Media";
        private const string LivestreamClass = "lobby--livestream";
        private const string AdvancedWithDividerClass = "lobby__advanced--with-divider";
        private const string HighScalePublisherTooltip =
            "Informs the backend about the expected large audience.";

        private readonly AccountHeaderView _header;
        private readonly VisualElement _lobbyRoot;
        private readonly VisualElement _body;
        private readonly VisualElement _main;
        private readonly VisualElement _previewArea;
        private readonly VisualElement _preview;
        private readonly VisualElement _side;
        private readonly VisualElement _portraitIntro;
        private readonly Label _titlePortrait;
        private readonly Label _titleLandscape;
        private readonly Label _errorLabel;
        private readonly Button _joinButton;
        private readonly Button _micButton;
        private readonly VisualElement _micIcon;
        private readonly Button _cameraButton;
        private readonly VisualElement _cameraIcon;
        private readonly ParticipantTileView _previewView;
        private readonly DropdownField _microphoneDropdown;
        private readonly DropdownField _cameraDropdown;
        private readonly VisualElement _livestreamOptions;
        private readonly VisualElement _androidAudioMode;
        private readonly VisualElement _advancedSettings;
        private readonly Button _advancedSettingsToggle;
        private readonly VisualElement _advancedSettingsChevron;
        private readonly VisualElement _advancedSettingsContent;
        private readonly Toggle _highScalePublisherToggle;
        private readonly DropdownField _androidAudioModeDropdown;
        private readonly List<MicrophoneDeviceInfo> _microphones = new List<MicrophoneDeviceInfo>();
        private readonly List<CameraDeviceInfo> _cameras = new List<CameraDeviceInfo>();

        private string _callId;
        private bool _isNewCall;
        private bool _isAdvancedSettingsExpanded;
        private Vector2 _lastPreviewSize;

        private void ToggleAdvancedSettings() => SetAdvancedSettingsExpanded(!_isAdvancedSettingsExpanded);

        private void SetAdvancedSettingsExpanded(bool isExpanded)
        {
            _isAdvancedSettingsExpanded = isExpanded;
            _advancedSettingsContent.EnableInClassList(HiddenClass, !isExpanded);
            _advancedSettingsChevron.EnableInClassList("icon--expand-more", !isExpanded);
            _advancedSettingsChevron.EnableInClassList("icon--expand-less", isExpanded);
        }

        private void OnJoinClicked()
        {
            App.JoinCallAsync(_callId, create: _isNewCall);
        }

        private void OnMicrophoneChanged(MicrophoneDeviceInfo previousDevice, MicrophoneDeviceInfo currentDevice)
            => RefreshMicrophones();

        private void OnCameraChanged(CameraDeviceInfo previousDevice, CameraDeviceInfo currentDevice)
            => RefreshCameras();

        private void OnMicrophonePicked()
        {
            var index = _microphoneDropdown.index;
            if (index < 0 || index >= _microphones.Count)
            {
                return;
            }

            var audioDeviceManager = App.Client.AudioDeviceManager;
            audioDeviceManager.SelectDevice(_microphones[index], audioDeviceManager.IsEnabled);
        }

        private void OnCameraPicked()
        {
            var index = _cameraDropdown.index;
            if (index < 0 || index >= _cameras.Count)
            {
                return;
            }

            App.SelectCamera(_cameras[index]);
        }

        private void RefreshMicrophones()
        {
            var audioDeviceManager = App.Client.AudioDeviceManager;
            _microphones.Clear();
            _microphones.AddRange(audioDeviceManager.EnumerateDevices());
            SetDropdownChoices(_microphoneDropdown, _microphones.Select(d => d.Name),
                _microphones.IndexOf(audioDeviceManager.SelectedDevice));
        }

        private void RefreshCameras()
        {
            var videoDeviceManager = App.Client.VideoDeviceManager;
            _cameras.Clear();
            _cameras.AddRange(videoDeviceManager.EnumerateDevices());
            SetDropdownChoices(_cameraDropdown, _cameras.Select(d => d.Name),
                _cameras.IndexOf(videoDeviceManager.SelectedDevice));
        }

        /// <summary>
        /// Duplicate device names get a numeric suffix because the dropdown resolves the selected index by value
        /// </summary>
        private static void SetDropdownChoices(DropdownField dropdown, IEnumerable<string> names, int selectedIndex)
        {
            var choices = new List<string>();
            foreach (var name in names)
            {
                var choice = name;
                for (var i = 2; choices.Contains(choice); i++)
                {
                    choice = name + " (" + i + ")";
                }

                choices.Add(choice);
            }

            dropdown.choices = choices;
            dropdown.SetValueWithoutNotify(selectedIndex >= 0 ? choices[selectedIndex] : string.Empty);
            dropdown.SetEnabled(choices.Count > 0);
        }

        /// <summary>
        /// Keep the preview aspect ratio. In portrait it spans the content width, in landscape it fits the space left of the controls.
        /// </summary>
        private void UpdatePreviewSize()
        {
            if (Root.panel == null)
            {
                return;
            }

            Vector2 size;
            var isLandscape = _main.resolvedStyle.flexDirection == FlexDirection.Row;
            if (isLandscape)
            {
                var bounds = _previewArea.contentRect.size;
                if (!(bounds.x > 0) || !(bounds.y > 0))
                {
                    return;
                }

                size = bounds.x * PreviewAspect <= bounds.y
                    ? new Vector2(bounds.x, bounds.x * PreviewAspect)
                    : new Vector2(bounds.y / PreviewAspect, bounds.y);
            }
            else
            {
                var width = _main.contentRect.width;
                if (!(width > 0))
                {
                    return;
                }

                var introHeight = _portraitIntro.layout.height + _portraitIntro.resolvedStyle.marginBottom;
                var available = _body.contentRect.height - introHeight - _side.layout.height;
                var height = Mathf.Max(MinPreviewHeight, Mathf.Min(width * PreviewAspect, available));
                size = new Vector2(width, height);
            }

            if ((size - _lastPreviewSize).sqrMagnitude < 0.25f)
            {
                return;
            }

            _lastPreviewSize = size;
            _preview.style.width = size.x;
            _preview.style.height = size.y;
        }
    }
}
