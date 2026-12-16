package io.getstream.video.unity;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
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
    private boolean foregroundStarted;

    public static boolean isRunning() {
        return running;
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        try {
            Notification notification = buildNotification();
            if (Build.VERSION.SDK_INT >= 30) {
                startForeground(NOTIFICATION_ID, notification, FOREGROUND_SERVICE_TYPE_MICROPHONE);
            } else {
                startForeground(NOTIFICATION_ID, notification);
            }

            foregroundStarted = true;
            running = true;
        } catch (RuntimeException error) {
            Log.e(TAG, "Unable to keep the microphone running in the background.", error);
            running = false;
            stopSelf();
        }

        return START_NOT_STICKY;
    }

    @Override
    @SuppressWarnings("deprecation")
    public void onDestroy() {
        running = false;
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

        int icon = getApplicationInfo().icon;
        if (icon == 0) {
            icon = android.R.drawable.ic_btn_speak_now;
        }

        Notification.Builder builder = Build.VERSION.SDK_INT >= 26
                ? new Notification.Builder(this, CHANNEL_ID)
                : new Notification.Builder(this);
        builder.setSmallIcon(icon)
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
