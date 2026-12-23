package io.getstream.video.unity.screenshare;

import android.content.Context;
import android.content.Intent;
import android.graphics.PixelFormat;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.Image;
import android.media.ImageReader;
import android.media.projection.MediaProjection;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;

import java.nio.ByteBuffer;

/**
 * Copies MediaProjection frames into a tightly packed RGBA buffer. A new consent token
 * is required for every start. getMediaProjection is called only after the foreground
 * service has called startForeground.
 */
public final class ScreenShareCapture {
    private static final Object LOCK = new Object();
    private static MediaProjection projection;
    private static VirtualDisplay display;
    private static ImageReader reader;
    private static byte[] latest;
    private static byte[] row;
    private static int frameId;
    private static boolean capturing;
    private static boolean shareAudioActive;

    private ScreenShareCapture() {
    }

    public static boolean isCapturing() {
        return capturing;
    }

    public static boolean isShareAudioActive() {
        return shareAudioActive;
    }

    public static int getFrameId() {
        return frameId;
    }

    public static int displayWidth(Context context) {
        return context.getResources().getDisplayMetrics().widthPixels;
    }

    public static int displayHeight(Context context) {
        return context.getResources().getDisplayMetrics().heightPixels;
    }

    public static boolean start(Context context, int resultCode, Intent data, int width, int height, int fps,
            boolean includeAudio) {
        stop();
        if (data == null || width <= 0 || height <= 0) {
            return false;
        }

        if (!ScreenShareForegroundService.isRunning()) {
            return false;
        }

        try {
            MediaProjectionManager manager =
                    (MediaProjectionManager) context.getSystemService(Context.MEDIA_PROJECTION_SERVICE);
            if (manager == null) {
                return false;
            }

            MediaProjection created = manager.getMediaProjection(resultCode, data);
            if (created == null) {
                return false;
            }

            created.registerCallback(new MediaProjection.Callback() {
                @Override
                public void onStop() {
                    ScreenShareForegroundService.requestNotificationStop();
                    stop();
                }
            }, new Handler(Looper.getMainLooper()));

            ImageReader imageReader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 2);
            VirtualDisplay virtualDisplay = created.createVirtualDisplay(
                    "StreamScreenShare",
                    width,
                    height,
                    context.getResources().getDisplayMetrics().densityDpi,
                    DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                    imageReader.getSurface(),
                    null,
                    null);

            synchronized (LOCK) {
                projection = created;
                reader = imageReader;
                display = virtualDisplay;
                capturing = true;
                // Playback-capture mix into the microphone sender is not available on the
                // native audio path. Video still publishes. Desktop backends can mix later.
                shareAudioActive = false;
            }

            if (includeAudio && Build.VERSION.SDK_INT < 29) {
                shareAudioActive = false;
            }

            return true;
        } catch (RuntimeException error) {
            stop();
            return false;
        }
    }

    public static void stop() {
        synchronized (LOCK) {
            capturing = false;
            shareAudioActive = false;
            latest = null;
            row = null;
            frameId = 0;
            if (display != null) {
                display.release();
                display = null;
            }
            if (reader != null) {
                reader.close();
                reader = null;
            }
            if (projection != null) {
                projection.stop();
                projection = null;
            }
        }
    }

    public static byte[] copyLatestFrame() {
        ImageReader imageReader;
        synchronized (LOCK) {
            imageReader = reader;
        }
        if (imageReader == null) {
            return null;
        }

        Image image = null;
        try {
            image = imageReader.acquireLatestImage();
            if (image == null) {
                synchronized (LOCK) {
                    return latest;
                }
            }

            Image.Plane plane = image.getPlanes()[0];
            ByteBuffer buffer = plane.getBuffer();
            int width = image.getWidth();
            int height = image.getHeight();
            int rowStride = plane.getRowStride();
            int pixelStride = plane.getPixelStride();
            int packedBytes = width * height * 4;
            byte[] packed;
            byte[] rowBuffer;
            synchronized (LOCK) {
                packed = latest != null && latest.length == packedBytes ? latest : new byte[packedBytes];
                rowBuffer = row != null && row.length >= rowStride ? row : new byte[rowStride];
            }
            int offset = 0;
            for (int y = 0; y < height; y++) {
                int length = Math.min(rowStride, buffer.remaining());
                buffer.get(rowBuffer, 0, length);
                if (pixelStride == 4) {
                    System.arraycopy(rowBuffer, 0, packed, offset, width * 4);
                    offset += width * 4;
                } else {
                    for (int x = 0; x < width; x++) {
                        int src = x * pixelStride;
                        packed[offset++] = rowBuffer[src];
                        packed[offset++] = rowBuffer[src + 1];
                        packed[offset++] = rowBuffer[src + 2];
                        packed[offset++] = rowBuffer[src + 3];
                    }
                }
            }

            synchronized (LOCK) {
                latest = packed;
                row = rowBuffer;
                frameId++;
                return latest;
            }
        } catch (RuntimeException error) {
            return null;
        } finally {
            if (image != null) {
                image.close();
            }
        }
    }
}
