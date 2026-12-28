namespace StreamVideo.Core.StatefulModels
{
    /// <summary>
    /// Controls whether the SDK requests a remote participant's camera video stream.
    /// </summary>
    public enum IncomingVideoPreference
    {
        /// <summary>
        /// Follow the SDK's automatic camera subscription policy (sticky selection up to the auto-subscription limit).
        /// </summary>
        Auto = 0,

        /// <summary>
        /// Always subscribe to this participant's camera video whenever they publish it, without consuming an automatic slot.
        /// </summary>
        Enabled = 1,

        /// <summary>
        /// Never subscribe to this participant's camera video and release any automatic slot.
        /// </summary>
        Disabled = 2,
    }
}
