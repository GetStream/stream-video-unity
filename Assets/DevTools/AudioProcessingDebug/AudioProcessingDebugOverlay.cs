#if STREAM_DEBUG_ENABLED && UNITY_ANDROID && !UNITY_EDITOR
#define AUDIO_PROCESSING_ENABLED
#endif
#if AUDIO_PROCESSING_ENABLED
using System;
using StreamVideo.Core;
using StreamVideo.ExampleProject;
using StreamVideo.ExampleProject.UIToolkit;
using UnityEngine;

namespace StreamVideo.DevTools
{
    /// <summary>
    /// Internal Android debug overlay for reading, modifying, and restoring native WebRTC APM settings.
    /// Lives outside <c>Packages/StreamVideo</c> and compiles only when <c>STREAM_DEBUG_ENABLED</c>
    /// is defined on Android player builds, so customer builds and imported samples never include it.
    /// </summary>
    internal sealed class AudioProcessingDebugOverlay : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            var host = new GameObject(nameof(AudioProcessingDebugOverlay));
            DontDestroyOnLoad(host);
            host.AddComponent<AudioProcessingDebugOverlay>();
        }

        private const float FindClientIntervalSeconds = 1f;
        private const float ReferenceWidth = 420f;
        private const float PanelWidth = 210f;
        private const float ButtonHeight = 32f;
        private const float Spacing = 6f;

        private StreamVideoManager _uguiManager;
        private VideoChatApp _uiToolkitApp;
        private IStreamVideoClient _boundClient;
        private AudioProcessingDebugController _controller;
        private float _nextProbeTime;
        private bool _expanded;
        private string _lastError;

        private void Update()
        {
            if (Time.unscaledTime < _nextProbeTime)
            {
                return;
            }

            _nextProbeTime = Time.unscaledTime + FindClientIntervalSeconds;
            TrySyncClient();
        }

        private void OnDestroy()
        {
            if (_uguiManager != null)
            {
                _uguiManager.ClientChanged -= OnClientChanged;
                _uguiManager = null;
            }

            _uiToolkitApp = null;
            _boundClient = null;
            _controller = null;
        }

        private void TrySyncClient()
        {
            if (_uguiManager == null)
            {
                _uguiManager = FindSceneComponent<StreamVideoManager>();
                if (_uguiManager != null)
                {
                    _uguiManager.ClientChanged += OnClientChanged;
                }
            }

            if (_uguiManager != null)
            {
                if (!ReferenceEquals(_boundClient, _uguiManager.Client))
                {
                    BindClient(_uguiManager.Client);
                }

                return;
            }

            if (_uiToolkitApp == null)
            {
                _uiToolkitApp = FindSceneComponent<VideoChatApp>();
            }

            if (_uiToolkitApp != null && !ReferenceEquals(_boundClient, _uiToolkitApp.Client))
            {
                BindClient(_uiToolkitApp.Client);
            }
        }

        private void OnClientChanged(IStreamVideoClient previousClient, IStreamVideoClient currentClient)
        {
            BindClient(currentClient);
        }

        private void BindClient(IStreamVideoClient client)
        {
            _boundClient = client;
            _controller = null;
            _lastError = null;

            if (client == null)
            {
                return;
            }

            try
            {
                _controller = new AudioProcessingDebugController(client);
                _controller.LoadCurrentConfig();
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                Debug.LogException(ex);
            }
        }

        private void OnGUI()
        {
            if (_controller == null)
            {
                return;
            }

            var minDimension = Mathf.Min(Screen.width, Screen.height);
            var scale = Mathf.Max(1f, minDimension / ReferenceWidth);
            var prevMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            try
            {
                var safeArea = Screen.safeArea;
                var scaledRight = (safeArea.xMax) / scale;
                var scaledTop = (Screen.height - safeArea.yMax) / scale;
                var margin = 10f;

                var toggleWidth = 96f;
                var toggleRect = new Rect(scaledRight - toggleWidth - margin, scaledTop + margin, toggleWidth, ButtonHeight);
                if (GUI.Button(toggleRect, _expanded ? "APM [x]" : "APM"))
                {
                    _expanded = !_expanded;
                    if (_expanded)
                    {
                        RunAction(_controller.LoadCurrentConfig);
                    }
                }

                if (!_expanded)
                {
                    return;
                }

                var config = _controller.CurrentConfig;
                var x = scaledRight - PanelWidth - margin;
                var y = toggleRect.yMax + Spacing;
                var rowCount = 7;
                var panelHeight = Spacing + rowCount * (ButtonHeight + Spacing) + (string.IsNullOrEmpty(_lastError) ? 0f : 44f);
                GUI.Box(new Rect(x - Spacing, y - Spacing, PanelWidth + Spacing * 2f, panelHeight), string.Empty);

                if (config != null)
                {
                    DrawToggleButton(ref y, x, config.Enabled ? "APM: ON" : "APM: OFF", config.Enabled, _controller.ToggleEnabled);
                    DrawToggleButton(ref y, x, config.EchoCancellationEnabled ? "Echo: ON" : "Echo: OFF", config.EchoCancellationEnabled, _controller.ToggleEchoCancellation);
                    DrawToggleButton(ref y, x, config.AutoGainEnabled ? "Auto Gain: ON" : "Auto Gain: OFF", config.AutoGainEnabled, _controller.ToggleAutoGain);
                    DrawToggleButton(ref y, x, config.NoiseSuppressionEnabled ? "Noise: ON" : "Noise: OFF", config.NoiseSuppressionEnabled, _controller.ToggleNoiseSuppression);
                    if (GUI.Button(new Rect(x, y, PanelWidth, ButtonHeight), "Noise Lvl: " + config.NoiseSuppressionLevel))
                    {
                        RunAction(_controller.CycleNoiseSuppressionLevel);
                    }

                    y += ButtonHeight + Spacing;
                }

                if (GUI.Button(new Rect(x, y, PanelWidth, ButtonHeight), "Reload"))
                {
                    RunAction(_controller.LoadCurrentConfig);
                }

                y += ButtonHeight + Spacing;

                var prevEnabled = GUI.enabled;
                GUI.enabled = _controller.HasInitialSnapshot;
                if (GUI.Button(new Rect(x, y, PanelWidth, ButtonHeight), "Restore Initial"))
                {
                    RunAction(_controller.RestoreInitialSnapshot);
                }

                GUI.enabled = prevEnabled;
                y += ButtonHeight + Spacing;

                if (!string.IsNullOrEmpty(_lastError))
                {
                    GUI.Label(new Rect(x, y, PanelWidth, 40f), _lastError);
                }
            }
            finally
            {
                GUI.matrix = prevMatrix;
            }
        }

        private void DrawToggleButton(ref float y, float x, string label, bool enabled, Action onClick)
        {
            var prevColor = GUI.backgroundColor;
            GUI.backgroundColor = enabled ? Color.green : Color.red;
            if (GUI.Button(new Rect(x, y, PanelWidth, ButtonHeight), label))
            {
                RunAction(onClick);
            }

            GUI.backgroundColor = prevColor;
            y += ButtonHeight + Spacing;
        }

        private void RunAction(Action action)
        {
            try
            {
                _lastError = null;
                action();
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                Debug.LogException(ex);
            }
        }

        private static T FindSceneComponent<T>() where T : Component
        {
#if UNITY_2023_1_OR_NEWER
            return FindFirstObjectByType<T>();
#else
            return FindObjectOfType<T>();
#endif
        }
    }
}
#endif
