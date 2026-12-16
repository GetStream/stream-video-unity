namespace StreamVideo.Core.Platform
{
    /// <summary>
    /// Compile-time opt-in for keeping a mobile audio call alive while the player is paused.
    /// Default is off. iOS cannot add <c>UIBackgroundModes</c> at runtime, so this is a scripting
    /// define rather than an <c>IStreamAudioConfig</c> member.
    /// </summary>
    internal static class BackgroundAudioOptIn
    {
        public const string Define = "STREAM_VIDEO_BACKGROUND_AUDIO";

        public static bool IsCompiledIn
        {
            get
            {
#if STREAM_VIDEO_BACKGROUND_AUDIO
                return true;
#else
                return false;
#endif
            }
        }
    }
}
