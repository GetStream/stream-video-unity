using System;
using System.Collections.Generic;
using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Core.LowLevelClient
{
    /// <summary>
    /// Tracks explicit per-participant incoming video intent separately from the sticky automatic
    /// subscription slots used for remote published cameras.
    /// </summary>
    internal sealed class RemoteVideoAutoSubscriptionSelector
    {
        internal RemoteVideoAutoSubscriptionSelector(int maxAutoSubscriptions)
        {
            if (maxAutoSubscriptions < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxAutoSubscriptions),
                    "Maximum auto subscriptions cannot be negative.");
            }

            MaxAutoSubscriptions = maxAutoSubscriptions;
        }

        internal int MaxAutoSubscriptions { get; }

        internal int AutoSelectedCount => _autoSelectedSessionIds.Count;

        internal bool IsAutoSelected(string sessionId)
            => !string.IsNullOrEmpty(sessionId) && _autoSelectedSessionIds.Contains(sessionId);

        internal bool HasEntry(string sessionId)
            => !string.IsNullOrEmpty(sessionId)
               && (_explicitVideoBySessionId.ContainsKey(sessionId) || _autoSelectedSessionIds.Contains(sessionId));

        internal bool TryGetExplicit(string sessionId, out bool enabled)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                enabled = false;
                return false;
            }

            return _explicitVideoBySessionId.TryGetValue(sessionId, out enabled);
        }

        internal IncomingVideoPreference GetPreference(string sessionId)
        {
            if (TryGetExplicit(sessionId, out var enabled))
            {
                return enabled ? IncomingVideoPreference.Enabled : IncomingVideoPreference.Disabled;
            }

            return IncomingVideoPreference.Auto;
        }

        internal void SetPreference(string sessionId, IncomingVideoPreference preference)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                return;
            }

            switch (preference)
            {
                case IncomingVideoPreference.Auto:
                    ClearExplicit(sessionId);
                    break;
                case IncomingVideoPreference.Enabled:
                    SetExplicit(sessionId, true);
                    break;
                case IncomingVideoPreference.Disabled:
                    SetExplicit(sessionId, false);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(preference), preference,
                        $"Unsupported {nameof(IncomingVideoPreference)} value.");
            }
        }

        /// <summary>
        /// Clears any explicit override for a participant so it returns to automatic slot selection.
        /// </summary>
        internal void ClearExplicit(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                return;
            }

            _explicitVideoBySessionId.Remove(sessionId);
        }

        /// <summary>
        /// Records explicit caller intent for a participant. Explicit <c>false</c> vetoes subscription
        /// and never holds an auto slot; explicit <c>true</c> subscribes whenever publishing without
        /// consuming an auto slot.
        /// </summary>
        internal void SetExplicit(string sessionId, bool enabled)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                return;
            }

            _explicitVideoBySessionId[sessionId] = enabled;
            _autoSelectedSessionIds.Remove(sessionId);
        }

        internal void RemoveParticipant(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                return;
            }

            _explicitVideoBySessionId.Remove(sessionId);
            _autoSelectedSessionIds.Remove(sessionId);
        }

        /// <summary>
        /// Prunes auto-selected participants that are no longer publishing camera video or now have an
        /// explicit override, then fills any open auto slots from <paramref name="publishingRemoteSessionIds"/>
        /// in order without evicting still-publishing sticky selections.
        /// </summary>
        internal void Reconcile(IReadOnlyList<string> publishingRemoteSessionIds,
            List<string> removedAutoSelectedSessionIds = null)
        {
            if (publishingRemoteSessionIds == null || publishingRemoteSessionIds.Count == 0)
            {
                if (removedAutoSelectedSessionIds != null && _autoSelectedSessionIds.Count > 0)
                {
                    foreach (var sessionId in _autoSelectedSessionIds)
                    {
                        removedAutoSelectedSessionIds.Add(sessionId);
                    }
                }

                _autoSelectedSessionIds.Clear();
                return;
            }

            if (_autoSelectedSessionIds.Count > 0)
            {
                _tempPublishingSet.Clear();
                for (var i = 0; i < publishingRemoteSessionIds.Count; i++)
                {
                    var sessionId = publishingRemoteSessionIds[i];
                    if (!string.IsNullOrEmpty(sessionId))
                    {
                        _tempPublishingSet.Add(sessionId);
                    }
                }

                _tempToRemove.Clear();
                foreach (var sessionId in _autoSelectedSessionIds)
                {
                    if (!_tempPublishingSet.Contains(sessionId) || _explicitVideoBySessionId.ContainsKey(sessionId))
                    {
                        _tempToRemove.Add(sessionId);
                    }
                }

                for (var i = 0; i < _tempToRemove.Count; i++)
                {
                    var removedSessionId = _tempToRemove[i];
                    _autoSelectedSessionIds.Remove(removedSessionId);
                    removedAutoSelectedSessionIds?.Add(removedSessionId);
                }

                _tempPublishingSet.Clear();
                _tempToRemove.Clear();
            }

            if (_autoSelectedSessionIds.Count >= MaxAutoSubscriptions)
            {
                return;
            }

            for (var i = 0;
                 i < publishingRemoteSessionIds.Count && _autoSelectedSessionIds.Count < MaxAutoSubscriptions;
                 i++)
            {
                var sessionId = publishingRemoteSessionIds[i];
                if (string.IsNullOrEmpty(sessionId))
                {
                    continue;
                }

                if (_explicitVideoBySessionId.ContainsKey(sessionId))
                {
                    continue;
                }

                _autoSelectedSessionIds.Add(sessionId);
            }
        }

        internal bool ShouldSubscribe(string sessionId, bool isPublishingVideo)
        {
            if (!isPublishingVideo || string.IsNullOrEmpty(sessionId))
            {
                return false;
            }

            if (_explicitVideoBySessionId.TryGetValue(sessionId, out var explicitEnabled))
            {
                return explicitEnabled;
            }

            return _autoSelectedSessionIds.Contains(sessionId);
        }

        internal void Clear()
        {
            _explicitVideoBySessionId.Clear();
            _autoSelectedSessionIds.Clear();
            _tempPublishingSet.Clear();
            _tempToRemove.Clear();
        }

        private readonly Dictionary<string, bool> _explicitVideoBySessionId = new Dictionary<string, bool>();
        private readonly HashSet<string> _autoSelectedSessionIds = new HashSet<string>();
        private readonly HashSet<string> _tempPublishingSet = new HashSet<string>();
        private readonly List<string> _tempToRemove = new List<string>();
    }
}
