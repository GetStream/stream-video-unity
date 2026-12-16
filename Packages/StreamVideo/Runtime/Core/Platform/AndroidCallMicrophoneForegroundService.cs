#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using StreamVideo.Libs.Logs;
using UnityEngine;
using UnityEngine.Android;

namespace StreamVideo.Core.Platform
{
    /// <summary>
    /// Starts <c>io.getstream.video.unity.CallMicrophoneForegroundService</c> for the life of a call.
    /// The service type is microphone only. Video keeps suspending, and this does not place a cellular call
    /// or enter picture-in-picture.
    /// </summary>
    internal sealed class AndroidCallMicrophoneForegroundService : ICallMicrophoneForegroundService
    {
        private const string ServiceClassName = "io.getstream.video.unity.CallMicrophoneForegroundService";

        public AndroidCallMicrophoneForegroundService(ILogs logs)
        {
            _logs = logs ?? throw new ArgumentNullException(nameof(logs));
        }

        public bool IsRunning
        {
            get
            {
                try
                {
                    using (var service = new AndroidJavaClass(ServiceClassName))
                    {
                        return service.CallStatic<bool>("isRunning");
                    }
                }
                catch (Exception exception)
                {
                    LogFailureOnce(exception);
                    return false;
                }
            }
        }

        public bool HasStartFailed
        {
            get
            {
                try
                {
                    using (var service = new AndroidJavaClass(ServiceClassName))
                    {
                        return service.CallStatic<bool>("hasStartFailed");
                    }
                }
                catch (Exception exception)
                {
                    LogFailureOnce(exception);
                    return false;
                }
            }
        }

        public bool Start()
        {
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                if (!_loggedPermission)
                {
                    _loggedPermission = true;
                    _logs.Warning(
                        "Microphone permission is not granted, so Android cannot keep capturing in the background.");
                }

                return false;
            }

            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var service = new AndroidJavaClass(ServiceClassName))
                {
                    if (activity == null)
                    {
                        LogFailureOnce(new InvalidOperationException(
                            "No Android activity is available, so the call microphone service was not started."));
                        return false;
                    }

                    // The task swipe sets this. A later tick must not post the notification again
                    // while the process is still exiting. Resume clears it.
                    if (service.CallStatic<bool>("isTaskRemoved"))
                    {
                        return false;
                    }

                    // Accepted as soon as the process asks Android to start it. onStartCommand sets
                    // isRunning later, and a leave in that gap still has to stop the service.
                    service.CallStatic("requestStart");
                    try
                    {
                        using (var intent = new AndroidJavaObject("android.content.Intent", activity, service))
                        {
                            if (SdkInt() >= 26)
                            {
                                activity.Call("startForegroundService", intent);
                            }
                            else
                            {
                                activity.Call("startService", intent);
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        try
                        {
                            service.CallStatic("requestStop");
                        }
                        catch (Exception stopException)
                        {
                            _logs.Exception(stopException);
                        }

                        LogFailureOnce(exception);
                        return false;
                    }

                    _loggedPermission = false;
                    _loggedFailure = false;
                    _logs.Info("Started the Android microphone foreground service.");
                    return true;
                }
            }
            catch (Exception exception)
            {
                LogFailureOnce(exception);
                return false;
            }
        }

        public void NotifyApplicationResumed()
        {
            try
            {
                using (var service = new AndroidJavaClass(ServiceClassName))
                {
                    service.CallStatic("clearTaskRemoved");
                }
            }
            catch (Exception exception)
            {
                _logs.Exception(exception);
            }
        }

        public void Stop()
        {
            try
            {
                // requestStop does not need the activity. The activity is null when the task is
                // already gone, and the service still has to be asked to stop.
                using (var service = new AndroidJavaClass(ServiceClassName))
                {
                    service.CallStatic("requestStop");
                    _logs.Info("Stopped the Android microphone foreground service.");
                }
            }
            catch (Exception exception)
            {
                _logs.Exception(exception);
            }
        }

        private void LogFailureOnce(Exception exception)
        {
            if (_loggedFailure)
            {
                return;
            }

            _loggedFailure = true;
            _logs.Exception(exception);
        }

        private static int SdkInt()
        {
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
            {
                return version.GetStatic<int>("SDK_INT");
            }
        }

        private readonly ILogs _logs;
        private bool _loggedPermission;
        private bool _loggedFailure;
    }
}
#endif
