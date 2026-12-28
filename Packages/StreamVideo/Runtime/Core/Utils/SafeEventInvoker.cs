using System;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Libs.Logs;
using UnityEngine;

namespace StreamVideo.Core.Utils
{
    internal static class SafeEventInvoker
    {
        public static void SafeInvoke(this Action handler, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((Action)subscriber).Invoke();
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke<T>(this Action<T> handler, T arg, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((Action<T>)subscriber).Invoke(arg);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this ConnectHandler handler, IStreamVideoUser localUser, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((ConnectHandler)subscriber).Invoke(localUser);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this DisconnectedHandler handler, DisconnectReason reason, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((DisconnectedHandler)subscriber).Invoke(reason);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this CallHandler handler, IStreamCall call, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((CallHandler)subscriber).Invoke(call);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this ParticipantJoinedHandler handler, IStreamVideoCallParticipant participant,
            ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((ParticipantJoinedHandler)subscriber).Invoke(participant);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this ParticipantLeftHandler handler, string sessionId, string userId, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((ParticipantLeftHandler)subscriber).Invoke(sessionId, userId);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this ParticipantTrackChangedHandler handler,
            IStreamVideoCallParticipant participant, IStreamTrack track, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((ParticipantTrackChangedHandler)subscriber).Invoke(participant, track);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this ParticipantPublishedMediaStateChangedHandler handler,
            IStreamVideoCallParticipant participant, ParticipantMediaTrackKind trackKind, bool isEnabled, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((ParticipantPublishedMediaStateChangedHandler)subscriber).Invoke(participant, trackKind,
                        isEnabled);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this DominantSpeakerChangedHandler handler,
            IStreamVideoCallParticipant currentDominantSpeaker, IStreamVideoCallParticipant previousDominantSpeaker,
            ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((DominantSpeakerChangedHandler)subscriber).Invoke(currentDominantSpeaker, previousDominantSpeaker);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this CallReactionAddedHandler handler, Reaction reaction,
            IStreamVideoCallParticipant participant, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((CallReactionAddedHandler)subscriber).Invoke(reaction, participant);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this StreamTrackStateChangeHandler handler, bool isEnabled, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((StreamTrackStateChangeHandler)subscriber).Invoke(isEnabled);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this DeviceEnabledChangeHandler handler, bool isEnabled, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((DeviceEnabledChangeHandler)subscriber).Invoke(isEnabled);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke<TDeviceInfo>(this SelectedDeviceChangeHandler<TDeviceInfo> handler,
            TDeviceInfo previousDevice, TDeviceInfo currentDevice, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((SelectedDeviceChangeHandler<TDeviceInfo>)subscriber).Invoke(previousDevice, currentDevice);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        public static void SafeInvoke(this SelectedOutputRouteChangeHandler handler,
            AudioOutputRoute previousRoute, AudioOutputRoute currentRoute, ILogs logs)
        {
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((SelectedOutputRouteChangeHandler)subscriber).Invoke(previousRoute, currentRoute);
                }
                catch (Exception e)
                {
                    LogHandlerException(logs, e);
                }
            }
        }

        private static void LogHandlerException(ILogs logs, Exception exception)
        {
            var message = $"Unhandled exception in event handler: {exception}";
            if (logs != null)
            {
                logs.Error(message);
                return;
            }

            Debug.LogError(message);
        }
    }
}
