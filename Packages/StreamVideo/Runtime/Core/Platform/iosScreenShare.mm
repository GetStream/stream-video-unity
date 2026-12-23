#import <ReplayKit/ReplayKit.h>
#import <CoreMedia/CoreMedia.h>
#import <CoreVideo/CoreVideo.h>
#include <atomic>
#include <cstdlib>
#include <cstring>

static std::atomic<int> startState{2};
static std::atomic<bool> capturing{false};
static std::atomic<int> frameWidth{0};
static std::atomic<int> frameHeight{0};
static std::atomic<bool> audioActive{false};
static std::atomic<int> sessionGeneration{0};

static NSObject *frameLock = nil;
static uint8_t *latestFrame = nullptr;
static size_t latestFrameBytes = 0;

static void EnsureLock()
{
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        frameLock = [NSObject new];
    });
}

static void ClearFrame()
{
    EnsureLock();
    @synchronized (frameLock)
    {
        free(latestFrame);
        latestFrame = nullptr;
        latestFrameBytes = 0;
    }
}

static void StopRecorderIfNeeded()
{
    RPScreenRecorder *recorder = [RPScreenRecorder sharedRecorder];
    if (recorder.isRecording)
    {
        [recorder stopCaptureWithHandler:^(NSError *error) {
            (void)error;
        }];
    }
}

static void BeginCapture(int generation, int includeAudio);

extern "C" void StreamVideoScreenShareStart(int includeAudio)
{
    int generation = ++sessionGeneration;
    startState.store(0);
    capturing.store(false);
    audioActive.store(false);
    dispatch_async(dispatch_get_main_queue(), ^{
        if (generation != sessionGeneration.load())
        {
            return;
        }

        RPScreenRecorder *recorder = [RPScreenRecorder sharedRecorder];
        if (!recorder.isAvailable)
        {
            startState.store(2);
            return;
        }

        if (recorder.isRecording)
        {
            [recorder stopCaptureWithHandler:^(NSError *stopError) {
                (void)stopError;
                dispatch_async(dispatch_get_main_queue(), ^{
                    BeginCapture(generation, includeAudio);
                });
            }];
            return;
        }

        BeginCapture(generation, includeAudio);
    });
}

static void BeginCapture(int generation, int includeAudio)
{
    if (generation != sessionGeneration.load())
    {
        return;
    }

    RPScreenRecorder *recorder = [RPScreenRecorder sharedRecorder];
    if (!recorder.isAvailable)
    {
        startState.store(2);
        return;
    }

    recorder.microphoneEnabled = NO;
    [recorder startCaptureWithHandler:^(CMSampleBufferRef sampleBuffer, RPSampleBufferType type, NSError *error) {
            if (generation != sessionGeneration.load())
            {
                return;
            }

            if (error != nil || sampleBuffer == nil)
            {
                return;
            }

            if (type == RPSampleBufferTypeAudioApp)
            {
                // App audio is available from ReplayKit. Mixing it into the native microphone
                // sender is not wired in this pass, so the share stays video-only.
                audioActive.store(false);
                return;
            }

            if (type != RPSampleBufferTypeVideo)
            {
                return;
            }

            CVPixelBufferRef pixelBuffer = CMSampleBufferGetImageBuffer(sampleBuffer);
            if (pixelBuffer == nil)
            {
                return;
            }

            CVPixelBufferLockBaseAddress(pixelBuffer, kCVPixelBufferLock_ReadOnly);
            size_t width = CVPixelBufferGetWidth(pixelBuffer);
            size_t height = CVPixelBufferGetHeight(pixelBuffer);
            size_t bytesPerRow = CVPixelBufferGetBytesPerRow(pixelBuffer);
            uint8_t *base = (uint8_t *)CVPixelBufferGetBaseAddress(pixelBuffer);
            if (base != nullptr && width > 0 && height > 0)
            {
                size_t packedBytes = width * height * 4;
                uint8_t *packed = (uint8_t *)malloc(packedBytes);
                if (packed != nullptr)
                {
                    for (size_t y = 0; y < height; y++)
                    {
                        memcpy(packed + y * width * 4, base + y * bytesPerRow, width * 4);
                    }

                    EnsureLock();
                    @synchronized (frameLock)
                    {
                        free(latestFrame);
                        latestFrame = packed;
                        latestFrameBytes = packedBytes;
                        frameWidth.store((int)width);
                        frameHeight.store((int)height);
                    }
                }
            }
            CVPixelBufferUnlockBaseAddress(pixelBuffer, kCVPixelBufferLock_ReadOnly);
            (void)includeAudio;
        } completionHandler:^(NSError *error) {
            if (generation != sessionGeneration.load())
            {
                // A newer start owns the recorder. Stop leftover capture unless that start is already live.
                if (error == nil && startState.load() != 1)
                {
                    StopRecorderIfNeeded();
                }
                return;
            }

            if (error != nil)
            {
                capturing.store(false);
                startState.store(2);
                return;
            }

            capturing.store(true);
            startState.store(1);
        }];
}

extern "C" void StreamVideoScreenShareStop()
{
    ++sessionGeneration;
    capturing.store(false);
    audioActive.store(false);
    startState.store(2);
    ClearFrame();
    if ([NSThread isMainThread])
    {
        StopRecorderIfNeeded();
        return;
    }

    dispatch_sync(dispatch_get_main_queue(), ^{
        StopRecorderIfNeeded();
    });
}

extern "C" int StreamVideoScreenShareGetStartState()
{
    return startState.load();
}

extern "C" int StreamVideoScreenShareIsCapturing()
{
    return capturing.load() ? 1 : 0;
}

extern "C" int StreamVideoScreenShareIsAudioActive()
{
    return audioActive.load() ? 1 : 0;
}

extern "C" void StreamVideoScreenShareGetSize(int *width, int *height)
{
    if (width != nullptr)
    {
        *width = frameWidth.load();
    }
    if (height != nullptr)
    {
        *height = frameHeight.load();
    }
}

extern "C" int StreamVideoScreenShareCopyFrame(void *dest, int width, int height)
{
    if (dest == nullptr || width <= 0 || height <= 0)
    {
        return 0;
    }

    EnsureLock();
    @synchronized (frameLock)
    {
        int sourceWidth = frameWidth.load();
        int sourceHeight = frameHeight.load();
        if (latestFrame == nullptr || sourceWidth <= 0 || sourceHeight <= 0)
        {
            return 0;
        }

        if (sourceWidth == width && sourceHeight == height)
        {
            memcpy(dest, latestFrame, (size_t)width * (size_t)height * 4);
            return 1;
        }

        uint8_t *out = (uint8_t *)dest;
        for (int y = 0; y < height; y++)
        {
            int sourceY = y * sourceHeight / height;
            for (int x = 0; x < width; x++)
            {
                int sourceX = x * sourceWidth / width;
                memcpy(out + ((size_t)y * (size_t)width + (size_t)x) * 4,
                    latestFrame + ((size_t)sourceY * (size_t)sourceWidth + (size_t)sourceX) * 4,
                    4);
            }
        }
        return 1;
    }
}
