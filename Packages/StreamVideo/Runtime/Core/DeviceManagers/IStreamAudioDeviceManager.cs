using System;
using System.Threading;
using System.Threading.Tasks;

namespace StreamVideo.Core.DeviceManagers
{
    /// <summary>
    /// Reason why starting a microphone device failed.
    /// </summary>
    public enum AudioDeviceErrorKind
    {
        /// <summary>
        /// Unity failed to start recording from the microphone (<c>Microphone.Start</c> returned <c>null</c> or threw).
        /// </summary>
        StartFailed = 0,

        /// <summary>
        /// The microphone did not produce any audio samples within the start timeout.
        /// </summary>
        StartTimedOut = 1
    }

    /// <summary>
    /// Typed error raised when an audio input device fails to start capturing.
    /// </summary>
    public readonly struct AudioDeviceError : IEquatable<AudioDeviceError>
    {
        public AudioDeviceError(MicrophoneDeviceInfo device, AudioDeviceErrorKind kind, string message)
        {
            Device = device;
            Kind = kind;
            Message = message ?? string.Empty;
        }

        /// <summary>
        /// The microphone device that failed.
        /// </summary>
        public MicrophoneDeviceInfo Device { get; }

        /// <summary>
        /// The category of failure.
        /// </summary>
        public AudioDeviceErrorKind Kind { get; }

        /// <summary>
        /// Human-readable description of the failure.
        /// </summary>
        public string Message { get; }

        public bool Equals(AudioDeviceError other)
            => Device.Equals(other.Device)
               && Kind == other.Kind
               && string.Equals(Message, other.Message, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is AudioDeviceError other && Equals(other);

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

        public static bool operator ==(AudioDeviceError left, AudioDeviceError right) => left.Equals(right);

        public static bool operator !=(AudioDeviceError left, AudioDeviceError right) => !left.Equals(right);

        public override string ToString() => $"{Kind} ({Device}): {Message}";
    }

    public delegate void AudioDeviceErrorHandler(AudioDeviceError error);

    /// <summary>
    /// Manages interactions with audio recording devices (Microphones).
    /// Owned by <see cref="IStreamVideoClient"/> and disposed together with it.
    /// </summary>
    public interface IStreamAudioDeviceManager : IDeviceManager<MicrophoneDeviceInfo>
    {
        /// <summary>
        /// Raised when the selected microphone fails to start or times out waiting for audio samples.
        /// When this occurs, recording is stopped and <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> is set to <c>false</c>.
        /// </summary>
        event AudioDeviceErrorHandler DeviceError;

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