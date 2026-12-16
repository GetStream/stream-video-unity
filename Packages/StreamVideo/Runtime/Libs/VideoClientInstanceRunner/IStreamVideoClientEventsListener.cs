using System;

namespace StreamVideo.Libs.VideoClientInstanceRunner
{
    /// <summary>
    /// Engine callbacks for the Stream Video Client.
    /// In Play Mode the SDK calls these automatically through a hidden runner object created by
    /// <c>StreamVideoClient.CreateDefaultClient</c>. Call them yourself only when the client is created outside
    /// Play Mode, where the runner does not start.
    /// </summary>
    public interface IStreamVideoClientEventsListener
    {
        /// <summary>
        /// Event fired when the client is destroyed
        /// </summary>
        event Action Destroyed;

        /// <summary>
        /// Call when application is being destroyed.
        /// E.g. for Unity call when MonoBehaviour.OnDestroy is called by the engine
        /// </summary>
        void Destroy();

        /// <summary>
        /// Call once per frame from the main thread. The client does not process events or media state without it.
        /// E.g. for Unity call when MonoBehaviour.Update is called by the engine or call from coroutine.
        /// </summary>
        void Update();

        /// <summary>
        /// Call when the player pauses or resumes. On mobile player builds the SDK stops the camera
        /// while paused. Microphone capture and speaker playback keep running unless
        /// <see cref="StreamVideo.Core.Configs.IStreamAudioConfig.SuspendAudioOnBackground"/> is set.
        /// An audio call stays joined in the background only when the player define
        /// <c>STREAM_VIDEO_BACKGROUND_AUDIO</c> is set and that flag is left false. Without the define,
        /// Android does not start the microphone foreground service and iOS builds do not add the audio
        /// background mode.
        /// E.g. for Unity call when MonoBehaviour.OnApplicationPause is called by the engine.
        /// </summary>
        void OnApplicationPause(bool pauseStatus);
    }
}
