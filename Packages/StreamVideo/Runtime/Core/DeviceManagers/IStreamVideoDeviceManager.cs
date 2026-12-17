using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace StreamVideo.Core.DeviceManagers
{
    //StreamTodo: revise setting 3D Scene Camera as a video source
    /// <summary>
    /// Manages interactions with video recording devices - Cameras.
    /// Owned by <see cref="IStreamVideoClient"/> and disposed together with it.
    /// </summary>
    public interface IStreamVideoDeviceManager : IDeviceManager<CameraDeviceInfo>
    {
        //StreamTodo: probably move all members from IDeviceManager here so we can have all comments specifically about video or audio
        
        /// <summary>
        /// Select a camera device for video capturing.
        /// </summary>
        /// <param name="device">Camera device</param>
        /// <param name="enable">Enable this device (Start Capturing Video)</param>
        /// <param name="requestedFPS">Requested frame rate for the captured video. If the requested FPS is not supported by the camera, the closets available value will be selected</param>
        void SelectDevice(CameraDeviceInfo device, bool enable, int requestedFPS = 30);

        /// <summary>
        /// Select a camera device for video capturing.
        /// </summary>
        /// <param name="device">Camera device</param>
        /// <param name="requestedResolution">Requested video resolution for the captured video. If the requested resolution is not supported by the camera, the closest available one will be selected.</param>
        /// <param name="enable">Enable this device (Start Capturing Video)</param>
        /// <param name="requestedFPS">Requested frame rate for the captured video. If the requested FPS is not supported by the camera, the closets available value will be selected</param>
        void SelectDevice(CameraDeviceInfo device, VideoResolution requestedResolution, bool enable, int requestedFPS = 30);

        /// <summary>
        /// Get the instance of <see cref="WebCamTexture"/> for the selected device. This is useful if you want to 
        ///
        /// This can change whenever a selected device is changed. Subscribe to <see cref="DeviceManagerBase{TDeviceInfo}.SelectedDeviceChanged"/> to get notified when the selected device changes.
        /// On Android and iOS it can also change without that event when the camera has to be recreated after returning from background.
        /// <see cref="GetLocalPreviewTexture"/> keeps the same instance in both cases.
        /// </summary>
        WebCamTexture GetSelectedDeviceWebCamTexture();

        /// <summary>
        /// Texture showing the local camera upright, before, during, and after calls. During a call it shows exactly
        /// what other participants receive, including the background filter.
        /// Assign it once (e.g. to a RawImage); the same instance is returned for the lifetime of the client, so no
        /// rebinding is needed for camera switches, filter changes, joining, or leaving calls.
        /// It is black until the camera delivers frames and is resized in place when the video size or orientation
        /// changes. A UI Toolkit <see cref="UnityEngine.UIElements.Image"/> does not regenerate its crop when that
        /// same texture instance changes size; call <see cref="UnityEngine.UIElements.VisualElement.MarkDirtyRepaint"/>
        /// when the width or height changes. Do not apply the camera's videoRotationAngle. Call from the main thread.
        /// </summary>
        Texture GetLocalPreviewTexture();

        /// <summary>
        /// Whether camera capture is already allowed.
        /// The Editor and desktop players return true and do not show a dialog, including when the Editor's
        /// active build target is Android or iOS. A denied or unsupported player returns false.
        /// Reading this does not show a dialog. Call from the main thread.
        /// </summary>
        bool HasCapturePermission { get; }

        /// <summary>
        /// Requests camera permission.
        /// The Editor and desktop players return <see cref="CapturePermissionStatus.Granted"/> and do not show a dialog,
        /// including when the Editor's active build target is Android or iOS.
        /// Android and iOS show the system dialog only when permission is not already granted.
        /// Denial is <see cref="CapturePermissionStatus.Denied"/>, not an exception.
        /// Players without a permission API return <see cref="CapturePermissionStatus.Unsupported"/>.
        /// A cancelled <paramref name="cancellationToken"/> throws <see cref="OperationCanceledException"/> before a dialog is shown.
        /// A dialog that is already on screen is allowed to finish while the client runner is alive.
        /// Disposing the client, or destroying that runner, cancels an iOS request that is still waiting. The cancellation is not <see cref="CapturePermissionStatus.Denied"/>.
        /// Call from the main thread. Any other thread throws <see cref="InvalidOperationException"/>.
        /// Creating the client and selecting a device do not call this method.
        /// </summary>
        /// <param name="cancellationToken">Cancels the request before a dialog is shown.</param>
        Task<CapturePermissionStatus> RequestCapturePermissionAsync(CancellationToken cancellationToken = default);
    }
}