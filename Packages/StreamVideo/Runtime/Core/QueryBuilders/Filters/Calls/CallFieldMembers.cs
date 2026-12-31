using System;
using System.Collections.Generic;
using System.Linq;
using StreamVideo.Core.Models;
using StreamVideo.Core.QueryBuilders.Filters;
using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Core.QueryBuilders.Filters.Calls
{
    /// <summary>
    /// Filter by <see cref="IStreamCall.Members"/>
    /// </summary>
    public sealed class CallFieldMembers : BaseFieldToFilter
    {
        public override string FieldName => "members";

        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contains a user with the provided user ID.
        /// Emits a singleton <c>$in</c> condition because the Video API only accepts <c>$in</c> for <c>members</c>.
        /// </summary>
        public FieldFilterRule EqualsTo(string userId) => InternalIn(new[] { userId });
        
        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contains the provided user.
        /// Emits a singleton <c>$in</c> condition because the Video API only accepts <c>$in</c> for <c>members</c>.
        /// </summary>
        public FieldFilterRule EqualsTo(IStreamVideoUser user)
        {
            if (user == null)
            {
                throw new ArgumentNullException(nameof(user));
            }

            return InternalIn(new[] { user.Id });
        }

        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contain any of the users with provided user IDs
        /// </summary>
        public FieldFilterRule In(IEnumerable<string> userIds) => InternalIn(userIds);
        
        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contain any of the users with provided user IDs
        /// </summary>
        public FieldFilterRule In(params string[] userIds) => InternalIn(userIds);

        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contain any of the provided users
        /// </summary>
        public FieldFilterRule In(IEnumerable<IStreamVideoUser> userIds)
        {
            if (userIds == null)
            {
                throw new ArgumentNullException(nameof(userIds));
            }

            return InternalIn(userIds.Select(user =>
            {
                if (user == null)
                {
                    throw new ArgumentNullException(nameof(userIds), "User element cannot be null.");
                }

                return user.Id;
            }));
        }
        
        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contain any of the provided users
        /// </summary>
        public FieldFilterRule In(params IStreamVideoUser[] userIds)
            => In((IEnumerable<IStreamVideoUser>)userIds);

        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contain any of the provided participants
        /// (matched by <see cref="IStreamVideoCallParticipant.UserId"/>).
        /// </summary>
        public FieldFilterRule In(IEnumerable<IStreamVideoCallParticipant> userIds)
        {
            if (userIds == null)
            {
                throw new ArgumentNullException(nameof(userIds));
            }

            return InternalIn(userIds.Select(participant =>
            {
                if (participant == null)
                {
                    throw new ArgumentNullException(nameof(userIds), "Participant element cannot be null.");
                }

                return participant.UserId;
            }));
        }
        
        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contain any of the provided participants
        /// (matched by <see cref="IStreamVideoCallParticipant.UserId"/>).
        /// </summary>
        public FieldFilterRule In(params IStreamVideoCallParticipant[] userIds)
            => In((IEnumerable<IStreamVideoCallParticipant>)userIds);
        
        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contain any of the provided call members
        /// (matched by <see cref="CallMember.UserId"/>).
        /// </summary>
        public FieldFilterRule In(IEnumerable<CallMember> userIds)
        {
            if (userIds == null)
            {
                throw new ArgumentNullException(nameof(userIds));
            }

            return InternalIn(userIds.Select(member =>
            {
                if (member == null)
                {
                    throw new ArgumentNullException(nameof(userIds), "CallMember element cannot be null.");
                }

                return member.UserId;
            }));
        }
        
        /// <summary>
        /// Return only calls where <see cref="IStreamCall.Members"/> contain any of the provided call members
        /// (matched by <see cref="CallMember.UserId"/>).
        /// </summary>
        public FieldFilterRule In(params CallMember[] userIds)
            => In((IEnumerable<CallMember>)userIds);
    }
}