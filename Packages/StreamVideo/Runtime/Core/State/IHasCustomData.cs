using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Core.State
{
    public interface IHasCustomData
    {
        /// <summary>
        /// Custom data (max 5KB) attached to an <see cref="IStreamCall"/>.
        /// </summary>
        IStreamCustomData CustomData { get; }
    }
}