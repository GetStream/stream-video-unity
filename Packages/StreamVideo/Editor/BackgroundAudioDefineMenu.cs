using System;
using System.Collections.Generic;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Platform;
using StreamVideo.EditorTools.DefineSymbols;
using UnityEditor;
using UnityEngine;

namespace StreamVideo.EditorTools
{
    /// <summary>
    /// Turns <see cref="MobileBackgroundAudio.DisableDefine"/> on or off for the Android and iOS players.
    /// Standalone is left alone. A fresh project does not have the define.
    /// </summary>
    public static class BackgroundAudioDefineMenu
    {
        internal static readonly BuildTarget[] PlayerTargets =
        {
            BuildTarget.Android,
            BuildTarget.iOS
        };

        [MenuItem("Tools/" + StreamVideoLowLevelClient.MenuPrefix + "Toggle Mobile Background Audio")]
        public static void ToggleBackgroundAudioDefine()
        {
            var symbols = new UnityDefineSymbolsFactory().CreateDefault();
            var enable = false;
            foreach (var target in PlayerTargets)
            {
                if (!TryIsEnabled(symbols, target))
                {
                    enable = true;
                    break;
                }
            }

            foreach (var target in PlayerTargets)
            {
                try
                {
                    var updated = BackgroundAudioDefineEdit.Apply(symbols.GetScriptingDefineSymbols(target), enable);
                    symbols.SetScriptingDefineSymbols(target, updated);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning("[Stream Video] Could not set " + MobileBackgroundAudio.DisableDefine + " for " +
                                     target + ": " + exception.Message);
                }
            }

            AssetDatabase.SaveAssets();
            Debug.Log(enable
                ? "[Stream Video] Enabled background call audio for Android and iOS."
                : "[Stream Video] Disabled background call audio for Android and iOS with " +
                  MobileBackgroundAudio.DisableDefine + ".");
        }

        private static bool TryIsEnabled(IUnityDefineSymbols symbols, BuildTarget target)
        {
            try
            {
                return BackgroundAudioDefineEdit.IsEnabled(symbols.GetScriptingDefineSymbols(target));
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Stream Video] Could not read scripting defines for " + target + ": " +
                                 exception.Message);
                return false;
            }
        }
    }

    internal static class BackgroundAudioDefineEdit
    {
        public static bool IsEnabled(IEnumerable<string> symbols)
        {
            if (symbols == null)
            {
                return true;
            }

            foreach (var symbol in symbols)
            {
                if (symbol != null && symbol.Trim() == MobileBackgroundAudio.DisableDefine)
                {
                    return false;
                }
            }

            return true;
        }

        public static List<string> Apply(IEnumerable<string> symbols, bool enabled)
        {
            var result = new List<string>();
            if (symbols != null)
            {
                foreach (var symbol in symbols)
                {
                    if (string.IsNullOrWhiteSpace(symbol))
                    {
                        continue;
                    }

                    if (symbol.Trim() == MobileBackgroundAudio.DisableDefine)
                    {
                        continue;
                    }

                    result.Add(symbol);
                }
            }

            if (!enabled)
            {
                result.Add(MobileBackgroundAudio.DisableDefine);
            }

            return result;
        }
    }
}
