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
        /// While that flag suspends audio, Android does not hold the microphone foreground service.
        /// iOS player builds add the audio background mode unless the iOS scripting define
        /// <c>STREAM_VIDEO_DISABLE_IOS_AUDIO_BACKGROUND</c> is set.
        /// E.g. for Unity call when MonoBehaviour.OnApplicationPause is called by the engine.
        /// </summary>
        void OnApplicationPause(bool pauseStatus);
    }
}
