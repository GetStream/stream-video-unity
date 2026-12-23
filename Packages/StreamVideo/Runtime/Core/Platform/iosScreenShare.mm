#import <Accelerate/Accelerate.h>
#import <ReplayKit/ReplayKit.h>
#import <CoreMedia/CoreMedia.h>
#import <CoreVideo/CoreVideo.h>
#include <atomic>
#include <chrono>
#include <cstdlib>
#include <cstring>

// ReplayKit fires up to 60 fps while Unity reads frames at 15 fps (~66.7 ms).
// Throttle conversion slightly faster than 15 fps so Unity never misses a slot
// without burning CPU on 4x redundant YUV->RGBA conversions and heap churn.
static constexpr int64_t MinConvertIntervalMs = 60;

static std::atomic<int> startState{2};
static std::atomic<bool> capturing{false};
static std::atomic<int> frameWidth{0};
static std::atomic<int> frameHeight{0};
static std::atomic<bool> audioActive{false};
static std::atomic<int> sessionGeneration{0};
static std::atomic<int64_t> lastConvertMs{0};

static NSObject *frameLock = nil;
static NSObject *convertLock = nil;
static uint8_t *latestFrame = nullptr;
static size_t latestFrameBytes = 0;
static uint8_t *stagingFrame = nullptr;
static size_t stagingFrameBytes = 0;
static uint8_t *argbScratch = nullptr;
static size_t argbScratchBytes = 0;

static int64_t NowSteadyMs()
{
    auto now = std::chrono::steady_clock::now().time_since_epoch();
    return std::chrono::duration_cast<std::chrono::milliseconds>(now).count();
}

static void EnsureLock()
{
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        frameLock = [NSObject new];
        convertLock = [NSObject new];
    });
}

static uint8_t *EnsureBuffer(uint8_t **buffer, size_t *capacity, size_t requiredBytes)
{
    if (*buffer != nullptr && *capacity >= requiredBytes)
    {
        return *buffer;
    }

    uint8_t *resized = (uint8_t *)malloc(requiredBytes);
    if (resized == nullptr)
    {
        return nullptr;
    }

    free(*buffer);
    *buffer = resized;
    *capacity = requiredBytes;
    return resized;
}

