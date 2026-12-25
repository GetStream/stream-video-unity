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
import android.os.HandlerThread;
import android.os.Looper;

import java.nio.ByteBuffer;

/**
 * Captures Android MediaProjection frames on a dedicated background thread and pushes
 * top-down RGBA buffers directly into the native WebRTC video source so both "Entire screen"
 * and Android 14+ "Single app" sharing keep streaming while Unity is paused in the background.
 */
public final class ScreenShareCapture {
    private static final Object LOCK = new Object();
    private static final int MAX_PIXEL_COUNT = 3840 * 2160;

    private static MediaProjection projection;
    private static MediaProjection.Callback projectionCallback;
    private static VirtualDisplay display;
    private static ImageReader reader;
    private static HandlerThread captureThread;
    private static Handler captureHandler;
    private static ImageReader.OnImageAvailableListener imageListener;
    private static byte[] latest;
    private static byte[] row;
    private static boolean capturing;
    private static boolean shareAudioActive;
    private static int currentWidth;
    private static int currentHeight;
    private static int maxCaptureWidth;
    private static int maxCaptureHeight;
    private static int captureDensityDpi;
    private static long minFrameIntervalNs;
    private static long lastPushNs;
    private static volatile long nativeSourceHandle;

    private ScreenShareCapture() {
    }

    private static native boolean nativePushRgbaBuffer(
            long handle,
            ByteBuffer directBuffer,
            int offsetBytes,
            int rowStride,
            int width,
            int height,
            long timestampUs);

    private static native boolean nativePushRgbaBytes(
            long handle,
            byte[] rgbaBytes,
            int rowStride,
            int width,
            int height,
            long timestampUs);

    public static boolean isCapturing() {
        return capturing;
    }

    public static boolean isShareAudioActive() {
        return shareAudioActive;
    }

    public static int displayWidth(Context context) {
        return context.getResources().getDisplayMetrics().widthPixels;
    }

    public static int displayHeight(Context context) {
        return context.getResources().getDisplayMetrics().heightPixels;
    }

    public static void setNativeSourceHandle(long handle) {
        nativeSourceHandle = handle;
        synchronized (LOCK) {
            lastPushNs = 0L;
            if (handle != 0L && capturing && captureHandler != null && reader != null) {
                final ImageReader currentReader = reader;
                captureHandler.post(new Runnable() {
                    @Override
                    public void run() {
                        pushLatestFromReader(currentReader, false);
                    }
                });
            }
        }
    }

    public static boolean start(Context context, int resultCode, Intent data, int width, int height, int fps,
            boolean includeAudio) {
        int maxLong = Math.max(width, height);
        int maxShort = Math.min(width, height);
        return start(context, resultCode, data, width, height, maxLong, maxShort, fps, includeAudio);
    }

    public static boolean start(Context context, int resultCode, Intent data, int width, int height,
            int maxWidth, int maxHeight, int fps, boolean includeAudio) {
        stop();
        if (data == null || width < 2 || height < 2) {
            return false;
        }

        if (!ScreenShareForegroundService.isRunning()) {
            return false;
        }

        int alignedWidth = alignEven(width);
        int alignedHeight = alignEven(height);
        int clampedFps = fps > 0 ? fps : 15;
        int densityDpi = context.getResources().getDisplayMetrics().densityDpi;
        if (densityDpi <= 0) {
            densityDpi = 320;
        }

        HandlerThread thread = null;
        MediaProjection created = null;
        MediaProjection.Callback callback = null;
        ImageReader imageReader = null;
        VirtualDisplay virtualDisplay = null;
        try {
            MediaProjectionManager manager =
                    (MediaProjectionManager) context.getSystemService(Context.MEDIA_PROJECTION_SERVICE);
            if (manager == null) {
                return false;
            }

            created = manager.getMediaProjection(resultCode, data);
            if (created == null) {
                return false;
            }

            thread = new HandlerThread("StreamScreenShareCapture");
            thread.start();
            Handler handler = new Handler(thread.getLooper());

            ImageReader.OnImageAvailableListener listener = new ImageReader.OnImageAvailableListener() {
                @Override
                public void onImageAvailable(ImageReader imageReader) {
                    pushLatestFromReader(imageReader, true);
                }
            };

            final MediaProjection capturedProjection = created;
            callback = new MediaProjection.Callback() {
                @Override
                public void onStop() {
                    stopInternal(capturedProjection, true);
                }

                // Android 14+ (API 34) callback when a shared single app or display resizes/rotates.
                // Intentionally omits @Override so older compileSdk versions still compile cleanly.
                public void onCapturedContentResize(int contentWidth, int contentHeight) {
                    handleContentResize(capturedProjection, contentWidth, contentHeight);
                }
            };
            created.registerCallback(callback, handler);

            imageReader = ImageReader.newInstance(
                    alignedWidth, alignedHeight, PixelFormat.RGBA_8888, 2);
            imageReader.setOnImageAvailableListener(listener, handler);

            virtualDisplay = created.createVirtualDisplay(
                    "StreamScreenShare",
                    alignedWidth,
                    alignedHeight,
                    densityDpi,
                    DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                    imageReader.getSurface(),
                    null,
                    handler);

            synchronized (LOCK) {
                projection = created;
                projectionCallback = callback;
                reader = imageReader;
                display = virtualDisplay;
                captureThread = thread;
                captureHandler = handler;
                imageListener = listener;
                currentWidth = alignedWidth;
                currentHeight = alignedHeight;
                maxCaptureWidth = maxWidth > 0 ? maxWidth : Math.max(alignedWidth, alignedHeight);
                maxCaptureHeight = maxHeight > 0 ? maxHeight : Math.min(alignedWidth, alignedHeight);
                captureDensityDpi = densityDpi;
                minFrameIntervalNs = 1_000_000_000L / clampedFps;
                lastPushNs = 0L;
                capturing = true;
                // Playback-capture mix into the microphone sender is not available on the
                // native audio path. Video still publishes.
                shareAudioActive = false;
            }

            if (includeAudio && Build.VERSION.SDK_INT < 29) {
                shareAudioActive = false;
            }

            return true;
        } catch (RuntimeException error) {
            releaseResources(virtualDisplay, imageReader, created, callback, thread);
            stop();
            return false;
        }
    }

