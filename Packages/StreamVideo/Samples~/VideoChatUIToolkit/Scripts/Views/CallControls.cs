using System;
using UnityEngine.UIElements;

namespace StreamVideo.ExampleProject.UIToolkit.Views
{
    internal static class CallControls
    {
        /// <summary>
        /// Reflect the device enabled and availability state on a round toggle button.
        /// When unavailable (for example, capture permission denied), the button is shown off and disabled.
        /// </summary>
        public static void UpdateDeviceButton(Button button, VisualElement icon, bool isEnabled, string onIconClass,
            string offIconClass, bool isAvailable = true)
        {
            var effectiveEnabled = isAvailable && isEnabled;
            button.SetEnabled(isAvailable);
            button.EnableInClassList("is-off", !effectiveEnabled);
            button.EnableInClassList("is-unavailable", !isAvailable);
            icon.EnableInClassList(onIconClass, effectiveEnabled);
            icon.EnableInClassList(offIconClass, !effectiveEnabled);
        }

        /// <summary>
        /// Toggles a capture device only when capture permission is granted.
        /// If permission is denied, ensures the device stays off without toggling it on.
        /// </summary>
        public static bool TryToggleDevice(bool hasPermission, bool currentEnabled, Action<bool> setEnabled)
        {
            if (!hasPermission)
            {
                if (currentEnabled)
                {
                    setEnabled(false);
                }

                return false;
            }

            setEnabled(!currentEnabled);
            return true;
        }
    }
}
