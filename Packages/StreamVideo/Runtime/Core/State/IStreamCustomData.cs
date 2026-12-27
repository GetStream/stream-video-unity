using System.Collections.Generic;
using System.Threading.Tasks;

namespace StreamVideo.Core.State
{
    /// <summary>
    /// Custom key-value data (max 5KB) attached to an <see cref="StatefulModels.IStreamCall"/>.
    /// Values are serialized as JSON and synchronized with the Stream Video backend via
    /// <see cref="SetAsync"/> and <see cref="SetManyAsync"/>.
    /// </summary>
    public interface IStreamCustomData
    {
        /// <summary>
        /// Count of custom data items.
        /// </summary>
        int Count { get; }

        /// <summary>
        /// All keys of custom data items.
        /// </summary>
        IReadOnlyCollection<string> Keys { get; }

        /// <summary>
        /// Check whether custom data contains an item with the specified key.
        /// </summary>
        /// <param name="key">Unique key.</param>
        bool ContainsKey(string key);

        /// <summary>
        /// Get custom data by key and convert it to <typeparamref name="TType"/>.
        /// </summary>
        /// <param name="key">Unique key of your custom data entry.</param>
        /// <typeparam name="TType">Type to convert the value to. If conversion fails, the default value for this type is returned.</typeparam>
        TType Get<TType>(string key);

        /// <summary>
        /// Try to get custom data by key and convert it to <typeparamref name="TType"/>.
        /// </summary>
        /// <param name="key">Unique key of your custom data entry.</param>
        /// <param name="value">Converted value when present and convertible; otherwise the default value for <typeparamref name="TType"/>.</param>
        /// <typeparam name="TType">Type to convert the value to.</typeparam>
        /// <returns><c>true</c> if the key exists and the value was converted to <typeparamref name="TType"/>; otherwise <c>false</c>.</returns>
        bool TryGet<TType>(string key, out TType value);

        /// <summary>
        /// Set a custom data entry and sync with the server. This makes an API call after setting the value.
        /// If the server update fails, the modified key is rolled back.
        /// Use <see cref="SetManyAsync"/> to set multiple entries in a single API call.
        /// </summary>
        /// <param name="key">Unique key used to retrieve the entry via <see cref="Get{TType}"/> or <see cref="TryGet{TType}"/>.</param>
        /// <param name="value">The value. Can be any JSON-serializable type.</param>
        Task SetAsync(string key, object value);

        /// <summary>
        /// Set multiple custom data entries and sync with the server in a single API call.
        /// If the server update fails, the modified keys are rolled back.
        /// </summary>
        /// <param name="data">Key-value entries to set.</param>
        Task SetManyAsync(IEnumerable<(string key, object value)> data);
    }
}