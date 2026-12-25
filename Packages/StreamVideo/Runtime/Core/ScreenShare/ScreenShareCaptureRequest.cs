namespace StreamVideo.Core.ScreenShare
{
    internal sealed class ScreenShareCaptureRequest
    {
        public int MaxWidth { get; set; }

        public int MaxHeight { get; set; }

        public int MaxFps { get; set; }

        public bool IncludeAudio { get; set; }
    }
}
