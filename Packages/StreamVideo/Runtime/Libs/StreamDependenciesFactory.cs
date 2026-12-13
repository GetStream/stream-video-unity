using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.VideoClientInstanceRunner;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using UnityEngine;

namespace StreamVideo.Libs
{
    /// <summary>
    /// Creates auth helpers for the Stream Video Client.
    /// </summary>
    public sealed class StreamDependenciesFactory
    {
        internal ILogs CreateLogger(LogLevel logLevel = LogLevel.All)
            => new UnityLogs(logLevel);

        internal IWebsocketClient CreateWebsocketClient(ILogs logs, bool isDebugMode = false, string debugTag = "")
        {

#if UNITY_WEBGL
            //StreamTodo: handle debug mode
            return new NativeWebSocketWrapper(logs, isDebugMode: isDebugMode);
#else
            return new WebsocketClient(logs, isDebugMode:isDebugMode, debugTag:debugTag);
#endif
        }

        internal IHttpClient CreateHttpClient()
        {
#if UNITY_WEBGL
            return new UnityWebRequestHttpClient();
#else
            return new HttpClientAdapter();
#endif
        }

        internal ISerializer CreateSerializer() => new NewtonsoftJsonSerializer();

        internal ITimeService CreateTimeService() => new UnityTime();

        internal IApplicationInfo CreateApplicationInfo() => new UnityApplicationInfo();
        
        /// <summary>
        /// Creates a token provider that fetches the user token from the URL returned by <paramref name="urlFactory"/>.
        /// </summary>
        public ITokenProvider CreateTokenProvider(TokenProvider.TokenUriHandler urlFactory) => new TokenProvider(CreateHttpClient(), urlFactory);

        /// <summary>
        /// Creates a provider of Stream demo credentials. Use it only for samples and testing.
        /// </summary>
        public StreamDemoCredentialsProvider CreateDemoCredentialsProvider()
            => new StreamDemoCredentialsProvider(CreateHttpClient(), CreateSerializer());

        internal IStreamVideoClientRunner CreateClientRunner()
        {
            var go = new GameObject
            {
                name = "Stream Client Runner",
#if !STREAM_DEBUG_ENABLED
                hideFlags = HideFlags.DontSaveInEditor | HideFlags.HideAndDontSave
#endif
            };
            return go.AddComponent<StreamMonoBehaviourWrapper.UnityStreamVideoClientRunner>();
        }

        internal INetworkMonitor CreateNetworkMonitor() => new UnityNetworkMonitor();
    }
}
