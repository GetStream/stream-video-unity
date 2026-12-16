package io.getstream.video.unity.adbtest;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/**
 * Sample-only receiver for the call-recovery hook. Nothing registers it unless the
 * UI Toolkit sample is built with STREAM_VIDEO_ADB_TEST_HOOK. No manifest component.
 */
public final class AdbTestReceiver extends BroadcastReceiver {
    public interface Listener {
        void onReceive(Intent intent);
    }

    private volatile Listener listener;

    public void setListener(Listener listener) {
        this.listener = listener;
    }

    @Override
    public void onReceive(Context context, Intent intent) {
        Listener current = listener;
        if (current != null && intent != null) {
            current.onReceive(intent);
        }
    }
}
