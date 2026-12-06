namespace StreamVideo.Core.LowLevelClient.WebSockets
{
    /// <summary>
    /// SFU signal health timings. The coordinator socket keeps its own longer intervals.
    /// </summary>
    internal static class SfuSignalHealthLimits
    {
        internal const int SendIntervalSeconds = 5;
        internal const int LossAfterSeconds = 15;
    }
}