static void ClearFrame()
{
    EnsureLock();
    lastConvertMs.store(0);
    frameWidth.store(0);
    frameHeight.store(0);
    @synchronized (convertLock)
    {
        @synchronized (frameLock)
        {
            free(latestFrame);
            latestFrame = nullptr;
            latestFrameBytes = 0;
        }
        free(stagingFrame);
        stagingFrame = nullptr;
        stagingFrameBytes = 0;
        free(argbScratch);
        argbScratch = nullptr;
        argbScratchBytes = 0;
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

static bool CopyPackedRgbaFromBgra(CVPixelBufferRef pixelBuffer, uint8_t *packed, size_t width, size_t height)
{
    size_t bytesPerRow = CVPixelBufferGetBytesPerRow(pixelBuffer);
    uint8_t *base = (uint8_t *)CVPixelBufferGetBaseAddress(pixelBuffer);
    if (base == nullptr || bytesPerRow < width * 4)
    {
        return false;
    }

    OSType format = CVPixelBufferGetPixelFormatType(pixelBuffer);
    for (size_t y = 0; y < height; y++)
    {
        uint8_t *src = base + y * bytesPerRow;
        uint8_t *dst = packed + y * width * 4;
        if (format == kCVPixelFormatType_32RGBA)
        {
            memcpy(dst, src, width * 4);
            continue;
        }

        for (size_t x = 0; x < width; x++)
        {
            dst[0] = src[2];
            dst[1] = src[1];
            dst[2] = src[0];
            dst[3] = src[3];
            src += 4;
            dst += 4;
        }
    }

    return true;
}

static bool ConvertBiPlanarToRgba(CVPixelBufferRef pixelBuffer, uint8_t *packed, size_t width, size_t height,
    bool fullRange)
{
    if (CVPixelBufferGetPlaneCount(pixelBuffer) < 2 || (width % 2) != 0 || (height % 2) != 0)
    {
        return false;
    }

    uint8_t *yBase = (uint8_t *)CVPixelBufferGetBaseAddressOfPlane(pixelBuffer, 0);
    uint8_t *uvBase = (uint8_t *)CVPixelBufferGetBaseAddressOfPlane(pixelBuffer, 1);
    size_t yWidth = CVPixelBufferGetWidthOfPlane(pixelBuffer, 0);
    size_t yHeight = CVPixelBufferGetHeightOfPlane(pixelBuffer, 0);
    size_t uvWidth = CVPixelBufferGetWidthOfPlane(pixelBuffer, 1);
    size_t uvHeight = CVPixelBufferGetHeightOfPlane(pixelBuffer, 1);
    size_t yStride = CVPixelBufferGetBytesPerRowOfPlane(pixelBuffer, 0);
    size_t uvStride = CVPixelBufferGetBytesPerRowOfPlane(pixelBuffer, 1);
    if (yBase == nullptr || uvBase == nullptr || yWidth < width || yHeight < height
        || uvWidth < width / 2 || uvHeight < height / 2 || yStride < width || uvStride < width)
    {
        return false;
    }

    uint8_t *argb = EnsureBuffer(&argbScratch, &argbScratchBytes, width * height * 4);
    if (argb == nullptr)
    {
        return false;
    }

    vImage_Buffer yBuffer = { yBase, height, width, yStride };
    vImage_Buffer uvBuffer = { uvBase, height / 2, width / 2, uvStride };
    vImage_Buffer argbBuffer = { argb, height, width, width * 4 };
    vImage_Buffer packedBuffer = { packed, height, width, width * 4 };
    vImage_YpCbCrPixelRange pixelRange = fullRange
        ? (vImage_YpCbCrPixelRange){ 0, 128, 255, 255, 255, 1, 255, 0 }
        : (vImage_YpCbCrPixelRange){ 16, 128, 235, 240, 235, 16, 240, 16 };
    vImage_YpCbCrToARGB conversionInfo;
    vImage_Error conversionError = vImageConvert_YpCbCrToARGB_GenerateConversion(
        kvImage_YpCbCrToARGBMatrix_ITU_R_709_2,
        &pixelRange,
        &conversionInfo,
        kvImage420Yp8_CbCr8,
        kvImageARGB8888,
        kvImageNoFlags);
    if (conversionError == kvImageNoError)
    {
        conversionError = vImageConvert_420Yp8_CbCr8ToARGB8888(
            &yBuffer,
            &uvBuffer,
            &argbBuffer,
            &conversionInfo,
            nullptr,
            255,
            kvImageNoFlags);
    }

    if (conversionError == kvImageNoError)
    {
        const uint8_t permuteMap[4] = { 1, 2, 3, 0 };
        conversionError = vImagePermuteChannels_ARGB8888(
            &argbBuffer,
            &packedBuffer,
            permuteMap,
            kvImageNoFlags);
    }

    return conversionError == kvImageNoError;
}

static bool CopyPixelBufferToRgba(CVPixelBufferRef pixelBuffer, uint8_t *packed, size_t width, size_t height)
{
    if (packed == nullptr || width == 0 || height == 0)
    {
        return false;
    }

    OSType format = CVPixelBufferGetPixelFormatType(pixelBuffer);
    if (format == kCVPixelFormatType_32BGRA || format == kCVPixelFormatType_32RGBA)
    {
        return CopyPackedRgbaFromBgra(pixelBuffer, packed, width, height);
    }
    if (format == kCVPixelFormatType_420YpCbCr8BiPlanarFullRange)
    {
        return ConvertBiPlanarToRgba(pixelBuffer, packed, width, height, true);
    }
    if (format == kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange)
    {
        return ConvertBiPlanarToRgba(pixelBuffer, packed, width, height, false);
    }

    return false;
}

extern "C" void StreamVideoScreenShareStart(int includeAudio)
{
    int generation = ++sessionGeneration;
    startState.store(0);
    capturing.store(false);
    audioActive.store(false);
    lastConvertMs.store(0);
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

            int64_t nowMs = NowSteadyMs();
            int64_t previousMs = lastConvertMs.load();
            if (previousMs != 0 && (nowMs - previousMs) < MinConvertIntervalMs)
            {
                return;
            }

            CVPixelBufferRef pixelBuffer = CMSampleBufferGetImageBuffer(sampleBuffer);
            if (pixelBuffer == nil)
            {
                return;
            }

            size_t width = CVPixelBufferGetWidth(pixelBuffer);
            size_t height = CVPixelBufferGetHeight(pixelBuffer);
            if (width == 0 || height == 0)
            {
                return;
            }

            if (CVPixelBufferLockBaseAddress(pixelBuffer, kCVPixelBufferLock_ReadOnly) != kCVReturnSuccess)
            {
                return;
            }

            EnsureLock();
            bool copied = false;
            @synchronized (convertLock)
            {
                if (generation == sessionGeneration.load())
                {
                    size_t requiredBytes = width * height * 4;
                    uint8_t *packed = EnsureBuffer(&stagingFrame, &stagingFrameBytes, requiredBytes);
                    if (packed != nullptr)
                    {
                        copied = CopyPixelBufferToRgba(pixelBuffer, packed, width, height);
                    }
                    if (copied)
                    {
                        @synchronized (frameLock)
                        {
                            uint8_t *previous = latestFrame;
                            size_t previousBytes = latestFrameBytes;
                            latestFrame = stagingFrame;
                            latestFrameBytes = stagingFrameBytes;
                            stagingFrame = previous;
                            stagingFrameBytes = previousBytes;
                            frameWidth.store((int)width);
                            frameHeight.store((int)height);
                        }
                        lastConvertMs.store(nowMs);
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

        vImage_Buffer source = {
            latestFrame,
            (vImagePixelCount)sourceHeight,
            (vImagePixelCount)sourceWidth,
            (size_t)sourceWidth * 4
        };
        vImage_Buffer destination = {
            dest,
            (vImagePixelCount)height,
            (vImagePixelCount)width,
            (size_t)width * 4
        };
        return vImageScale_ARGB8888(&source, &destination, NULL, kvImageHighQualityResampling) == kvImageNoError
            ? 1
            : 0;
    }
}
