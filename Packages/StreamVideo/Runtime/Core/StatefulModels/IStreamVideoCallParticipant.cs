using System;
using System.Collections.Generic;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.State;
using StreamVideo.Core.StatefulModels.Tracks;
using UnityEngine;
using UnityEngine.UI;

namespace StreamVideo.Core.StatefulModels
{
    /// <summary>
    /// A <see cref="IStreamVideoUser"/> that is actively connected to a <see cref="IStreamCall"/>.
    /// The SDK creates and disposes participants.
    /// </summary>
    public interface IStreamVideoCallParticipant : IStreamStatefulModel, IHasCustomData
    {
        /// <summary>
        /// A track was added for this participant. Tracks represents streams of video, and audio. You can get all tracks via <see cref="GetTracks"/>
        /// </summary>
        event ParticipantTrackChangedHandler TrackAdded;
        
        /// <summary>
        /// A track <see cref="IStreamTrack.IsEnabled"/> state changed for this participant.
        /// </summary>
        event ParticipantTrackChangedHandler TrackIsEnabledChanged;
        
        /// <summary>
        /// Event notifying that the value of <see cref="AudioLevel"/> changed for this participant. The event callback contains the current value of <see cref="AudioLevel"/>
        /// </summary>
        event Action<float> AudioLevelChanged;
        
        /// <summary>
        /// Event notifying that the value of <see cref="IsSpeaking"/> changed for this participant. The event callback contains the current value of <see cref="IsSpeaking"/>
        /// </summary>
        event Action<bool> IsSpeakingChanged;
        
        /// <summary>
        /// Is this participant "pinned" in the call meaning it will have precedence in <see cref="IStreamCall.SortedParticipants"/> list
        /// </summary>
        bool IsPinned { get; }
        
        /// <summary>
        /// Is this participant currently streaming a screen share track
        /// </summary>
        bool IsScreenSharing { get; }
        
        /// <summary>
        /// Whether this participant's video is enabled.
        /// Remote participants use the received video track. The local participant uses the publisher camera and does not need a received video track.
        /// Background suspension does not change this value.
        /// </summary>
        bool IsVideoEnabled { get; }
        
        /// <summary>
        /// Whether this participant is currently sending microphone audio.
        /// Remote participants use the received audio track. The local participant uses the publisher microphone and does not need a received audio track.
        /// </summary>
        bool IsAudioEnabled { get; }
        
        /// <summary>
        /// True only for the participant selected by the latest <see cref="IStreamCall.DominantSpeakerChanged"/> event or by the SFU join response.
        /// False for every other participant. False while the selected participant is not in the call, and true again when
        /// that same session joins. False for everyone when the latest event or join response names nobody in the call.
        /// This is the same participant as <see cref="IStreamCall.DominantSpeaker"/>, which is null when the flag is false for everyone.
        /// </summary>
        bool IsDominantSpeaker { get; }
        
        string UserId { get; }
        
        /// <summary>
        /// Session ID is a unique identifier for a <see cref="IStreamVideoUser"/> in a <see cref="IStreamCall"/>.
        /// A single user can join a call through multiple devices therefore a single call can have multiple participants with the same <see cref="UserId"/>.
        /// </summary>
        string SessionId { get; }
        string TrackLookupPrefix { get; }
        string Name { get; }
        
        /// <summary>
        /// Is this the participant from this device
        /// </summary>
        bool IsLocalParticipant { get; }
        IStreamVideoUser User { get; set; }
        StreamVideoTrack VideoTrack { get; }
        StreamAudioTrack AudioTrack { get; }
        StreamScreenShareTrack ScreenShareTrack { get; }

        /// <summary>
        /// Remote screenshare audio, when the publisher sent <c>TRACK_TYPE_SCREEN_SHARE_AUDIO</c>.
        /// Null until that stream arrives. Playback is independent of <see cref="AudioTrack"/>.
        /// </summary>
        StreamScreenShareAudioTrack ScreenShareAudioTrack { get; }
        DateTimeOffset JoinedAt { get; }
        float AudioLevel { get; }
        bool IsSpeaking { get; }
        ConnectionQuality ConnectionQuality { get; }

