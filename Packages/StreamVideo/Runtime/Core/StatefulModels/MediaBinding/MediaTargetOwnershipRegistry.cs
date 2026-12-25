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

        internal static void RegisterRetiredAudioFilter(AudioSource source, MonoBehaviour filter)
        {
            if (ReferenceEquals(source, null) || ReferenceEquals(filter, null))
            {
                return;
            }

            RetiredAudioFilters.Remove(source);
            RetiredAudioFilters.Add(source, filter);
        }

        internal static void DestroyRetiredAudioFilterNow(AudioSource source)
        {
            if (ReferenceEquals(source, null))
            {
                return;
            }

            if (RetiredAudioFilters.TryGetValue(source, out var retiredFilter))
            {
                RetiredAudioFilters.Remove(source);
                if (retiredFilter != null)
                {
                    Object.DestroyImmediate(retiredFilter);
                }
            }
        }

        private static readonly ConditionalWeakTable<object, IMediaTargetOwner> TargetOwners =
            new ConditionalWeakTable<object, IMediaTargetOwner>();

        private static readonly ConditionalWeakTable<AudioSource, MonoBehaviour> RetiredAudioFilters =
            new ConditionalWeakTable<AudioSource, MonoBehaviour>();
    }
}
