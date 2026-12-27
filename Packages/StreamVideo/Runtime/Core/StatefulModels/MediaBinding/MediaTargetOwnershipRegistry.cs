using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace StreamVideo.Core.StatefulModels.MediaBinding
{
    internal interface IMediaTargetOwner
    {
        void OnTargetOwnershipRevoked(object target);
    }

    /// <summary>
    /// Single authoritative target-ownership registry shared across participant-level managed bindings
    /// and direct track-level bindings (<see cref="Tracks.BaseStreamVideoTrack"/> and
    /// <see cref="Tracks.BaseStreamAudioTrack"/>).
    /// </summary>
    internal static class MediaTargetOwnershipRegistry
    {
        internal static void Claim(object target, IMediaTargetOwner newOwner)
        {
            if (target == null || newOwner == null)
            {
                return;
            }

            if (TargetOwners.TryGetValue(target, out var previousOwner) && !ReferenceEquals(previousOwner, newOwner))
            {
                TargetOwners.Remove(target);
                previousOwner.OnTargetOwnershipRevoked(target);
            }

            TargetOwners.Remove(target);
            TargetOwners.Add(target, newOwner);
        }

        internal static void Release(object target, IMediaTargetOwner owner)
        {
            if (target == null || owner == null)
            {
                return;
            }

            if (TargetOwners.TryGetValue(target, out var currentOwner) && ReferenceEquals(currentOwner, owner))
            {
                TargetOwners.Remove(target);
            }
        }

        internal static bool IsOwner(object target, IMediaTargetOwner owner)
        {
            if (target == null || owner == null)
            {
                return false;
            }

            return TargetOwners.TryGetValue(target, out var currentOwner) && ReferenceEquals(currentOwner, owner);
        }

        internal static void AcquireAudioFilter(MonoBehaviour filter, object user)
        {
            if (ReferenceEquals(filter, null) || user == null)
            {
                return;
            }

            var users = ActiveAudioFilterUsers.GetOrCreateValue(filter);
            users.Add(user);
        }

        /// <summary>
        /// Releases <paramref name="user"/> from <paramref name="filter"/> and returns true only when no other
        /// active audio track still shares that filter.
        /// </summary>
        internal static bool ReleaseAudioFilter(MonoBehaviour filter, object user)
        {
            if (ReferenceEquals(filter, null) || user == null)
            {
                return false;
            }

            if (!ActiveAudioFilterUsers.TryGetValue(filter, out var users))
            {
                return true;
            }

            users.Remove(user);
            if (users.Count > 0)
            {
                return false;
            }

            ActiveAudioFilterUsers.Remove(filter);
            return true;
        }

        internal static void RegisterRetiredAudioFilter(GameObject host, MonoBehaviour filter)
        {
            if (ReferenceEquals(host, null) || ReferenceEquals(filter, null))
            {
                return;
            }

            RetiredAudioFilters.Remove(host);
            RetiredAudioFilters.Add(host, filter);
        }

        internal static void DestroyRetiredAudioFilterNow(GameObject host)
        {
            if (ReferenceEquals(host, null))
            {
                return;
            }

            if (RetiredAudioFilters.TryGetValue(host, out var retiredFilter))
            {
                RetiredAudioFilters.Remove(host);
                if (retiredFilter != null)
                {
                    Object.DestroyImmediate(retiredFilter);
                }
            }
        }

        private static readonly ConditionalWeakTable<object, IMediaTargetOwner> TargetOwners =
            new ConditionalWeakTable<object, IMediaTargetOwner>();

        private static readonly ConditionalWeakTable<MonoBehaviour, HashSet<object>> ActiveAudioFilterUsers =
            new ConditionalWeakTable<MonoBehaviour, HashSet<object>>();

        private static readonly ConditionalWeakTable<GameObject, MonoBehaviour> RetiredAudioFilters =
            new ConditionalWeakTable<GameObject, MonoBehaviour>();
    }
}