        /// <summary>
        /// Get all tracks associated with this participant. You can also use <see cref="TrackAdded"/> to get notified when a track is added
        /// </summary>
        IEnumerable<IStreamTrack> GetTracks();

        /// <summary>
        /// Set the desired video resolution for this participant. This should match the video resolution that you're displaying on the device.
        /// Using this function is critical to ensuring a smooth video experience, especially with multiple participants in a session. 
        /// By default, you receive other participants' videos in a high resolution, but as more participants join the session, this can quickly use up all of the available network bandwidth and lead to video stuttering.
        /// To optimize video performance, set the video resolution you display for every participant. Call this as often as the rendered resolution changes.
        ///
        /// StreamTodo: add link to the docs about best practices
        /// </summary>
        /// <param name="videoResolution">Video resolution you wish to receive for this participant. You can use a predefined size or pick a predefined one from <see cref="VideoResolution"/></param>
        void UpdateRequestedVideoResolution(VideoResolution videoResolution);

        /// <summary>
        /// Explicitly enables or disables receiving this participant's camera video track.
        /// </summary>
        /// <remarks>
        /// By default, the SDK automatically subscribes to up to five publishing remote cameras.
        /// Calling this with <c>false</c> opts the participant out and releases any auto-subscription slot.
        /// Calling this with <c>true</c> subscribes whenever the participant publishes camera video without
        /// consuming an auto-subscription slot, allowing more than five subscribed cameras.
        /// Screen share subscriptions are independent of this setting.
        /// </remarks>
        /// <param name="enabled">If enabled, the camera video stream will be requested whenever the participant publishes video.</param>
        void SetIncomingVideoEnabled(bool enabled);

        /// <summary>
        /// Should audio track of this participant be received
        /// </summary>
        /// <param name="enabled">If enabled, the audio stream will be requested from the server</param>
        void SetIncomingAudioEnabled(bool enabled);

        /// <summary>
        /// Binds this participant's camera video (local preview or remote camera) to a uGUI <see cref="RawImage"/>.
        /// </summary>
        /// <remarks>
        /// Call from the Unity main thread and dispose the returned handle when the view is no longer needed.
        /// Valid before or after a track arrives. While the binding is active, the SDK owns
        /// <see cref="RawImage.texture"/> and <see cref="Behaviour.enabled"/> on rendering state transitions:
        /// when no valid video frame is available or the publisher turns video off, the SDK clears any SDK-owned
        /// texture and disables the <see cref="RawImage"/> (or restores an application-provided fallback texture and
        /// its initial enabled state captured at bind time). When the Stream Server (SFU) pauses an enabled remote
        /// stream, the last valid rendered frame stays visible until delivery resumes; publisher-off takes precedence
        /// over server pause. Rebinds replacement tracks automatically across fast reconnects, SFU migrations, and
        /// full rejoins where this participant keeps its <see cref="SessionId"/>; if a participant rejoins with a new
        /// <see cref="SessionId"/> (including the local participant on full rejoin), bind the new participant from
        /// <see cref="IStreamCall.ParticipantJoined"/>. Each target has one active owner across participant-level and
        /// direct track-level bindings; the latest claim wins.
        /// </remarks>
        /// <param name="targetImage">Target <see cref="RawImage"/> that receives camera video. Must not be null or destroyed.</param>
        /// <returns>An <see cref="IDisposable"/> handle that releases only the binding created by this call.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null or destroyed.</exception>
        /// <exception cref="ObjectDisposedException">This participant has been disposed.</exception>
        IDisposable SetVideoRenderTarget(RawImage targetImage);

