using System.Collections.Generic;
using StreamVideo.Core;
using StreamVideo.Core.Models;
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

            // Try to get call - returns null if the call doesn't exist, and watches it while connected.
            // Call streamCall.StopWatching() when you no longer need updates without joining.
            var streamCall = await _client.GetCallAsync(callType, callId);
            streamCall?.StopWatching();
        }

        public async void GetOrCreateCall()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Get call or create if it doesn't exist; watches the call while connected.
            var streamCall = await _client.GetOrCreateCallAsync(callType, callId);
            streamCall.StopWatching();
        }

        public async void CreateCallAndJoin()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Notice that we pass create argument as true - this will create the call if it doesn't already exist
            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });
        }

        public async void JoinOtherCall()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Notice that we pass create argument as false - if the call doesn't exist the join attempt will fail
            var streamCall = await _client.JoinCallAsync(callType, callId);
        }

        public async void QueryMembers()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            // Notice that we pass create argument as false - if the call doesn't exist the join attempt will fail
            var streamCall = await _client.JoinCallAsync(callType, callId);

            var filters = new List<IFieldFilterRule>
            {
                CallMemberFilter.Role.EqualsTo("admin"),
                CallMemberFilter.Custom("tag").EqualsTo("vip")
            };
            var sort = CallMemberSort.OrderByDescending(CallMemberSortField.LastActive)
                .ThenByAscending(CallMemberSortField.CustomField("field"));
            var result = await streamCall.QueryMembersAsync(filters, sort, limit: 25);

            var members = result.Members;

            var nextPageCursor = result.Next;
            var prevPageCursor = result.Prev;
            var nextPage = await streamCall.QueryMembersAsync(filters, sort, limit: 25, next: nextPageCursor);
            Debug.Log($"{members.Count} {prevPageCursor} {nextPage.Members.Count}");
        }
        
        private IStreamVideoClient _client;
    }
}