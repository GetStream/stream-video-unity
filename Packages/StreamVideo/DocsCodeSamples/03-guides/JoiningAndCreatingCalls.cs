using System.Collections.Generic;
using StreamVideo.Core;
using UnityEngine;
using StreamVideo.Core.QueryBuilders.Filters;
using StreamVideo.Core.QueryBuilders.Filters.CallMembers;
using StreamVideo.Core.QueryBuilders.Sort;

namespace StreamVideoDocsCodeSamples._03_guides
{
    /// <summary>
    /// Code examples for guides/joining-creating-calls/ page
    /// </summary>
    internal class JoiningAndCreatingCalls
    {
        public async void GetCall()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Try to get call - will return null if the call doesn't exist
            var streamCall = await _client.GetCallAsync(callType, callId);
        }

        public async void GetOrCreateCall()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Get call or create if it doesn't exist
            var streamCall = await _client.GetOrCreateCallAsync(callType, callId);
        }

        public async void CreateCallAndJoin()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Notice that we pass create argument as true - this will create the call if it doesn't already exist
            var streamCall = await _client.JoinCallAsync(callType, callId, create: true, ring: false, notify: false);
        }

        public async void JoinOtherCall()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Notice that we pass create argument as false - if the call doesn't exist the join attempt will fail
            var streamCall = await _client.JoinCallAsync(callType, callId, create: false, ring: true, notify: false);
        }

        public async void QueryMembers()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Notice that we pass create argument as false - if the call doesn't exist the join attempt will fail
            var streamCall = await _client.JoinCallAsync(callType, callId, create: false, ring: true, notify: false);

            var filters = new List<IFieldFilterRule>
            {
                CallMemberFilter.Role.EqualsTo("admin"),
                CallMemberFilter.Custom("tag").EqualsTo("vip")
            };
            var sort = CallMemberSort.OrderByDescending(CallMemberSortField.LastActive)
                .ThenByAscending(CallMemberSortField.CustomField("field"));
            var result = await streamCall.QueryMembersAsync(filters, sort, limit: 25);

            var members = result.Members;

            // In 1.0, Next and Prev are swapped on QueryMembersResult.
            var nextPageCursor = result.Prev;
            var prevPageCursor = result.Next;
            var nextPage = await streamCall.QueryMembersAsync(filters, sort, limit: 25, next: nextPageCursor);
            Debug.Log($"{members.Count} {prevPageCursor} {nextPage.Members.Count}");
        }
        
        private IStreamVideoClient _client;
    }
}