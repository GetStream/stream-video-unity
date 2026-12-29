using System;
using System.Collections.Generic;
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
    /// Manages interactions with audio recording devices (Microphones) and call output routing.
    /// Owned by <see cref="IStreamVideoClient"/> and disposed together with it.
    /// </summary>
    public interface IStreamAudioDeviceManager : IDeviceManager<MicrophoneDeviceInfo>
    {
        /// <summary>
        /// Output routes the app can select right now.
        /// Always contains <see cref="AudioOutputRoute.Speaker"/>.
        /// Phones also include <see cref="AudioOutputRoute.Earpiece"/>.
        /// <see cref="AudioOutputRoute.Headset"/> is included only while a wired, USB, or Bluetooth accessory is attached.
        /// The Editor, Windows, and macOS return Speaker only.
        /// This is a snapshot. Query it again after plugging or unplugging a headset.
        /// Call from the main thread.
        /// </summary>
        IReadOnlyList<AudioOutputRoute> AvailableOutputRoutes { get; }

        /// <summary>
        /// The active or requested output route.
        /// Defaults to <see cref="AudioOutputRoute.Speaker"/> until <see cref="SelectOutputRoute"/> is called,
        /// a headset connects on Android or iOS, or the OS switches the active route.
        /// Until the app selects a route, default Speaker prefers the loudspeaker and still allows a connected headset.
        /// If Headset was selected and the accessory disconnects, this falls back to Speaker.
        /// On Android while <see cref="AndroidAudioUsageMode.Media"/> is active, this stays Speaker.
        /// Disposing the manager resets this to Speaker without raising <see cref="SelectedOutputRouteChanged"/>.
        /// Call from the main thread.
        /// </summary>
        AudioOutputRoute SelectedOutputRoute { get; }

        /// <summary>
        /// Raised when <see cref="SelectedOutputRoute"/> changes, including headset connect auto-switch and OS route
        /// transitions on Android and iOS, and the Headset disconnect fallback to Speaker.
        /// Selecting the already selected route does not raise this event.
        /// Disposing the manager resets <see cref="SelectedOutputRoute"/> to Speaker silently without raising this event.
        /// </summary>
        event SelectedOutputRouteChangeHandler SelectedOutputRouteChanged;

        /// <summary>
        /// Selects the call output route.
        /// <see cref="AudioOutputRoute.Speaker"/> is always valid. After this call, Speaker forces the loudspeaker while a headset is attached (including at call start if already attached).
        /// A newly connected headset mid-call switches to <see cref="AudioOutputRoute.Headset"/> on Android and iOS; calling <see cref="SelectOutputRoute"/> with Speaker again restores the loudspeaker.
        /// Until the app calls this method, default Speaker still allows a connected headset.
        /// <see cref="AudioOutputRoute.Earpiece"/> routes audio to the built-in receiver (including when Bluetooth headsets such as AirPods are connected; wired headphones on iOS may remain controlled by the OS).
        /// Selecting Earpiece on a device that does not expose a receiver throws <see cref="InvalidOperationException"/> and leaves the previous route selected.
        /// <see cref="AudioOutputRoute.Headset"/> prefers the attached accessory.
        /// Selecting Headset when no accessory is attached throws <see cref="InvalidOperationException"/> and leaves the previous route selected.
        /// On the Editor, Windows, macOS, and on Android while <see cref="AndroidAudioUsageMode.Media"/> is active, output route selection is ignored and <see cref="SelectedOutputRoute"/> stays Speaker, so game UI can call this without platform <c>#if</c>s.
        /// Selecting the already selected route is a no-op after that route has been explicitly applied. The first <see cref="AudioOutputRoute.Speaker"/> selection still applies the loudspeaker force.
        /// The choice is kept for the current client lifetime and restored after background return.
        /// Call from the main thread.
        /// Microphone capture still uses <see cref="SelectDevice"/>.
        /// </summary>
        /// <param name="route">Speaker, Earpiece, or Headset.</param>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="route"/> is not a defined value.</exception>
        /// <exception cref="InvalidOperationException">Thrown on Android (while <see cref="AndroidAudioUsageMode.VoiceCommunication"/> is active) and iOS when Headset is requested and no accessory is attached, or when Earpiece is requested and the device has no receiver.</exception>
        void SelectOutputRoute(AudioOutputRoute route);

        /// <summary>
        /// Raised on the main thread when the selected microphone fails to start or times out waiting for audio samples.
        /// When this occurs, recording is stopped and <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> is reverted
        /// to <c>false</c> (raising <see cref="IDeviceManager{TDeviceInfo}.IsEnabledChanged"/> with <c>false</c>) before
        /// this event fires.
        /// Applies to Unity microphone capture (Editor and desktop players); mobile native audio bindings do not
        /// currently raise this event.
        /// </summary>
        event AudioDeviceErrorHandler DeviceError;

        /// <summary>
        /// Selects a microphone device for audio capturing and sets the requested
        /// <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> state.
        /// Microphone capture startup proceeds asynchronously once a call's publisher audio track is active; if startup
        /// fails or times out, <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> reverts to <c>false</c> and
        /// <see cref="DeviceError"/> is raised.
        /// This does not select speaker, earpiece, or headset output. Use <see cref="SelectOutputRoute"/> for playback routing.
        /// </summary>
        /// <param name="device">Device to select</param>
        /// <param name="enable">Requested enabled state. Passing <c>true</c> while <see cref="HasCapturePermission"/> is <c>false</c> does not enable capture and clears <see cref="IDeviceManager{TDeviceInfo}.IsEnabled"/> to <c>false</c> if it was already <c>true</c>.</param>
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