    public static void stop() {
        stopInternal(null, false);
    }

    private static void stopInternal(MediaProjection expectedProjection, boolean notifyService) {
        VirtualDisplay oldDisplay;
        ImageReader oldReader;
        MediaProjection oldProjection;
        MediaProjection.Callback oldCallback;
        HandlerThread oldThread;
        synchronized (LOCK) {
            if (expectedProjection != null && projection != expectedProjection) {
                return;
            }

            nativeSourceHandle = 0L;
            capturing = false;
            shareAudioActive = false;
            latest = null;
            row = null;
            currentWidth = 0;
            currentHeight = 0;
            lastPushNs = 0L;
            oldDisplay = display;
            display = null;
            oldReader = reader;
            reader = null;
            oldProjection = projection;
            projection = null;
            oldCallback = projectionCallback;
            projectionCallback = null;
            oldThread = captureThread;
            captureThread = null;
            captureHandler = null;
            imageListener = null;
        }

        if (notifyService) {
            ScreenShareForegroundService.requestNotificationStop();
        }
        releaseResources(oldDisplay, oldReader, oldProjection, oldCallback, oldThread);
    }

    private static void releaseResources(
            VirtualDisplay oldDisplay,
            ImageReader oldReader,
            MediaProjection oldProjection,
            MediaProjection.Callback oldCallback,
            HandlerThread oldThread) {
        if (oldDisplay != null) {
            try {
                oldDisplay.release();
            } catch (RuntimeException ignored) {
            }
        }
        if (oldReader != null) {
            try {
                oldReader.setOnImageAvailableListener(null, null);
                oldReader.close();
            } catch (RuntimeException ignored) {
            }
        }
        if (oldProjection != null) {
            if (oldCallback != null) {
                try {
                    oldProjection.unregisterCallback(oldCallback);
                } catch (RuntimeException ignored) {
                }
            }
            try {
                oldProjection.stop();
            } catch (RuntimeException ignored) {
            }
        }
        if (oldThread != null) {
            quitThread(oldThread);
        }
    }

    public static byte[] copyLatestFrame() {
        if (nativeSourceHandle != 0L) {
            return null;
        }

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
                return null;
            }

