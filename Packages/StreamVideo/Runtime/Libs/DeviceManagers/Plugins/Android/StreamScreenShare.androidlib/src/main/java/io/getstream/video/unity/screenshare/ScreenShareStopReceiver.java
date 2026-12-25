package io.getstream.video.unity.screenshare;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

public final class ScreenShareStopReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        ScreenShareForegroundService.requestNotificationStop();
    }
}
