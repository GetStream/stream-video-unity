using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StreamVideo.Libs.Serialization;

namespace StreamVideo.Core.State
{
    /// <inheritdoc cref="IStreamCustomData"/>
    internal class StreamCustomData : IStreamCustomData
    {
        public int Count => _customData.Count;
        public IReadOnlyCollection<string> Keys => _customData.Keys;

        public bool ContainsKey(string key) => _customData.ContainsKey(key);

        public TType Get<TType>(string key)
        {
            var rawValue = _customData[key];
            if (rawValue is TType castedType)
            {
                return castedType;
            }

            return _serializer.TryConvertTo<TType>(rawValue, out var value) ? value : default;
        }

        public bool TryGet<TType>(string key, out TType value)
        {
            if (!_customData.TryGetValue(key, out var rawValue))
            {
                value = default;
                return false;
            }

            if (rawValue is TType castedType)
            {
                value = castedType;
                return true;
            }

            return _serializer.TryConvertTo(rawValue, out value);
        }

        public async Task SetAsync(string key, object value)
        {
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            var writeVersion = ++_writeVersion;
            var existed = _customData.TryGetValue(key, out var previousValue);
            _customData[key] = value;
            _keyWriteVersions[key] = writeVersion;

            try
            {
                await _customDataServerSyncCallback();
            }
            catch
            {
                RollbackKey(key, existed, previousValue, value, writeVersion);
                throw;
            }
        }

        public async Task SetManyAsync(IEnumerable<(string key, object value)> data)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            var entries = new List<(string key, object value)>();
            foreach (var entry in data)
            {
                if (entry.key == null)
                {
                    throw new ArgumentException("Custom data key cannot be null.", nameof(data));
                }

                entries.Add(entry);
            }

            var writeVersion = ++_writeVersion;
            var snapshots = new Dictionary<string, KeyRollbackSnapshot>(entries.Count);
            for (var i = 0; i < entries.Count; i++)
            {
                var (key, value) = entries[i];
                if (!snapshots.TryGetValue(key, out var existingSnapshot))
                {
                    var existed = _customData.TryGetValue(key, out var previousValue);
                    snapshots[key] = new KeyRollbackSnapshot(existed, previousValue, value);
                }
                else
                {
                    snapshots[key] = new KeyRollbackSnapshot(
                        existingSnapshot.Existed, existingSnapshot.PreviousValue, value);
                }

                _customData[key] = value;
                _keyWriteVersions[key] = writeVersion;
            }

            try
            {
                await _customDataServerSyncCallback();
            }
            catch
            {
                foreach (var entry in snapshots)
                {
                    RollbackKey(entry.Key, entry.Value.Existed, entry.Value.PreviousValue, entry.Value.AttemptedValue,
                        writeVersion);
                }

                throw;
            }
        }

        internal Dictionary<string, object> InternalDictionary => _customData;

        internal StreamCustomData(ISerializer serializer, Func<Task> customDataServerSyncCallback)
        {
            _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            _customDataServerSyncCallback = customDataServerSyncCallback ?? throw new ArgumentNullException(nameof(customDataServerSyncCallback));
        }

        /// <summary>
        /// Replace custom data with the source.
        /// </summary>
        internal void ReplaceAllWith(Dictionary<string, object> source)
        {
            var snapshotVersion = ++_writeVersion;
            _customData.Clear();
            _keyWriteVersions.Clear();
            if (source == null)
            {
                return;
            }

            foreach (var keyValuePair in source)
            {
                _customData[keyValuePair.Key] = keyValuePair.Value;
                _keyWriteVersions[keyValuePair.Key] = snapshotVersion;
            }
        }

        private void RollbackKey(string key, bool existed, object previousValue, object attemptedValue,
            long writeVersion)
        {
            // Only revert keys still owned by this failed write so we never clobber a
            // concurrent write (even with the same value) or a newer server snapshot.
            if (!_keyWriteVersions.TryGetValue(key, out var currentVersion) ||
                currentVersion != writeVersion ||
                !_customData.TryGetValue(key, out var currentValue) ||
                !Equals(currentValue, attemptedValue))
            {
                return;
            }

            if (existed)
            {
                _customData[key] = previousValue;
                _keyWriteVersions[key] = ++_writeVersion;
            }
            else
            {
                _customData.Remove(key);
                _keyWriteVersions.Remove(key);
            }
        }

        private readonly struct KeyRollbackSnapshot
        {
            public KeyRollbackSnapshot(bool existed, object previousValue, object attemptedValue)
            {
                Existed = existed;
                PreviousValue = previousValue;
                AttemptedValue = attemptedValue;
            }

            public bool Existed { get; }
            public object PreviousValue { get; }
            public object AttemptedValue { get; }
        }

        private readonly Dictionary<string, object> _customData = new Dictionary<string, object>();
        private readonly Dictionary<string, long> _keyWriteVersions = new Dictionary<string, long>();
        private long _writeVersion;
        private readonly ISerializer _serializer;
        private readonly Func<Task> _customDataServerSyncCallback;
    }
}