namespace StreamVideo.Libs.Http
{
    /// <summary>
    /// Http request response
    /// </summary>
    internal interface IHttpRequestResponse
    {
        bool IsSuccessStatusCode { get; }
        string Result { get; }
    }
}