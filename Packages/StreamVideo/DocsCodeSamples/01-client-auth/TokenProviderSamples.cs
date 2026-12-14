using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.Exceptions;
using StreamVideo.Libs;
using StreamVideo.Libs.Auth;
using UnityEngine;

namespace StreamVideoDocsCodeSamples._01_client_auth
{
    internal class ProductionVideoAuth : MonoBehaviour
    {
        public async Task ConnectAsync(string apiKey, string userId, CancellationToken cancellationToken = default)
        {
            _client = StreamVideoClient.CreateDefaultClient();

            var factory = new StreamDependenciesFactory();
            ITokenProvider tokenProvider = factory.CreateTokenProvider(
                id => new Uri($"https://your-backend.example.com/stream/token?user_id={Uri.EscapeDataString(id)}"));

            try
            {
                await _client.ConnectUserAsync(apiKey, userId, tokenProvider, cancellationToken);
            }
            catch (TokenProviderException e)
            {
                Debug.LogError($"Failed to fetch Stream token: {e.Message}");
            }
        }

        private IStreamVideoClient _client;
    }

    public sealed class JsonTokenProvider : ITokenProvider
    {
        private sealed class TokenResponse
        {
            [JsonProperty("token")]
            public string Token { get; set; }
        }

        private readonly HttpClient _httpClient;
        private readonly Func<string, Uri> _uriFactory;

        public JsonTokenProvider(HttpClient httpClient, Func<string, Uri> uriFactory)
        {
            _httpClient = httpClient;
            _uriFactory = uriFactory;
        }

        public async Task<string> GetTokenAsync(string userId, CancellationToken cancellationToken = default)
        {
            using var response = await _httpClient.GetAsync(_uriFactory(userId).ToString(), cancellationToken);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();
            return JsonConvert.DeserializeObject<TokenResponse>(json)?.Token
                ?? throw new InvalidOperationException("Token response did not contain a token.");
        }
    }

    internal class DeveloperAndDemoAuth
    {
        public async Task ConnectWithDeveloperTokenAsync()
        {
            var userId = StreamVideoClient.SanitizeUserId("Player One!");
            var devToken = StreamVideoClient.CreateDeveloperAuthToken(userId);
            var credentials = new AuthCredentials("api-key", userId, devToken);

            await _client.ConnectUserAsync(credentials);
        }

        public async Task ConnectWithDemoCredentialsAsync()
        {
            var factory = new StreamDependenciesFactory();
            var demoProvider = factory.CreateDemoCredentialsProvider();
            var credentials = await demoProvider.GetDemoCredentialsAsync("player-1");

            await _client.ConnectUserAsync(credentials);
        }

        public void CreateConfiguredClient()
        {
            var config = new StreamClientConfig
            {
                LogLevel = StreamLogLevel.FailureOnly,
                ReconnectTimeoutSeconds = 0f,
                Audio =
                {
                    EnableRed = false,
                    EnableDtx = false,
                    SuspendAudioOnBackground = false
                },
                Video =
                {
                    DefaultParticipantVideoResolution = VideoResolution.Res_720p
                }
            };

            _client = StreamVideoClient.CreateDefaultClient(config);
        }

        private IStreamVideoClient _client;
    }
}
