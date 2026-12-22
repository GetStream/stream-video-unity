package io.getstream.video.unity.screenshare;

import android.app.Activity;
import android.content.Intent;

/**
 * Holds one MediaProjection consent result. Android 14 tokens are single-use, so the
 * result is cleared after capture starts and is never reused across stops.
 */
public final class ScreenShareConsent {
    public static final int STATE_PENDING = 0;
    public static final int STATE_GRANTED = 1;
    public static final int STATE_DENIED = 2;

    private static volatile int state = STATE_DENIED;
    private static volatile int resultCode = Activity.RESULT_CANCELED;
    private static volatile Intent resultData;

    private ScreenShareConsent() {
    }

    public static void reset() {
        state = STATE_PENDING;
        resultCode = Activity.RESULT_CANCELED;
        resultData = null;
    }

    public static void launch(Activity activity) {
        reset();
        Intent intent = new Intent(activity, ScreenShareConsentActivity.class);
        activity.startActivity(intent);
    }

    public static int getState() {
        return state;
    }

    public static int getResultCode() {
        return resultCode;
    }

    public static Intent getResultData() {
        return resultData;
    }

    public static void clear() {
        resultCode = Activity.RESULT_CANCELED;
        resultData = null;
    }

    public static void cancel() {
        resultCode = Activity.RESULT_CANCELED;
        resultData = null;
        if (state == STATE_PENDING) {
            state = STATE_DENIED;
        }
    }

    static void complete(int code, Intent data) {
        if (code == Activity.RESULT_OK && data != null) {
            resultCode = code;
            resultData = data;
            state = STATE_GRANTED;
            return;
        }

        resultCode = Activity.RESULT_CANCELED;
        resultData = null;
        state = STATE_DENIED;
    }
}
