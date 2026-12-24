package io.getstream.video.unity.screenshare;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.media.projection.MediaProjectionManager;
import android.os.Bundle;

public final class ScreenShareConsentActivity extends Activity {
    private static final int REQUEST_CAPTURE = 43535;

    private long attemptGeneration;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        Intent launchIntent = getIntent();
        attemptGeneration = launchIntent != null
                ? launchIntent.getLongExtra(ScreenShareConsent.EXTRA_GENERATION, 0L)
                : 0L;

        if (savedInstanceState != null) {
            if (!ScreenShareConsent.attach(this, attemptGeneration)) {
                dismissConsentDialogAndFinish();
            }
            return;
        }

        if (!ScreenShareConsent.attach(this, attemptGeneration)) {
            finish();
            return;
        }

        MediaProjectionManager manager =
                (MediaProjectionManager) getSystemService(Context.MEDIA_PROJECTION_SERVICE);
        if (manager == null) {
            ScreenShareConsent.complete(attemptGeneration, RESULT_CANCELED, null);
            finish();
            return;
        }

        try {
            startActivityForResult(manager.createScreenCaptureIntent(), REQUEST_CAPTURE);
        } catch (RuntimeException exception) {
            ScreenShareConsent.complete(attemptGeneration, RESULT_CANCELED, null);
            finish();
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        if (requestCode == REQUEST_CAPTURE) {
            ScreenShareConsent.complete(attemptGeneration, resultCode, data);
        }

        finish();
    }

    @Override
    protected void onDestroy() {
        ScreenShareConsent.detach(this);
        if (isFinishing() && !isChangingConfigurations()) {
            ScreenShareConsent.complete(attemptGeneration, RESULT_CANCELED, null);
        }
        super.onDestroy();
    }

    void dismissConsentDialogAndFinish() {
        try {
            finishActivity(REQUEST_CAPTURE);
        } catch (RuntimeException ignored) {
        }
        finish();
    }
}
