using System;
using StreamVideo.Core.InternalDTO.Models;

namespace StreamVideo.Core.Models
{
    /// <summary>
    /// A completed call recording returned by <see cref="StatefulModels.IStreamCall.ListRecordingsAsync"/>
    /// or <see cref="StatefulModels.IStreamCall.RecordingReady"/>.
    /// The <see cref="Url"/> can expire and may be signed. Do not log it.
    /// </summary>
    public sealed class CallRecording
    {
        internal CallRecording()
        {
        }

        public string Filename { get; private set; }

        public string Url { get; private set; }

        public DateTimeOffset StartTime { get; private set; }

        public DateTimeOffset? EndTime { get; private set; }

        internal static CallRecording FromDto(CallRecordingInternalDTO dto)
        {
            if (dto == null)
            {
                return null;
            }

            return new CallRecording
            {
                Filename = dto.Filename,
                Url = dto.Url,
                StartTime = dto.StartTime,
                EndTime = dto.EndTime
            };
        }
    }
}
