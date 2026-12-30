using System;

namespace StreamVideo.Core.Models
{
    /// <summary>
    /// Payload delivered by <see cref="StatefulModels.IStreamCall.RecordingStarted"/>,
    /// <see cref="StatefulModels.IStreamCall.RecordingStopped"/>, and
    /// <see cref="StatefulModels.IStreamCall.RecordingFailed"/>.
    /// </summary>
    public sealed class CallRecordingEvent
    {
        internal CallRecordingEvent(RecordingType recordingType, string egressId, DateTimeOffset createdAt)
        {
            RecordingType = recordingType;
            EgressId = egressId;
            CreatedAt = createdAt;
        }

        public RecordingType RecordingType { get; }

        public string EgressId { get; }

        public DateTimeOffset CreatedAt { get; }
    }
}
