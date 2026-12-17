namespace StreamVideo.Core.Platform
{
    /// <summary>
    /// Mobile calls keep audio by default. The build opt-out also controls the iOS plist
    /// postprocessor and Android microphone service plugin, which cannot change at runtime.
    /// </summary>
    internal static class MobileBackgroundAudio
    {
        public const string DisableDefine = "STREAM_VIDEO_DISABLE_BACKGROUND_AUDIO";

        public static bool IsCompiledIn
        {
            get
            {
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR && !STREAM_VIDEO_DISABLE_BACKGROUND_AUDIO
                return true;
#else
                return false;
#endif
            }
        }
    }
}
