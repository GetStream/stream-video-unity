namespace StreamVideo.Libs.Time
{
    /// <summary>
    /// Provides time information
    /// </summary>
    internal interface ITimeService
    {
        float Time { get; }
        float DeltaTime { get; }
        System.DateTime UtcNow { get; }
    }
}