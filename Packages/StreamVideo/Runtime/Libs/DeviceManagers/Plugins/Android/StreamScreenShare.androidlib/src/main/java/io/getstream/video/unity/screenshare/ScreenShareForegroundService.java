package io.getstream.video.unity.screenshare;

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

/**
 * Media-projection foreground service. Capture starts only after startForeground returns.
 */
public final class ScreenShareForegroundService extends Service {
    private static final int NOTIFICATION_ID = 43534;
    private static final String CHANNEL_ID = "io.getstream.video.unity.screen_share";
    // ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
    private static final int FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION = 32;
    private static final String ACTION_STOP = "io.getstream.video.unity.CANCEL_SCREEN_SHARE";

    private static volatile boolean running;
    private static volatile boolean keepAlive;
    private static volatile boolean startFailed;
    private static volatile boolean stopRequested;
    private static volatile Context appContext;
    private boolean foregroundStarted;

    public static boolean isRunning() {
        return running;
    }

    public static boolean hasStartFailed() {
        return startFailed;
    }

    public static boolean requestStart(Context context) {
        startFailed = false;
        keepAlive = true;
        stopRequested = false;
        try {
            Intent intent = new Intent(context, ScreenShareForegroundService.class);
            ComponentName component = Build.VERSION.SDK_INT >= 26
                    ? context.startForegroundService(intent)
                    : context.startService(intent);
            return component != null;
        } catch (RuntimeException error) {
            keepAlive = false;
            startFailed = true;
            return false;
        }
    }

    public static void requestStop() {
        keepAlive = false;
        running = false;
        startFailed = false;
        Context context = appContext;
        if (context != null) {
            context.stopService(new Intent(context, ScreenShareForegroundService.class));
        }
    }

    public static void requestNotificationStop() {
        stopRequested = true;
        requestStop();
    }

    public static boolean consumeStopRequested() {
        boolean requested = stopRequested;
        stopRequested = false;
        return requested;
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
        if (intent != null && ACTION_STOP.equals(intent.getAction())) {
            requestNotificationStop();
            return START_NOT_STICKY;
        }

        try {
            Notification notification = buildNotification();
            if (Build.VERSION.SDK_INT >= 29) {
                startForeground(NOTIFICATION_ID, notification, FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION);
            } else {
                startForeground(NOTIFICATION_ID, notification);
            }
            foregroundStarted = true;
        } catch (RuntimeException error) {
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
        keepAlive = false;
        running = false;
        ScreenShareCapture.stop();
        stopSelf();
        super.onTaskRemoved(rootIntent);
    }

    @Override
    public void onDestroy() {
        running = false;
        appContext = null;
        ScreenShareCapture.stop();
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
                        "Screen share",
                        NotificationManager.IMPORTANCE_LOW);
                channel.setDescription("Sharing this device's screen in a call.");
                manager.createNotificationChannel(channel);
            }
        }

        Notification.Builder builder = Build.VERSION.SDK_INT >= 26
                ? new Notification.Builder(this, CHANNEL_ID)
                : new Notification.Builder(this);
        builder.setSmallIcon(R.drawable.ic_stream_screen_share)
                .setContentTitle("Screen sharing")
                .setContentText("Tap stop to end the screen share")
                .setOngoing(true)
                .setOnlyAlertOnce(true);

        Intent stop = new Intent(this, ScreenShareStopReceiver.class);
        stop.setAction(ACTION_STOP);
        int pendingFlags = PendingIntent.FLAG_UPDATE_CURRENT;
        if (Build.VERSION.SDK_INT >= 23) {
            pendingFlags |= PendingIntent.FLAG_IMMUTABLE;
        }
        builder.addAction(0, "Stop", PendingIntent.getBroadcast(this, 0, stop, pendingFlags));
        return builder.build();
    }
}
