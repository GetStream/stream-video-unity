using System;
using System.Collections.Generic;
using StreamVideo.Core.Models;

namespace StreamVideo.Core
{
    public sealed class QueryMembersResult
    {
        public IReadOnlyList<CallMember> Members { get; }
        public string Next { get; }
        public string Prev { get; }

        internal QueryMembersResult(IReadOnlyList<CallMember> members = null, string next = null, string prev = null)
        {
            Members = members ?? Array.Empty<CallMember>();
            Next = next;
            Prev = prev;
        }
    }
}