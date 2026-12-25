using System;
using UnityEngine.UI;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Video track of a call participant (camera or screen share). The SDK creates and disposes tracks.
    /// </summary>
    public interface IStreamVideoTrack : IStreamTrack
    {
        /// <summary>
        /// Renders this track into a uGUI <see cref="RawImage"/>.
        /// </summary>
        /// <param name="targetImage">Image that receives the video. Must not be null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null.</exception>
        void SetRenderTarget(RawImage targetImage);

        /// <summary>
        /// Renders this track into a UI Toolkit <see cref="UnityEngine.UIElements.Image"/>.
        /// </summary>
        /// <param name="targetImage">Element that receives the video. Must not be null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null.</exception>
        void SetRenderTarget(UnityEngine.UIElements.Image targetImage);
    }
}
