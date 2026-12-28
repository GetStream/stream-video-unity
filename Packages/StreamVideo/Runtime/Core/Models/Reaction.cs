using System;
using System.Collections.Generic;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Core.Models
{
    public sealed class Reaction : IStateLoadableFrom<ReactionResponseInternalDTO, Reaction>
    {
        internal Reaction()
        {
        }

        /// <summary>
        /// Custom data sent with the reaction.
        /// </summary>
        public IReadOnlyDictionary<string, object> Custom => _custom;

        public string EmojiCode { get; private set; }

        public string Type { get; private set; }

        /// <summary>
        /// User who sent the reaction.
        /// </summary>
        public IStreamVideoUser User { get; private set; }

        /// <summary>
        /// Server timestamp when the reaction was created.
        /// </summary>
        public DateTimeOffset CreatedAt { get; private set; }

        internal void LoadFromEvent(CallReactionEventInternalDTO eventDto, ICache cache)
        {
            if (eventDto == null)
            {
                return;
            }

            if (eventDto.Reaction != null)
            {
                ((IStateLoadableFrom<ReactionResponseInternalDTO, Reaction>)this).LoadFromDto(eventDto.Reaction, cache);
            }

            CreatedAt = eventDto.CreatedAt;
        }

        void IStateLoadableFrom<ReactionResponseInternalDTO, Reaction>.LoadFromDto(ReactionResponseInternalDTO dto, ICache cache)
        {
            _custom.Clear();
            if (dto.Custom != null)
            {
                foreach (var pair in dto.Custom)
                {
                    _custom[pair.Key] = pair.Value;
                }
            }

            EmojiCode = dto.EmojiCode;
            Type = dto.Type;
            User = cache.TryCreateOrUpdate(dto.User);
        }

        private readonly Dictionary<string, object> _custom = new Dictionary<string, object>();
    }
}