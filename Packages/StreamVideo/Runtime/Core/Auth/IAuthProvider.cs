namespace StreamVideo.Core.Auth
{
    /// <summary>
    /// Provides authorization details
    /// </summary>
    internal interface IAuthProvider
    {
        string ApiKey { get; }
        string UserToken { get; }
        string UserId { get; }
        string StreamAuthType { get; }
    }
}