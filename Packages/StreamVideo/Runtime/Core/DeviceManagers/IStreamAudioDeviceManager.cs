using System;
using System.Threading;
using System.Threading.Tasks;

namespace StreamVideo.Core.DeviceManagers
{
    /// <summary>
    /// Manages interactions with audio recording devices (Microphones).
    /// </summary>
    public interface IStreamAudioDeviceManager : IDeviceManager<MicrophoneDeviceInfo>, IDisposable
    {
        /// <summary>
        /// Select a microphone device for audio capturing.
        /// </summary>
        /// <param name="device">Device to select</param>
        /// <param name="enable">Enable this device (Start Capturing Audio)</param>
        void SelectDevice(MicrophoneDeviceInfo device, bool enable);

        /// <summary>
        /// Whether microphone capture is already allowed.
        /// The Editor and desktop players return true and do not show a dialog, including when the Editor's
        /// active build target is Android or iOS. A denied or unsupported player returns false.
        /// Reading this does not show a dialog. Call from the main thread.
        /// </summary>
        bool HasCapturePermission { get; }

        /// <summary>
        /// Requests microphone permission.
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