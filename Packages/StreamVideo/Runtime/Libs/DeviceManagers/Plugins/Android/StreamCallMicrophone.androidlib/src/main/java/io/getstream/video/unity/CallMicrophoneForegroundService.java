package io.getstream.video.unity;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.os.Build;
import android.os.IBinder;
import android.util.Log;

/**
 * Microphone foreground service for an active call. Keeps capture legal while the app is
 * backgrounded. It does not place a cellular call and it does not enter picture-in-picture.
 */
public final class CallMicrophoneForegroundService extends Service {
    public static final String TAG = "StreamCallMic";

    private static final int NOTIFICATION_ID = 481263;
    private static final String CHANNEL_ID = "io.getstream.video.unity.call_microphone";
    // ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE, API 30.
    private static final int FOREGROUND_SERVICE_TYPE_MICROPHONE = 128;

    private static volatile boolean running;
    private static volatile boolean keepAlive;
    private static volatile boolean taskRemoved;
    // startForeground threw. A start that has not reached onStartCommand yet leaves this false
    // so the caller can retry. Cleared when a start is requested, when it succeeds, and on stop.
    private static volatile boolean startFailed;
    private static volatile Context appContext;
    private boolean foregroundStarted;

    public static boolean isRunning() {
        return running;
    }

    public static boolean hasStartFailed() {
        return startFailed;
    }

    public static boolean isTaskRemoved() {
        return taskRemoved;
    }

    public static void clearTaskRemoved() {
        taskRemoved = false;
    }

    /** Records a pending start for callers that launch the service themselves. */
    public static void requestStart() {
        if (taskRemoved) {
            return;
        }

        startFailed = false;
        keepAlive = true;
    }

    /**
     * Returns true when Android accepts the request, before {@code onStartCommand} runs.
     * Keep the ComponentName-returning Android calls here so Unity only needs a boolean JNI call.
     * Does nothing after the task is removed until {@link #clearTaskRemoved()}.
     */
    public static boolean requestStart(Context context) {
        requestStart();
        if (isTaskRemoved() || !keepAlive) {
            return false;
        }

        try {
            Intent intent = new Intent(context, CallMicrophoneForegroundService.class);
            ComponentName component = Build.VERSION.SDK_INT >= 26
                    ? context.startForegroundService(intent)
                    : context.startService(intent);
            if (component == null) {
                throw new IllegalStateException("Android could not resolve the call microphone service.");
            }
            return true;
        } catch (RuntimeException error) {
            keepAlive = false;
            throw error;
        }
    }

    /**
     * Drops the request and stops the service when this process still has a context for it.
     * A start that has not reached {@code onStartCommand} yet is cancelled there.
     */
    public static void requestStop() {
        keepAlive = false;
        running = false;
        startFailed = false;
        Context context = appContext;
        if (context != null) {
            context.stopService(new Intent(context, CallMicrophoneForegroundService.class));
        }
    }

    @Override
    public void onCreate() {
        super.onCreate();
        appContext = getApplicationContext();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        // startForegroundService crashes the process if onStartCommand does not call
        // startForeground. A stop that won the race still has to post the notification,
        // then remove it.
        try {
            Notification notification = buildNotification();
            if (Build.VERSION.SDK_INT >= 30) {
                startForeground(NOTIFICATION_ID, notification, FOREGROUND_SERVICE_TYPE_MICROPHONE);
            } else {
                startForeground(NOTIFICATION_ID, notification);
            }

            foregroundStarted = true;
        } catch (RuntimeException error) {
            Log.e(TAG, "Unable to keep the microphone running in the background.", error);
            running = false;
            keepAlive = false;
            startFailed = true;
            stopSelf();
            return START_NOT_STICKY;
        }

        if (!keepAlive) {
            running = false;
            stopSelf();
            return START_NOT_STICKY;
        }

        running = true;
        startFailed = false;
        return START_NOT_STICKY;
    }

    @Override
    public void onTaskRemoved(Intent rootIntent) {
        // stopWithTask is left unset so this runs. Setting that flag stops the service
        // without this callback, and a start already in flight would see keepAlive and stay up.
        // taskRemoved also blocks a later player tick from starting the service again
        // before the process dies. Coming back to the app clears it.
        taskRemoved = true;
        keepAlive = false;
        running = false;
        stopSelf();
        super.onTaskRemoved(rootIntent);
    }

    @Override
    @SuppressWarnings("deprecation")
    public void onDestroy() {
        running = false;
        appContext = null;
        if (foregroundStarted) {
            foregroundStarted = false;
            if (Build.VERSION.SDK_INT >= 24) {
                stopForeground(STOP_FOREGROUND_REMOVE);
            } else {
                stopForeground(true);
            }
        }

        super.onDestroy();
    }

    @SuppressWarnings("deprecation")
    private Notification buildNotification() {
        if (Build.VERSION.SDK_INT >= 26) {
            NotificationManager manager = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
            if (manager != null) {
                NotificationChannel channel = new NotificationChannel(
                        CHANNEL_ID,
                        "Calls",
                        NotificationManager.IMPORTANCE_LOW);
                channel.setDescription("Keeps the microphone available while a call is in the background.");
                manager.createNotificationChannel(channel);
            }
        }

        Notification.Builder builder = Build.VERSION.SDK_INT >= 26
                ? new Notification.Builder(this, CHANNEL_ID)
                : new Notification.Builder(this);
        // Status-bar icons must be a white silhouette. The launcher icon is often an adaptive
        // icon, and startForeground crashes or stops the service when that is used here.
        builder.setSmallIcon(R.drawable.ic_stream_call_mic)
                .setContentTitle("Call in progress")
                .setContentText("Audio continues in the background")
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .setCategory(Notification.CATEGORY_CALL);

        Intent launch = getPackageManager().getLaunchIntentForPackage(getPackageName());
        if (launch != null) {
            int pendingFlags = PendingIntent.FLAG_UPDATE_CURRENT;
            if (Build.VERSION.SDK_INT >= 23) {
                pendingFlags |= PendingIntent.FLAG_IMMUTABLE;
            }

            builder.setContentIntent(PendingIntent.getActivity(this, 0, launch, pendingFlags));
        }

        return builder.build();
    }
}
