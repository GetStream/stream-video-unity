using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.DeviceManagers;
using UnityEngine;
using UnityEngine.UI;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class CapturePermissionSamples
    {
        public async Task<bool> EnsureCapturePermissionsAsync(
            IStreamVideoClient client,
            CancellationToken cancellationToken = default)
        {
            var micStatus = client.AudioDeviceManager.HasCapturePermission
                ? CapturePermissionStatus.Granted
                : await client.AudioDeviceManager.RequestCapturePermissionAsync(cancellationToken);

            var camStatus = client.VideoDeviceManager.HasCapturePermission
                ? CapturePermissionStatus.Granted
                : await client.VideoDeviceManager.RequestCapturePermissionAsync(cancellationToken);

            if (micStatus != CapturePermissionStatus.Granted || camStatus != CapturePermissionStatus.Granted)
            {
                Debug.LogWarning($"Capture permissions not granted (mic: {micStatus}, camera: {camStatus}).");
                return false;
            }

            return true;
        }

        public void AssignLocalPreview()
        {
            _localPreviewRawImage.texture = _client.VideoDeviceManager.GetLocalPreviewTexture();
        }

        private IStreamVideoClient _client;
        private RawImage _localPreviewRawImage;
    }
}
