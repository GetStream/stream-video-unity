using System;
using System.Collections.Generic;
using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Core
{
    public sealed class QueryCallsResult
    {
        public IReadOnlyList<IStreamCall> Calls { get; }
        public string Next { get; }
        public string Prev { get; }

        internal QueryCallsResult(IReadOnlyList<IStreamCall> calls = null, string next = null, string prev = null)
        {
            Calls = calls ?? Array.Empty<IStreamCall>();
            Next = next;
            Prev = prev;
        }
    }
}