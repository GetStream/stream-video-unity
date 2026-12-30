namespace StreamVideo.Core.Models
{
    /// <summary>
    /// Track flags for <see cref="StatefulModels.IStreamCall.MuteUsersAsync(System.Collections.Generic.IEnumerable{string}, MuteOptions)"/>
    /// and <see cref="StatefulModels.IStreamCall.MuteAllUsersAsync(MuteOptions)"/>.
    /// </summary>
    public sealed class MuteOptions
    {
        /// <summary>
        /// When <c>true</c>, mutes audio tracks. Defaults to <c>false</c>.
        /// </summary>
        public bool Audio { get; set; }

        /// <summary>
        /// When <c>true</c>, mutes video tracks. Defaults to <c>false</c>.
        /// </summary>
        public bool Video { get; set; }

        /// <summary>
        /// When <c>true</c>, mutes screen-share video tracks. Defaults to <c>false</c>.
        /// </summary>
        public bool ScreenShare { get; set; }

        /// <summary>
        /// When <c>true</c>, mutes screen-share audio tracks. Defaults to <c>false</c>.
        /// </summary>
        public bool ScreenShareAudio { get; set; }
    }
}
