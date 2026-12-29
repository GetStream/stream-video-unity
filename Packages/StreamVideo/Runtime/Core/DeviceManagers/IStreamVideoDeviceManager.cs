using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace StreamVideo.Core.DeviceManagers
{
    /// <summary>
    /// Reason why starting a camera device failed.
    /// </summary>
    public enum VideoDeviceErrorKind
    {
        /// <summary>
        /// Unity failed to start capturing from the camera (creating the capture session or starting playback failed
        /// or threw, or the camera stopped before delivering a frame).
        /// </summary>
        StartFailed = 0,

        /// <summary>
        /// The camera did not deliver any video frames within the start timeout.
        /// </summary>
        StartTimedOut = 1
    }

    /// <summary>
    /// Typed error raised when a video input device fails to start capturing.
    /// </summary>
    public readonly struct VideoDeviceError : IEquatable<VideoDeviceError>
    {
        public VideoDeviceError(CameraDeviceInfo device, VideoDeviceErrorKind kind, string message)
        {
            Device = device;
            Kind = kind;
            Message = message ?? string.Empty;
        }

        /// <summary>
        /// The camera device that failed.
        /// </summary>
        public CameraDeviceInfo Device { get; }

        /// <summary>
        /// The category of failure.
        /// </summary>
        public VideoDeviceErrorKind Kind { get; }

        /// <summary>
        /// Human-readable description of the failure.
        /// </summary>
        public string Message { get; }

        public bool Equals(VideoDeviceError other)
            => Device.Equals(other.Device)
               && Kind == other.Kind
               && string.Equals(Message, other.Message, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is VideoDeviceError other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hashCode = Device.GetHashCode();
                hashCode = (hashCode * 397) ^ (int)Kind;
                hashCode = (hashCode * 397) ^ (Message?.GetHashCode() ?? 0);
                return hashCode;
            }
        }

        public static bool operator ==(VideoDeviceError left, VideoDeviceError right) => left.Equals(right);

        public static bool operator !=(VideoDeviceError left, VideoDeviceError right) => !left.Equals(right);

        public override string ToString() => $"{Kind} ({Device}): {Message}";
    }

    public delegate void VideoDeviceErrorHandler(VideoDeviceError error);

    //StreamTodo: revise setting 3D Scene Camera as a video source
    /// <summary>
    /// Manages interactions with video recording devices - Cameras.
    /// Owned by <see cref="IStreamVideoClient"/> and disposed together with it.
    /// </summary>
    public interface IStreamVideoDeviceManager : IDeviceManager<CameraDeviceInfo>
    {
        //StreamTodo: probably move all members from IDeviceManager here so we can have all comments specifically about video or audio

        /// <summary>
        /// Raised on the main thread when the selected camera fails to start or times out waiting for its first video
        /// frame. When this occurs, capture is stopped and <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> is
        /// reverted to <c>false</c> (raising <see cref="IDeviceManager{TDeviceInfo}.IsEnabledChanged"/> with
        /// <c>false</c>) before this event fires.
        /// </summary>
        event VideoDeviceErrorHandler DeviceError;
        
        /// <summary>
        /// Selects a camera device for video capturing and sets the requested <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> state.
        /// Camera capture startup and call publishing proceed asynchronously; if startup fails or times out,
        /// <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> reverts to <c>false</c> and <see cref="DeviceError"/> is raised.
        /// </summary>
        /// <param name="device">Camera device</param>
        /// <param name="enable">Requested enabled state. Passing <c>true</c> while <see cref="HasCapturePermission"/> is <c>false</c> does not enable capture and clears <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> to <c>false</c> if it was already <c>true</c>.</param>
        /// <param name="requestedFPS">Requested frame rate for the captured video. If the requested FPS is not supported by the camera, the closest available value will be selected.</param>
        void SelectDevice(CameraDeviceInfo device, bool enable, int requestedFPS = 30);

        /// <summary>
        /// Selects a camera device for video capturing and sets the requested <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> state.
        /// Camera capture startup and call publishing proceed asynchronously; if startup fails or times out,
        /// <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> reverts to <c>false</c> and <see cref="DeviceError"/> is raised.
        /// </summary>
        /// <param name="device">Camera device</param>
        /// <param name="requestedResolution">Requested video resolution for the captured video. If the requested resolution is not supported by the camera, the closest available one will be selected.</param>
        /// <param name="enable">Requested enabled state. Passing <c>true</c> while <see cref="HasCapturePermission"/> is <c>false</c> does not enable capture and clears <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> to <c>false</c> if it was already <c>true</c>.</param>
        /// <param name="requestedFPS">Requested frame rate for the captured video. If the requested FPS is not supported by the camera, the closest available value will be selected.</param>
        void SelectDevice(CameraDeviceInfo device, VideoResolution requestedResolution, bool enable, int requestedFPS = 30);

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