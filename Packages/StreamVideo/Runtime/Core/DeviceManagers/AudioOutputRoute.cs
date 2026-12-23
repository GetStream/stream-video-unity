namespace StreamVideo.Core.DeviceManagers
{
    /// <summary>
    /// Call playback route selected through <see cref="IStreamAudioDeviceManager.SelectOutputRoute"/>.
    /// </summary>
    public enum AudioOutputRoute
    {
        /// <summary>
        /// Built-in loudspeaker. This is the default until the app selects another route.
        /// Default Speaker still allows a connected headset. Selecting Speaker forces the loudspeaker.
        /// </summary>
        Speaker = 0,

        /// <summary>
        /// Built-in receiver (earpiece). Available on phones.
        /// </summary>
        Earpiece = 1,

        /// <summary>
        /// Attached wired, USB, or Bluetooth headset. Available only while an accessory is connected.
        /// </summary>
        Headset = 2,
    }

    /// <summary>
    /// Raised when <see cref="IStreamAudioDeviceManager.SelectedOutputRoute"/> changes.
    /// </summary>
    /// <param name="previousRoute">Route before the change.</param>
    /// <param name="currentRoute">Route after the change.</param>
    public delegate void SelectedOutputRouteChangeHandler(AudioOutputRoute previousRoute, AudioOutputRoute currentRoute);
}
