using System;
using System.Collections.Generic;

namespace StreamVideo.Core.LowLevelClient
{
    internal readonly struct JoinCallData
    {
        public readonly StreamCallType Type;
        public readonly string Id;
        public readonly bool Create;
        public readonly bool Ring;
        public readonly bool Notify;

        /// <summary>
        /// If the participant is migrating from the SFU
        /// </summary>
        public readonly string MigratingFromSfu;

        /// <summary>
        /// SFU ids the coordinator should not assign. Includes <see cref="MigratingFromSfu"/> when that id is set.
        /// </summary>
        public readonly IReadOnlyList<string> MigratingFromSfuList;

        /// <summary>
        /// Optional high-scale livestream publisher hint. Default join leaves this false so the request omits it.
        /// </summary>
        public readonly bool HintHighScaleLivestreamPublisher;

        public JoinCallData(StreamCallType type, string id, bool create, bool ring, bool notify)
            : this(type, id, create, ring, notify, string.Empty, null, false)
        {
        }

        public JoinCallData(StreamCallType type, string id, bool create, bool ring, bool notify, string migratingFromSfu)
            : this(type, id, create, ring, notify, migratingFromSfu, SingleSfuList(migratingFromSfu), false)
        {
        }

        public JoinCallData(StreamCallType type, string id, bool create, bool ring, bool notify, string migratingFromSfu,
            IEnumerable<string> migratingFromSfuList)
            : this(type, id, create, ring, notify, migratingFromSfu, migratingFromSfuList, false)
        {
        }

        public JoinCallData(StreamCallType type, string id, bool create, bool ring, bool notify, string migratingFromSfu,
            IEnumerable<string> migratingFromSfuList, bool hintHighScaleLivestreamPublisher)
        {
            Type = type;
            Id = id;
            Create = create;
            Ring = ring;
            Notify = notify;
            MigratingFromSfu = migratingFromSfu ?? string.Empty;
            MigratingFromSfuList = CopySfuIds(migratingFromSfuList);
            HintHighScaleLivestreamPublisher = hintHighScaleLivestreamPublisher;
        }

        public JoinCallData CloneWithMigratingFromSfu(string migratingFromSfu)
        {
            return new JoinCallData(Type, Id, Create, Ring, Notify, migratingFromSfu, SingleSfuList(migratingFromSfu),
                HintHighScaleLivestreamPublisher);
        }

        public JoinCallData CloneWithMigratingFrom(string migratingFromSfu, IEnumerable<string> migratingFromSfuList)
        {
            return new JoinCallData(Type, Id, Create, Ring, Notify, migratingFromSfu, migratingFromSfuList,
                HintHighScaleLivestreamPublisher);
        }

        public JoinCallData WithoutMigration()
        {
            return new JoinCallData(Type, Id, Create, Ring, Notify, string.Empty, null,
                HintHighScaleLivestreamPublisher);
        }

        public JoinCallData WithoutRingAndNotify()
        {
            return new JoinCallData(Type, Id, Create, ring: false, notify: false, MigratingFromSfu,
                MigratingFromSfuList, HintHighScaleLivestreamPublisher);
        }

        private static IReadOnlyList<string> SingleSfuList(string sfuId)
        {
            return string.IsNullOrEmpty(sfuId) ? Array.Empty<string>() : new[] { sfuId };
        }

        private static IReadOnlyList<string> CopySfuIds(IEnumerable<string> sfuIds)
        {
            if (sfuIds == null)
            {
                return Array.Empty<string>();
            }

            if (sfuIds is IReadOnlyList<string> readOnly)
            {
                if (readOnly.Count == 0)
                {
                    return Array.Empty<string>();
                }

                var copy = new string[readOnly.Count];
                for (var i = 0; i < readOnly.Count; i++)
                {
                    copy[i] = readOnly[i];
                }

                return copy;
            }

            var list = new List<string>();
            foreach (var sfuId in sfuIds)
            {
                list.Add(sfuId);
            }

            return list.Count == 0 ? (IReadOnlyList<string>)Array.Empty<string>() : list;
        }
    }
}
