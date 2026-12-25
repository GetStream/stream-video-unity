package io.getstream.video.unity.screenshare;

import android.app.Activity;
import android.content.Intent;

import java.lang.ref.WeakReference;

/**
 * Holds one MediaProjection consent result. Android 14 tokens are single-use, so the
 * result is cleared after capture starts and is never reused across stops.
 */
public final class ScreenShareConsent {
    public static final int STATE_PENDING = 0;
    public static final int STATE_GRANTED = 1;
    public static final int STATE_DENIED = 2;

    static final String EXTRA_GENERATION = "io.getstream.video.unity.screenshare.CONSENT_GENERATION";

    private static final Object LOCK = new Object();

    private static int state = STATE_DENIED;
    private static int resultCode = Activity.RESULT_CANCELED;
    private static Intent resultData;
    private static long generation;
    private static WeakReference<ScreenShareConsentActivity> activeActivity;

    private ScreenShareConsent() {
    }

    public static void reset() {
        ScreenShareConsentActivity previousActivity;
        synchronized (LOCK) {
            generation++;
            state = STATE_PENDING;
            resultCode = Activity.RESULT_CANCELED;
            resultData = null;
            previousActivity = takeActiveActivityLocked();
        }
        finishActivitySafely(previousActivity);
    }

    public static void launch(Activity activity) {
        long attemptGeneration;
        ScreenShareConsentActivity previousActivity;
        synchronized (LOCK) {
            attemptGeneration = ++generation;
            state = STATE_PENDING;
            resultCode = Activity.RESULT_CANCELED;
            resultData = null;
            previousActivity = takeActiveActivityLocked();
        }
        finishActivitySafely(previousActivity);

        if (activity == null) {
            complete(attemptGeneration, Activity.RESULT_CANCELED, null);
            return;
        }

        Intent intent = new Intent(activity, ScreenShareConsentActivity.class);
        intent.putExtra(EXTRA_GENERATION, attemptGeneration);
        try {
            activity.startActivity(intent);
        } catch (RuntimeException exception) {
            complete(attemptGeneration, Activity.RESULT_CANCELED, null);
            throw exception;
        }
    }

    public static int getState() {
        synchronized (LOCK) {
            return state;
        }
    }

    public static int getResultCode() {
        synchronized (LOCK) {
            return resultCode;
        }
    }

    public static Intent getResultData() {
        synchronized (LOCK) {
            return resultData;
        }
    }

    public static void clear() {
        synchronized (LOCK) {
            resultCode = Activity.RESULT_CANCELED;
            resultData = null;
        }
    }

    public static void cancel() {
        ScreenShareConsentActivity activityToFinish;
        synchronized (LOCK) {
            generation++;
            resultCode = Activity.RESULT_CANCELED;
            resultData = null;
            state = STATE_DENIED;
            activityToFinish = takeActiveActivityLocked();
        }
        finishActivitySafely(activityToFinish);
    }

    static boolean attach(ScreenShareConsentActivity activity, long attemptGeneration) {
        synchronized (LOCK) {
            if (attemptGeneration == 0L || attemptGeneration != generation || state != STATE_PENDING) {
                return false;
            }
            activeActivity = new WeakReference<>(activity);
            return true;
        }
    }

    static void detach(ScreenShareConsentActivity activity) {
        synchronized (LOCK) {
            if (activeActivity != null && activeActivity.get() == activity) {
                activeActivity = null;
            }
        }
    }

    static void complete(long attemptGeneration, int code, Intent data) {
        synchronized (LOCK) {
            if (attemptGeneration == 0L || attemptGeneration != generation || state != STATE_PENDING) {
                return;
            }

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

    private static ScreenShareConsentActivity takeActiveActivityLocked() {
        if (activeActivity == null) {
            return null;
        }
        ScreenShareConsentActivity activity = activeActivity.get();
        activeActivity = null;
        return activity;
    }

    private static void finishActivitySafely(final ScreenShareConsentActivity activity) {
        if (activity == null || activity.isFinishing() || activity.isDestroyed()) {
            return;
        }
        activity.runOnUiThread(new Runnable() {
            @Override
            public void run() {
                if (!activity.isFinishing() && !activity.isDestroyed()) {
                    activity.dismissConsentDialogAndFinish();
                }
            }
        });
    }
}
