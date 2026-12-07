using UnityEngine;

namespace StreamVideo.Libs.VideoClientInstanceRunner
{
    /// <summary>
    /// Receives the client runner so iOS permission requests can yield on that behaviour.
    /// </summary>
    internal interface IStreamClientCoroutineHost
    {
        void AttachCoroutineRunner(MonoBehaviour runner);
    }
}