        /// <summary>
        /// Binds this participant's camera video (local preview or remote camera) to a UI Toolkit
        /// <see cref="UnityEngine.UIElements.Image"/>.
        /// </summary>
        /// <remarks>
        /// Call from the Unity main thread and dispose the returned handle when the view is permanently removed or
        /// recycled. Sets <see cref="UnityEngine.UIElements.Image.image"/> to <c>null</c> (or restores a captured
        /// application fallback texture) when no valid video frame is available, assigns the live texture once a
        /// fresh frame is ready, and triggers repaint invalidation on in-place preview dimension changes without
        /// modifying layout, styling, scale mode, or visibility. Publisher-off clears SDK-owned video; SFU pause holds
        /// the last valid frame. Rebinds replacement tracks automatically whenever this participant keeps its
        /// <see cref="SessionId"/>; when a participant rejoins with a new <see cref="SessionId"/>, bind the new
        /// participant from <see cref="IStreamCall.ParticipantJoined"/>.
        /// </remarks>
        /// <param name="targetImage">Target <see cref="UnityEngine.UIElements.Image"/> that receives camera video. Must not be null.</param>
        /// <returns>An <see cref="IDisposable"/> handle that releases only the binding created by this call.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null.</exception>
        /// <exception cref="ObjectDisposedException">This participant has been disposed.</exception>
        IDisposable SetVideoRenderTarget(UnityEngine.UIElements.Image targetImage);

        /// <summary>
        /// Binds this participant's screen-share video to a uGUI <see cref="RawImage"/>.
        /// </summary>
        /// <remarks>
        /// Independent of camera video binding. Follows the same rendering, ownership, fallback, and reconnect rules
        /// as <see cref="SetVideoRenderTarget(RawImage)"/>. For the local participant, where local screen-share
        /// preview textures are not exposed, the target remains in its empty/fallback state.
        /// </remarks>
        /// <param name="targetImage">Target <see cref="RawImage"/> that receives screen-share video. Must not be null or destroyed.</param>
        /// <returns>An <see cref="IDisposable"/> handle that releases only the binding created by this call.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null or destroyed.</exception>
        /// <exception cref="ObjectDisposedException">This participant has been disposed.</exception>
        IDisposable SetScreenShareRenderTarget(RawImage targetImage);

        /// <summary>
        /// Binds this participant's screen-share video to a UI Toolkit <see cref="UnityEngine.UIElements.Image"/>.
        /// </summary>
        /// <remarks>
        /// Independent of camera video binding. Follows the same rendering, ownership, fallback, and reconnect rules
        /// as <see cref="SetVideoRenderTarget(UnityEngine.UIElements.Image)"/>. For the local participant, where local
        /// screen-share preview textures are not exposed, the target remains in its empty/fallback state.
        /// </remarks>
        /// <param name="targetImage">Target <see cref="UnityEngine.UIElements.Image"/> that receives screen-share video. Must not be null.</param>
        /// <returns>An <see cref="IDisposable"/> handle that releases only the binding created by this call.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null.</exception>
        /// <exception cref="ObjectDisposedException">This participant has been disposed.</exception>
        IDisposable SetScreenShareRenderTarget(UnityEngine.UIElements.Image targetImage);

        /// <summary>
        /// Binds a remote participant's microphone audio to a Unity <see cref="AudioSource"/>.
        /// </summary>
        /// <remarks>
        /// Call from the Unity main thread and dispose the returned handle when the view is no longer needed.
        /// Automatically binds the audio track when it arrives and rebinds replacement tracks on the same
        /// <see cref="AudioSource"/> without modifying app-owned volume, spatial blend, mixer routing, or unrelated
        /// clips. For the local participant, returns a valid no-op disposable without touching the
        /// <see cref="AudioSource"/> or looping microphone audio locally.
        /// </remarks>
        /// <param name="targetAudioSource">Target <see cref="AudioSource"/> for remote playback. Must not be null or destroyed.</param>
        /// <returns>An <see cref="IDisposable"/> handle that releases only the binding created by this call.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="targetAudioSource"/> is null or destroyed.</exception>
        /// <exception cref="ObjectDisposedException">This participant has been disposed.</exception>
        IDisposable SetAudioSourceTarget(AudioSource targetAudioSource);
    }
}