using System;
using System.Collections.Generic;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Core.Models
{
    public sealed class CallMember : IStateLoadableFrom<MemberResponseInternalDTO, CallMember>
    {
        internal CallMember()
        {
        }

        /// <summary>
        /// Date/time of creation
        /// </summary>
        public DateTimeOffset CreatedAt { get; private set; }

        /// <summary>
        /// Custom member response data
        /// </summary>
        public IReadOnlyDictionary<string, object> Custom => _custom;

        /// <summary>
        /// Date/time of deletion
        /// </summary>
        public DateTimeOffset? DeletedAt { get; private set; }

        public string Role { get; private set; }

        /// <summary>
        /// Date/time of the last update
        /// </summary>
        public DateTimeOffset UpdatedAt { get; private set; }

        public IStreamVideoUser User { get; private set; }

        public string UserId { get; private set; }

        void IStateLoadableFrom<MemberResponseInternalDTO, CallMember>.LoadFromDto(MemberResponseInternalDTO dto, ICache cache)
        {
            CreatedAt = dto.CreatedAt;
            _custom.Clear();
            if (dto.Custom != null)
            {
                foreach (var kvp in dto.Custom)
                {
                    _custom[kvp.Key] = kvp.Value;
                }
            }

            DeletedAt = dto.DeletedAt;
            Role = dto.Role;
            UpdatedAt = dto.UpdatedAt;
            User = cache.TryCreateOrUpdate(dto.User);
            UserId = dto.UserId;
        }

        private readonly Dictionary<string, object> _custom = new Dictionary<string, object>();
    }
}