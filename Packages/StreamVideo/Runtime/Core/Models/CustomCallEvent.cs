using System;
using System.Collections.Generic;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Core.Models
{
    public sealed class CustomCallEvent : IStateLoadableFrom<CustomVideoEventInternalDTO, CustomCallEvent>
    {
        internal CustomCallEvent()
        {
        }

        public IReadOnlyDictionary<string, object> Custom => _custom;

        public string CallCid { get; private set; }

        public DateTimeOffset CreatedAt { get; private set; }

        /// <summary>
        /// Event sender
        /// </summary>
        public IStreamVideoUser User { get; private set; }

        void IStateLoadableFrom<CustomVideoEventInternalDTO, CustomCallEvent>.LoadFromDto(
            CustomVideoEventInternalDTO dto, ICache cache)
        {
            _custom.Clear();
            if (dto.Custom != null)
            {
                foreach (var pair in dto.Custom)
                {
                    _custom[pair.Key] = pair.Value;
                }
            }

            CallCid = dto.CallCid;
            CreatedAt = dto.CreatedAt;
            User = cache.TryCreateOrUpdate(dto.User);
        }

        private readonly Dictionary<string, object> _custom = new Dictionary<string, object>();
    }
}