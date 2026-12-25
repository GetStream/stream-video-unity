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
        /// <remarks>
        /// When the publisher disables the track, the SDK stops assigning frames and clears any SDK-owned texture
        /// back to <c>null</c> without replacing app-assigned fallback textures. Disable the <see cref="RawImage"/>
        /// when video is unavailable so uGUI does not draw a solid white quad. When the server pauses the track
        /// (<see cref="IStreamTrack.IsPausedByServer"/>), the SDK stops assigning new frames and keeps the last
        /// rendered frame until delivery resumes.
        /// </remarks>
        /// <param name="targetImage">Image that receives the video. Must not be null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null.</exception>
        void SetRenderTarget(RawImage targetImage);

        /// <summary>
        /// Renders this track into a UI Toolkit <see cref="UnityEngine.UIElements.Image"/>.
        /// </summary>
        /// <remarks>
        /// When the publisher disables the track, the SDK stops assigning frames and clears any SDK-owned texture
        /// back to <c>null</c> without replacing app-assigned fallback textures. When the server pauses the track
        /// (<see cref="IStreamTrack.IsPausedByServer"/>), the SDK stops assigning new frames and keeps the last
        /// rendered frame until delivery resumes.
        /// </remarks>
        /// <param name="targetImage">Element that receives the video. Must not be null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null.</exception>
        void SetRenderTarget(UnityEngine.UIElements.Image targetImage);
    }
}
