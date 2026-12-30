using System;
using System.Linq;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.ExampleProject.UI.Devices;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace StreamVideo.ExampleProject.UI.Screens
{
    /// <summary>
    /// The main screen where a use can create a call or join
    /// </summary>
    public class MainScreenView : BaseScreenView<CallScreenView.ShowArgs>
    {
        /// <summary>
        /// Arguments required to initialize this screen when showing
        /// </summary>
        public readonly struct ShowArgs
        {
        }

        public void Show() => base.Show(new CallScreenView.ShowArgs());

        protected override void OnInit()
        {
            _joinBtn.onClick.AddListener(OnJoinCallButtonClicked);
            _createBtn.onClick.AddListener(OnCreateAndJoinCallButtonClicked);

            VideoManager.SetAudioREDundancyEncoding(_audioRedToggle.isOn);
            VideoManager.SetAudioDtx(_audioDtxToggle.isOn);
            _audioRedToggle.onValueChanged.AddListener(VideoManager.SetAudioREDundancyEncoding);
            _audioDtxToggle.onValueChanged.AddListener(VideoManager.SetAudioDtx);
            VideoManager.ClientChanged += OnClientChanged;
            
            _cameraPanel.Init(VideoManager.Client, UIManager);
            _microphonePanel.Init(VideoManager.Client, UIManager);

            // Upright camera preview that stays valid across camera switches and calls, and is rebound if the client is recreated
            _localCameraImage.texture = VideoManager.Client.VideoDeviceManager.GetLocalPreviewTexture();
        }

        protected void OnDestroy()
        {
            if (VideoManager != null)
            {
                VideoManager.ClientChanged -= OnClientChanged;
            }
        }
        
        protected override void OnShow(CallScreenView.ShowArgs showArgs)
        {
            // Notify child components
            _cameraPanel.NotifyParentShow();
            _microphonePanel.NotifyParentShow();
        }

        protected override void OnHide()
        {
            // Notify child components
            _cameraPanel.NotifyParentHide();
            _microphonePanel.NotifyParentHide();
        }

        [SerializeField]
        private Button _joinBtn;

        [SerializeField]
        private Button _createBtn;

        [SerializeField]
        private TMP_InputField _joinCallIdInput;

        [SerializeField]
        private RawImage _localCameraImage;

        [SerializeField]
        private Toggle _audioRedToggle;

        [SerializeField]
        private Toggle _audioDtxToggle;

        [SerializeField]
        private CameraMediaDevicePanel _cameraPanel;

        [SerializeField]
        private MicrophoneMediaDevicePanel _microphonePanel;

        private WebCamDevice _defaultCamera;
        private string _defaultMicrophoneDeviceName;
        private bool _isProcessing;

        private void OnClientChanged(IStreamVideoClient previousClient, IStreamVideoClient currentClient)
        {
            if (currentClient == null)
            {
                _localCameraImage.texture = null;
                return;
            }

            _cameraPanel.SetClient(currentClient);
            _microphonePanel.SetClient(currentClient);
            _localCameraImage.texture = currentClient.VideoDeviceManager.GetLocalPreviewTexture();
        }

        private void SetAudioConfigTogglesInteractable(bool interactable)
        {
            if (_audioRedToggle != null)
            {
                _audioRedToggle.interactable = interactable;
            }

            if (_audioDtxToggle != null)
            {
                _audioDtxToggle.interactable = interactable;
            }
        }

        private async void OnJoinCallButtonClicked()
        {
            if (_isProcessing)
            {
                return;
            }

            _isProcessing = true;
            SetAudioConfigTogglesInteractable(false);
            try
            {
                if (string.IsNullOrEmpty(_joinCallIdInput.text))
                {
                    Debug.LogError("`Call ID` is required when trying to join a call");
                    return;
                }

                await VideoManager.JoinAsync(_joinCallIdInput.text, create: false);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                _isProcessing = false;
                SetAudioConfigTogglesInteractable(true);
            }
        }

        private async void OnCreateAndJoinCallButtonClicked()
        {
            if (_isProcessing)
            {
                return;
            }

            _isProcessing = true;
            SetAudioConfigTogglesInteractable(false);
            try
            {
                var callId = await CreateRandomCallId();
                await VideoManager.JoinAsync(callId, create: true);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                _isProcessing = false;
                SetAudioConfigTogglesInteractable(true);
            }
        }

        private async Task<string> CreateRandomCallId()
        {
            var length = 3;
            var smallSet = true;
            for (var i = 0; i < 10; i++)
            {
                var callId = GenerateShortId(length, smallSet);
                var isAvailable = await VideoManager.IsCallIdAvailableToTake(callId);
                if (isAvailable)
                {
                    return callId;
                }
                
                #if STREAM_DEBUG_ENABLED
                Debug.LogWarning($"Failed to generate a unique call ID: {callId}, trying again...");
                #endif

                if (i > 3)
                {
                    length = 6;
                }

                if (i > 5)
                {
                    length = 8;
                    smallSet = false;
                }
                
            }
            
            throw new Exception("Failed to generate a unique call ID");
        }

        public static string GenerateShortId(int length = 8, bool smallSet = false)
        {
            // Some symbols, very close visually, are removed like: (1, l, I) or (O, 0)
            const string chars = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789SBZGUV";
            const string charsSmallSet = "abcdefghjkmnpqrstuvwxyz1234567890";

            var symbols = smallSet ? charsSmallSet : chars;
            var random = new System.Random();
    
            return new string(Enumerable.Repeat(symbols, length)
                .Select(s => s[random.Next(s.Length)]).ToArray());
        }
    }
}