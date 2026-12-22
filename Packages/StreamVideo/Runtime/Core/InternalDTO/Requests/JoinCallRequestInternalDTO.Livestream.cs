namespace StreamVideo.Core.InternalDTO.Requests
{
    internal partial class JoinCallRequestInternalDTO
    {
        /// <summary>
        /// Optional high-scale livestream publisher hint. Omitted unless true so default join stays unchanged.
        /// Confirmed on the current public OpenAPI JoinCallRequest as hint_high_scale_livestream_publisher.
        /// </summary>
        [Newtonsoft.Json.JsonProperty("hint_high_scale_livestream_publisher",
            Required = Newtonsoft.Json.Required.Default,
            NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public bool? HintHighScaleLivestreamPublisher { get; set; }
    }
}
