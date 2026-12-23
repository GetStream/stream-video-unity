package io.getstream.video.unity.screenshare;

import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.media.projection.MediaProjectionManager;
import android.os.Bundle;

public final class ScreenShareConsentActivity extends Activity {
    private static final int REQUEST_CAPTURE = 43535;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        if (savedInstanceState != null) {
            if (ScreenShareConsent.getState() != ScreenShareConsent.STATE_PENDING) {
                finish();
            }
            return;
        }

        MediaProjectionManager manager =
                (MediaProjectionManager) getSystemService(Context.MEDIA_PROJECTION_SERVICE);
        if (manager == null) {
            ScreenShareConsent.complete(RESULT_CANCELED, null);
            finish();
            return;
        }

        startActivityForResult(manager.createScreenCaptureIntent(), REQUEST_CAPTURE);
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        if (requestCode == REQUEST_CAPTURE) {
            ScreenShareConsent.complete(resultCode, data);
        }

        finish();
    }

    @Override
    protected void onDestroy() {
        if (isFinishing()
                && !isChangingConfigurations()
                && ScreenShareConsent.getState() == ScreenShareConsent.STATE_PENDING) {
            ScreenShareConsent.complete(RESULT_CANCELED, null);
        }
        super.onDestroy();
    }
}
