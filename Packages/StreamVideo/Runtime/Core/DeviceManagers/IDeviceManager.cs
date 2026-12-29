using System.Collections.Generic;
using System.Threading.Tasks;

namespace StreamVideo.Core.DeviceManagers
{
    /// <summary>
    /// Manages capture device selection and the requested enabled state for a media input type (camera or microphone).
    /// </summary>
    /// <remarks>
    /// Device state has three distinct stages:
    /// <list type="bullet">
    /// <item><description>
    /// <b>Requested</b> (<see cref="IsEnabled"/>, <see cref="IsEnabledChanged"/>, <see cref="Enable"/>,
    /// <see cref="Disable"/>, <see cref="SetEnabled"/>): synchronous intent controlled by the app (and reverted by the
    /// SDK if capture fails, permission is revoked, or moderation disables the track).
    /// </description></item>
    /// <item><description>
    /// <b>Capturing</b>: OS hardware capture producing frames or audio samples. Starting capture is asynchronous after
    /// <see cref="IsEnabled"/> becomes <c>true</c>. If startup fails or times out, the SDK stops capture, reverts
    /// <see cref="IsEnabled"/> to <c>false</c>, and raises <c>DeviceError</c> on the concrete device manager
    /// (<see cref="IStreamVideoDeviceManager.DeviceError"/> or <see cref="IStreamAudioDeviceManager.DeviceError"/>).
    /// </description></item>
    /// <item><description>
    /// <b>Publishing</b>: sending captured media on an active call's WebRTC publisher track. A device can have
    /// <see cref="IsEnabled"/> equal to <c>true</c> without actively publishing (for example, before joining a call,
    /// while capture startup is still in progress, or while publishing is temporarily suspended in the background).
    /// </description></item>
    /// </list>
    /// </remarks>
    public interface IDeviceManager<TDeviceInfo> where TDeviceInfo : struct
    {
        /// <summary>
        /// Raised on the main thread when the requested <see cref="IsEnabled"/> state changes.
        /// This event reports requested-state transitions immediately and does not guarantee that OS capture has
        /// finished starting or that call publishing has completed. If capture startup later fails or times out,
        /// <see cref="IsEnabled"/> is reverted to <c>false</c> (raising this event with <c>false</c>) before
        /// <c>DeviceError</c> is raised on the concrete device manager.
        /// </summary>
        event DeviceEnabledChangeHandler IsEnabledChanged;

        /// <summary>
        /// Raised on the main thread when <see cref="SelectedDevice"/> changes.
        /// </summary>
        event SelectedDeviceChangeHandler<TDeviceInfo> SelectedDeviceChanged;

        /// <summary>
        /// Whether this device is requested to be enabled.
        /// <c>true</c> reflects the requested state, not a guarantee that OS capture is already delivering
        /// frames/samples or that media is currently being published to a call (for example, before joining a call,
        /// while capture startup is still in progress, or while publishing is suspended in the background).
        /// If capture fails to start or times out, the SDK stops capture, reverts this property to <c>false</c>, and
        /// raises <c>DeviceError</c> on the concrete device manager.
        /// </summary>
        bool IsEnabled { get; }

        /// <summary>
        /// Currently selected device. This device will be used to capture data when enabled.
        /// </summary>
        TDeviceInfo SelectedDevice { get; }

        /// <summary>
        /// Requests enabling capture from <see cref="SelectedDevice"/>.
        /// This is a synchronous request that updates <see cref="IsEnabled"/> immediately when capture permission is
        /// granted; OS capture startup and call publishing proceed asynchronously. When capture permission is not
        /// granted, capture is not enabled and <see cref="IsEnabled"/> is cleared to <c>false</c> if it was already
        /// <c>true</c>.
        /// </summary>
        void Enable();

        /// <summary>
        /// Requests disabling capture from <see cref="SelectedDevice"/>.
        /// Sets <see cref="IsEnabled"/> to <c>false</c>, stops active or pending capture, and stops publishing in an
        /// active call.
        /// </summary>
        void Disable();

        /// <summary>
        /// Sets the requested <see cref="IsEnabled"/> state for this device.
        /// Enabling is a synchronous request whose OS capture startup and call publishing proceed asynchronously; if
        /// capture startup fails or times out, <see cref="IsEnabled"/> reverts to <c>false</c> and <c>DeviceError</c>
        /// is raised on the concrete device manager. When capture permission is not granted, requests to enable do not
        /// enable the device and clear <see cref="IsEnabled"/> to <c>false</c> if it was already <c>true</c>.
        /// </summary>
        void SetEnabled(bool isEnabled);

        /// <summary>
        /// Enumerate all available devices. This list contains all devices exposed by the underlying OS.
        /// </summary>
        IEnumerable<TDeviceInfo> EnumerateDevices();

        /// <summary>
        /// Check if the device is capturing any data.
        /// This can be useful when there are multiple devices available and you want to filter out the ones that actually work.
        /// For example, on Windows/Mac/Linux there can be many virtual cameras/microphones available that are not capturing any data.
        /// You typically want to present all available devices to users but you may want to show working devices first or enable the first working device by default.
        /// </summary>
        /// <param name="device">Device to test. You can obtain them from <see cref="DeviceManagerBase{TDeviceInfo}.EnumerateDevices"/></param>
        /// <param name="timeout">How long the test will wait for camera input. Please not that depending on OS and the device there can be delay in starting the device. Timeout below 0.5 seconds can not be enough for some device.</param>
        /// <returns>True if device is providing captured data</returns>
        Task<bool> TestDeviceAsync(TDeviceInfo device, float timeout = 1f);

        /// <summary>
        /// Iterates over all available devices and performs <see cref="TestDeviceAsync"/> on each until the first working device is found
        /// </summary>
        /// <param name="testTimeoutPerDevice"></param>
        /// <returns>First found working device of NULL if none of the devices worked</returns>
        Task<TDeviceInfo?> TryFindFirstWorkingDeviceAsync(float testTimeoutPerDevice = 1f);
    }
}