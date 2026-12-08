using System;
using System.Collections;
using StreamVideo.Libs.Utils;
using UnityEngine;

namespace StreamVideo.Libs.VideoClientInstanceRunner
{
    /// <summary>
    /// Wrapper to hide the <see cref="UnityStreamVideoClientRunner"/> from Unity's inspector dropdowns and Unity search functions like Object.FindObjectsOfType<MonoBehaviour>(); 
    /// </summary>
    public sealed class StreamMonoBehaviourWrapper
    {
        /// <summary>
        /// This is a MonoBehaviour wrapper that will pass Unity Engine callbacks to the Stream Video Client
        /// </summary>
        public sealed class UnityStreamVideoClientRunner : MonoBehaviour, IStreamVideoClientRunner
        {
            public void RunClientInstance(IStreamVideoClientEventsListener streamVideoInstance)
            {
                if (!Application.isPlaying)
                {
                    Debug.LogWarning($"Application is not playing. The MonoBehaviour {nameof(UnityStreamVideoClientRunner)} wrapper will not execute." +
                              $" You need to call Stream Video Client's {nameof(IStreamVideoClientEventsListener.Update)} and {nameof(IStreamVideoClientEventsListener.Destroy)} by yourself");
                    gameObject.SmartDestroy();
                    return;
                }
                
                BindClient(streamVideoInstance, startCoroutines: true);
                
#if STREAM_DEBUG_ENABLED
                Debug.Log($"Run Stream Video Client - coroutines started");
#endif
            }

            internal bool HasRunningUpdateCoroutine => _updateCoroutine != null;

            internal void BindClient(IStreamVideoClientEventsListener streamVideoInstance, bool startCoroutines)
            {
                _streamVideoInstance = streamVideoInstance ?? throw new ArgumentNullException(nameof(streamVideoInstance));
                if (_streamVideoInstance is IStreamClientCoroutineHost coroutineHost)
                {
                    coroutineHost.AttachCoroutineRunner(this);
                }

                _streamVideoInstance.Destroyed += OnStreamVideoInstanceDestroyed;
                if (!startCoroutines)
                {
                    return;
                }

                _updateCoroutine = StartCoroutine(UpdateCoroutine());

                //StreamTodo: should not be needed in the future thanks to this PR: https://github.com/Unity-Technologies/com.unity.webrtc/pull/977
                var webRtcCoroutine = streamVideoInstance.WebRTCUpdateCoroutine();
                if (webRtcCoroutine != null)
                {
                    _webRtcUpdateCoroutine = StartCoroutine(webRtcCoroutine);
                }
            }

            private IStreamVideoClientEventsListener _streamVideoInstance;
            private Coroutine _updateCoroutine;
            private Coroutine _webRtcUpdateCoroutine;

            // Called by Unity
            private void Awake()
            {
                DontDestroyOnLoad(gameObject);
            }

            // Called by Unity
            internal void OnDestroy()
            {
                if (_streamVideoInstance is IStreamClientCoroutineHost coroutineHost)
                {
                    coroutineHost.AttachCoroutineRunner(null);
                }

                if (_streamVideoInstance == null)
                {
                    return;
                }

                _streamVideoInstance.Destroyed -= OnStreamVideoInstanceDestroyed;
                StopRunnerCoroutines();
                _streamVideoInstance.Destroy();
                _streamVideoInstance = null;
            }

            private void OnApplicationPause(bool pauseStatus)
            {
                _streamVideoInstance?.OnApplicationPause(pauseStatus);
            }

            internal IEnumerator UpdateCoroutine()
            {
                while (_streamVideoInstance != null)
                {
                    try
                    {
                        _streamVideoInstance.Update();
                    }
                    catch (Exception e)
                    {
                        Debug.LogError($"Unhandled exception in StreamVideoClient.Update: {e}");
                    }

                    yield return null;
                }
            }

            private void OnStreamVideoInstanceDestroyed()
            {
                if (_streamVideoInstance == null)
                {
                    return;
                }

                _streamVideoInstance.Destroyed -= OnStreamVideoInstanceDestroyed;
                _streamVideoInstance = null;
                
                StopRunnerCoroutines();

#if STREAM_DEBUG_ENABLED
                Debug.Log($"Stream Video Client Disposed - destroy {nameof(UnityStreamVideoClientRunner)} instance");
#endif
                gameObject.SmartDestroy();
            }

            private void StopRunnerCoroutines()
            {
                if (_updateCoroutine != null)
                {
                    StopCoroutine(_updateCoroutine);
                    _updateCoroutine = null;
                }

                if (_webRtcUpdateCoroutine != null)
                {
                    StopCoroutine(_webRtcUpdateCoroutine);
                    _webRtcUpdateCoroutine = null;
                }
            }

        }
    }
}
