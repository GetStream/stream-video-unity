namespace StreamVideo.Libs.Time
{
    /// <summary>
    /// <see cref="ITimeService"/> based on <see cref="UnityEngine.Time"/>
    /// </summary>
    internal class UnityTime : ITimeService
    {
        // Wall clock. Time.time stops while timeScale is 0, which stalls signal-loss detection.
        public float Time => UnityEngine.Time.realtimeSinceStartup;
        public float DeltaTime => UnityEngine.Time.deltaTime;
        public System.DateTime UtcNow => System.DateTime.UtcNow;
    }
}