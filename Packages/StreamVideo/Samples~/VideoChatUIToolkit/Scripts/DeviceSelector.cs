using System.Linq;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Libs.Utils;
using UnityEngine;

namespace StreamVideo.ExampleProject.UIToolkit
{
    /// <summary>
    /// Requests camera and microphone permissions and selects the initial devices.
    /// Devices are selected without changing their enabled state, which is controlled in the lobby.
    /// </summary>
    internal sealed class DeviceSelector
    {
        public DeviceSelector(VideoChatApp app, IStreamVideoClient client, int senderVideoFps)
        {
            _app = app;
            _client = client;
            _senderVideoFps = senderVideoFps;
        }

        public void RequestPermissionsAndSelectDevices()
        {
            RequestPermissionsAndSelectDevicesAsync().LogIfFailed();
        }

        private readonly VideoChatApp _app;
        private readonly IStreamVideoClient _client;
        private readonly int _senderVideoFps;

        private async Task RequestPermissionsAndSelectDevicesAsync()
        {
            var cameraPermission = await _client.VideoDeviceManager.RequestCapturePermissionAsync();
            var microphonePermission = await _client.AudioDeviceManager.RequestCapturePermissionAsync();

            if (cameraPermission == CapturePermissionStatus.Granted)
            {
                SelectCameraAsync().LogIfFailed();
            }
            else
            {
                _client.VideoDeviceManager.SetEnabled(false);
                Debug.LogError("Camera permission was not granted. Video capturing will not work.");
            }

            if (microphonePermission == CapturePermissionStatus.Granted)
            {
                SelectMicrophone();
            }
            else
            {
                _client.AudioDeviceManager.SetEnabled(false);
                Debug.LogError("Microphone permission was not granted. Audio capturing will not work.");
            }

            _app.RefreshCapturePermissions();
        }

        public void EnsureSelectedDevices()
        {
            if (_client.VideoDeviceManager.HasCapturePermission
                && _client.VideoDeviceManager.SelectedDevice == default
                && !_cameraSelectionInFlight)
            {
                SelectCameraAsync().LogIfFailed();
            }

            if (_client.AudioDeviceManager.HasCapturePermission
                && _client.AudioDeviceManager.SelectedDevice == default)
            {
                SelectMicrophone();
            }
        }

        private bool _cameraSelectionInFlight;

        private async Task SelectCameraAsync()
        {
            if (_cameraSelectionInFlight)
            {
                return;
            }

            _cameraSelectionInFlight = true;
            try
            {
                var videoDeviceManager = _client.VideoDeviceManager;
                if (!videoDeviceManager.EnumerateDevices().Any())
                {
                    Debug.LogError("No camera devices found! Video streaming will not work.");
                    return;
                }

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
                foreach (var device in videoDeviceManager.EnumerateDevices())
                {
                    if (!device.IsFrontFacing)
                    {
                        continue;
                    }

                    if (await videoDeviceManager.TestDeviceAsync(device))
                    {
                        videoDeviceManager.SelectDevice(device, _app.SenderVideoResolution, videoDeviceManager.IsEnabled,
                            _senderVideoFps);
                        return;
                    }
                }
#endif

                var workingDevice = await videoDeviceManager.TryFindFirstWorkingDeviceAsync();
                var selected = workingDevice ?? videoDeviceManager.EnumerateDevices().First();
                if (!workingDevice.HasValue)
                {
                    Debug.LogWarning("No working camera found. Falling back to the first device: " + selected);
                }

                videoDeviceManager.SelectDevice(selected, _app.SenderVideoResolution, videoDeviceManager.IsEnabled,
                    _senderVideoFps);
            }
            finally
            {
                _cameraSelectionInFlight = false;
            }
        }

        private void SelectMicrophone()
        {
            var audioDeviceManager = _client.AudioDeviceManager;
            var microphone = audioDeviceManager.EnumerateDevices().FirstOrDefault();
            if (microphone == default)
            {
                Debug.LogError("No microphone devices found! Audio streaming will not work.");
                return;
            }

            audioDeviceManager.SelectDevice(microphone, audioDeviceManager.IsEnabled);
        }
    }
}
