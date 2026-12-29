using System;
using System.Linq;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Utils;
using UnityEngine;

namespace StreamVideo.ExampleProject.UI
{
    public class UIManager : MonoBehaviour
    {
        public VideoResolution SenderVideoResolution => new VideoResolution(_senderVideoWidth, _senderVideoHeight);
        public int SenderVideoFps => _senderVideoFps;

        protected void Awake()
        {
            _permissionsManager = new PermissionsManager(this);

            _videoManager.SetSenderVideoSettings(SenderVideoResolution, SenderVideoFps);
            _videoManager.Init();

            _videoManager.CallStarted += OnCallStarted;
            _videoManager.CallEnded += OnCallEnded;
            _videoManager.ClientChanged += OnClientChanged;

            BindClient(_videoManager.Client);

            GetCurrentScreenSet().Init(_videoManager, uiManager: this);

            if (!_permissionsManager.HasPermission(PermissionsManager.PermissionType.Camera))
            {
                _permissionsManager.RequestPermission(PermissionsManager.PermissionType.Camera,
                    onGranted: () => { SelectFirstWorkingCameraOrDefaultAsync().LogIfFailed(); },
                    onDenied: ()
                        => Debug.LogError("Camera permission was not granted. Video capturing will not work."));
            }
            else
            {
                SelectFirstWorkingCameraOrDefaultAsync().LogIfFailed();
            }

            if (!_permissionsManager.HasPermission(PermissionsManager.PermissionType.Microphone))
            {
                _permissionsManager.RequestPermission(PermissionsManager.PermissionType.Microphone,
                    onGranted: SelectFirstMicrophone,
                    onDenied: ()
                        => Debug.LogError("Microphone permission was not granted. Audio capturing will not work."));
            }
            else
            {
                SelectFirstMicrophone();
            }
        }

        protected void Start() => ShowMainScreen();

        protected void OnDestroy()
        {
            if (_videoManager != null)
            {
                _videoManager.CallStarted -= OnCallStarted;
                _videoManager.CallEnded -= OnCallEnded;
                _videoManager.ClientChanged -= OnClientChanged;
            }

            BindClient(null);
        }

        [SerializeField]
        private StreamVideoManager _videoManager;

        [SerializeField]
        private int _senderVideoWidth = 1920;

        [SerializeField]
        private int _senderVideoHeight = 1080;

        [SerializeField]
        private int _senderVideoFps = 30;

        [SerializeField]
        private UIScreensSet _landscapeModeUIScreensSet;

        [SerializeField]
        private UIScreensSet _portraitModeUIScreensSet;

        [SerializeField]
        private bool _forceTestPortraitMode;

        private PermissionsManager _permissionsManager;
        private IStreamVideoClient _subscribedClient;

        private void OnClientChanged(IStreamVideoClient previousClient, IStreamVideoClient currentClient)
            => BindClient(currentClient);

        private void BindClient(IStreamVideoClient client)
        {
            if (ReferenceEquals(_subscribedClient, client))
            {
                return;
            }

            if (_subscribedClient != null)
            {
                _subscribedClient.VideoDeviceManager.SelectedDeviceChanged -= OnCameraDeviceChanged;
                _subscribedClient.AudioDeviceManager.SelectedDeviceChanged -= OnMicrophoneDeviceChanged;
            }

            _subscribedClient = client;

            if (_subscribedClient != null)
            {
                _subscribedClient.VideoDeviceManager.SelectedDeviceChanged += OnCameraDeviceChanged;
                _subscribedClient.AudioDeviceManager.SelectedDeviceChanged += OnMicrophoneDeviceChanged;
            }
        }

        private void OnCallStarted(IStreamCall call) => ShowCallScreen(call);

        private void OnCallEnded() => ShowMainScreen();

        private void ShowMainScreen() => GetCurrentScreenSet().ShowMainScreen();

        private void ShowCallScreen(IStreamCall call) => GetCurrentScreenSet().ShowCallScreen(call);

        private void OnMicrophoneDeviceChanged(MicrophoneDeviceInfo previousDevice, MicrophoneDeviceInfo currentDevice)
        {
            Debug.Log($"Changed selected MICROPHONE from `{previousDevice}` to `{currentDevice}`");
        }

        private void OnCameraDeviceChanged(CameraDeviceInfo previousDevice, CameraDeviceInfo currentDevice)
        {
            Debug.Log($"Changed active CAMERA from `{previousDevice}` to `{currentDevice}`");
        }

        private async Task SelectFirstWorkingCameraOrDefaultAsync()
        {
            if (_videoManager == null || _videoManager.Client == null)
            {
                return;
            }

            if (!_videoManager.Client.VideoDeviceManager.EnumerateDevices().Any())
            {
                Debug.LogError(
                    "No camera devices found! Video streaming will not work. Please ensure that a camera device is plugged in.");
                return;
            }

#if UNITY_ANDROID || UNITY_IOS
            foreach (var device in _videoManager.Client.VideoDeviceManager.EnumerateDevices())
            {
                if (!device.IsFrontFacing)
                {
                    continue;
                }

                var isWorking = await _videoManager.Client.VideoDeviceManager.TestDeviceAsync(device);
                if (_videoManager == null || _videoManager.Client == null)
                {
                    return;
                }

                if (isWorking)
                {
                    _videoManager.Client.VideoDeviceManager.SelectDevice(device, SenderVideoResolution, enable: false, _senderVideoFps);
                    return;
                }
            }
#endif

            var workingDevice = await _videoManager.Client.VideoDeviceManager.TryFindFirstWorkingDeviceAsync();
            if (_videoManager == null || _videoManager.Client == null)
            {
                return;
            }

            if (workingDevice.HasValue)
            {
                _videoManager.Client.VideoDeviceManager.SelectDevice(workingDevice.Value, SenderVideoResolution, enable: false, _senderVideoFps);
                return;
            }

            Debug.LogWarning("No working camera found. Falling back to first device.");

            var firstDevice = _videoManager.Client.VideoDeviceManager.EnumerateDevices().FirstOrDefault();
            if (firstDevice == default)
            {
                Debug.LogError(
                    "No camera devices found! Video streaming will not work. Please ensure that a camera device is plugged in.");
                return;
            }

            _videoManager.Client.VideoDeviceManager.SelectDevice(firstDevice, SenderVideoResolution, enable: false, _senderVideoFps);
        }

        private void SelectFirstMicrophone()
        {
            if (_videoManager == null || _videoManager.Client == null)
            {
                return;
            }

            // Select first microphone by default
            var microphoneDevice = _videoManager.Client.AudioDeviceManager.EnumerateDevices().FirstOrDefault();
            if (microphoneDevice == default)
            {
                Debug.LogError(
                    "No microphone devices found! Audio streaming will not work. Please ensure that a microphone device is plugged in.");
                return;
            }

            _videoManager.Client.AudioDeviceManager.SelectDevice(microphoneDevice, enable: false);
        }

        private UIScreensSet GetCurrentScreenSet()
        {
            var isPortraitMode = IsPortraitMode();

            _portraitModeUIScreensSet.gameObject.SetActive(isPortraitMode);
            _landscapeModeUIScreensSet.gameObject.SetActive(!isPortraitMode);

            return isPortraitMode ? _portraitModeUIScreensSet : _landscapeModeUIScreensSet;
        }

        private bool IsPortraitMode()
        {
#if UNITY_EDITOR
            if (_forceTestPortraitMode)
            {
                return true;
            }
#elif (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            return true;
#endif
            return false;
        }
    }
}