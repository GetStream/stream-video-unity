namespace StreamVideo.Core.StatefulModels
{
    /// <summary>
    /// Represents a Stream Video user.
    /// A user can be invited to an <see cref="IStreamCall"/> as a <see cref="Models.CallMember"/>
    /// and can join an <see cref="IStreamCall"/> as an <see cref="IStreamVideoCallParticipant"/>.
    /// This interface is SDK-implemented (consumer-only); 1.x releases may add members.
    /// </summary>
    public interface IStreamVideoUser
    {
        string Id { get; }
        string Name { get; }
        string Image { get; }
        string Role { get; }
    }
}