            Image.Plane plane = image.getPlanes()[0];
            return packRgba(plane.getBuffer(), image.getWidth(), image.getHeight(),
                    plane.getRowStride(), plane.getPixelStride());
        } catch (RuntimeException error) {
            return null;
        } finally {
            if (image != null) {
                image.close();
            }
        }
    }

    private static void handleContentResize(MediaProjection sourceProjection, int contentWidth, int contentHeight) {
        if (contentWidth < 2 || contentHeight < 2) {
            return;
        }

        ImageReader oldReader = null;
        synchronized (LOCK) {
            if (projection != sourceProjection || !capturing || display == null
                    || captureHandler == null || imageListener == null) {
                return;
            }

            int[] fitted = fitSize(contentWidth, contentHeight, maxCaptureWidth, maxCaptureHeight);
            int newWidth = fitted[0];
            int newHeight = fitted[1];
            if (newWidth == currentWidth && newHeight == currentHeight) {
                return;
            }

            try {
                ImageReader newReader = ImageReader.newInstance(
                        newWidth, newHeight, PixelFormat.RGBA_8888, 2);
                newReader.setOnImageAvailableListener(imageListener, captureHandler);
                display.resize(newWidth, newHeight, captureDensityDpi);
                display.setSurface(newReader.getSurface());
                oldReader = reader;
                reader = newReader;
                currentWidth = newWidth;
                currentHeight = newHeight;
                lastPushNs = 0L;
            } catch (RuntimeException ignored) {
                return;
            }
        }

        if (oldReader != null) {
            try {
                oldReader.setOnImageAvailableListener(null, null);
                oldReader.close();
            } catch (RuntimeException ignored) {
            }
        }
    }

    private static void pushLatestFromReader(ImageReader imageReader, boolean throttle) {
        Image image = null;
        try {
            image = imageReader.acquireLatestImage();
            if (image == null) {
                return;
            }

            long handle = nativeSourceHandle;
            if (handle == 0L) {
                return;
            }

            long nowNs = System.nanoTime();
            long intervalNs = minFrameIntervalNs;
            if (throttle && intervalNs > 0L && lastPushNs != 0L && (nowNs - lastPushNs) < intervalNs) {
                return;
            }

            Image.Plane[] planes = image.getPlanes();
            if (planes == null || planes.length == 0) {
                return;
            }

            Image.Plane plane = planes[0];
            ByteBuffer buffer = plane.getBuffer();
            if (buffer == null) {
                return;
            }

            int imgWidth = image.getWidth();
            int imgHeight = image.getHeight();
            int rowStride = plane.getRowStride();
            int pixelStride = plane.getPixelStride();
            long timestampUs = image.getTimestamp() / 1000L;

            boolean pushed;
            if (pixelStride == 4 && buffer.isDirect()) {
                pushed = nativePushRgbaBuffer(
                        handle, buffer, buffer.position(), rowStride, imgWidth, imgHeight, timestampUs);
            } else {
                byte[] packed = packRgba(buffer, imgWidth, imgHeight, rowStride, pixelStride);
                pushed = packed != null && nativePushRgbaBytes(
                        handle, packed, imgWidth * 4, imgWidth, imgHeight, timestampUs);
            }

            if (pushed) {
                lastPushNs = nowNs;
            }
        } catch (RuntimeException | UnsatisfiedLinkError ignored) {
        } finally {
            if (image != null) {
                image.close();
            }
        }
    }

    private static byte[] packRgba(ByteBuffer buffer, int width, int height, int rowStride, int pixelStride) {
        if (buffer == null || width < 2 || height < 2 || rowStride <= 0 || pixelStride <= 0) {
            return null;
        }

        int packedBytes = width * height * 4;
        byte[] packed;
        byte[] rowBuffer;
        synchronized (LOCK) {
            packed = latest != null && latest.length == packedBytes ? latest : new byte[packedBytes];
            rowBuffer = row != null && row.length >= rowStride ? row : new byte[rowStride];
        }

        ByteBuffer slice = buffer.duplicate();
        int offset = 0;
        for (int y = 0; y < height; y++) {
            int length = Math.min(rowStride, slice.remaining());
            if (length <= 0) {
                return null;
            }
            slice.get(rowBuffer, 0, length);
            if (pixelStride == 4) {
                int copyLen = Math.min(width * 4, length);
                System.arraycopy(rowBuffer, 0, packed, offset, copyLen);
                offset += width * 4;
            } else {
                for (int x = 0; x < width; x++) {
                    int src = x * pixelStride;
                    if (src + 3 >= length) {
                        break;
                    }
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
            return latest;
        }
    }

    private static int[] fitSize(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight) {
        int capW = maxWidth > 0 ? maxWidth : sourceWidth;
        int capH = maxHeight > 0 ? maxHeight : sourceHeight;
        boolean sourcePortrait = sourceHeight > sourceWidth;
        boolean capPortrait = capH > capW;
        if (sourcePortrait != capPortrait && capW != capH) {
            int tmp = capW;
            capW = capH;
            capH = tmp;
        }

        float scale = Math.min(1f, Math.min(capW / (float) sourceWidth, capH / (float) sourceHeight));
        int width = Math.max(2, Math.round(sourceWidth * scale));
        int height = Math.max(2, Math.round(sourceHeight * scale));
        long pixels = (long) width * (long) height;
        if (pixels > MAX_PIXEL_COUNT) {
            double pixelScale = Math.sqrt(MAX_PIXEL_COUNT / (double) pixels);
            width = Math.max(2, (int) Math.floor(width * pixelScale));
            height = Math.max(2, (int) Math.floor(height * pixelScale));
        }

        return new int[]{alignEven(width), alignEven(height)};
    }

    private static int alignEven(int value) {
        int aligned = value & ~1;
        return aligned >= 2 ? aligned : 2;
    }

    private static void quitThread(HandlerThread thread) {
        if (Build.VERSION.SDK_INT >= 18) {
            thread.quitSafely();
        } else {
            thread.quit();
        }
    }
}
