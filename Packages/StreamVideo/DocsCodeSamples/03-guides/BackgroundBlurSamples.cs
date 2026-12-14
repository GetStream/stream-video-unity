using StreamVideo.Core;
using StreamVideo.Core.StatefulModels;
using UnityEngine;
using UnityEngine.UIElements;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class BlurControls
    {
        public void Bind(IStreamCall call, Button effectsButton, Button blurOffButton, Button blurOnButton)
        {
            _call = call;
            _effectsButton = effectsButton;
            _blurOffButton = blurOffButton;
            _blurOnButton = blurOnButton;

            _blurOffButton.clicked += () => SetBlur(null);
            _blurOnButton.clicked += () => SetBlur(BackgroundFilter.Blur());

            UpdateBlurControls();
        }

        private void SetBlur(BackgroundFilter filter)
        {
            if (_call == null)
            {
                return;
            }

            _call.SetBackgroundFilter(filter);
            UpdateBlurControls();
        }

        private void UpdateBlurControls()
        {
            var available = _call != null && _call.IsBackgroundFilterSupported;
            _effectsButton.style.display = available ? DisplayStyle.Flex : DisplayStyle.None;
            if (!available)
            {
                return;
            }

            var blurOn = _call.ActiveBackgroundFilter != null;
            _blurOffButton.EnableInClassList("selected", !blurOn);
            _blurOnButton.EnableInClassList("selected", blurOn);
        }

        public void SubscribeToPerformance()
        {
            _call.BackgroundFilterPerformanceChanged += OnBlurPerformanceChanged;
        }

        private void OnBlurPerformanceChanged(BackgroundFilterPerformance performance)
        {
            if (performance.Degraded)
            {
                Debug.LogWarning($"Background blur degraded: {performance.Reason}");
            }
        }

        private IStreamCall _call;
        private Button _effectsButton;
        private Button _blurOffButton;
        private Button _blurOnButton;
    }
}
