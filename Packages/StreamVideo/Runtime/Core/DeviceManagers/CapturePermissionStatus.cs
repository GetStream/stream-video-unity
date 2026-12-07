namespace StreamVideo.Core.DeviceManagers
{
    /// <summary>
    /// Result of a camera or microphone permission request.
    /// Denial is a returned status. It is not an exception.
    /// </summary>
    public enum CapturePermissionStatus
    {
        /// <summary>
        /// The permission is granted. The Editor and desktop players report this without showing a dialog.
        /// </summary>
        Granted = 0,

        /// <summary>
        /// The user denied the permission, or the operating system will not ask again.
        /// </summary>
        Denied = 1,

        /// <summary>
        /// This player has no camera or microphone permission API. No dialog is shown.
        /// </summary>
        Unsupported = 2
    }
}
