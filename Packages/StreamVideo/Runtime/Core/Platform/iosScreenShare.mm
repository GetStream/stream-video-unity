#import <Accelerate/Accelerate.h>
#import <CoreMedia/CoreMedia.h>
#import <CoreVideo/CoreVideo.h>
#import <ReplayKit/ReplayKit.h>
#import <UIKit/UIKit.h>
#include <atomic>
#include <chrono>
#include <cstdlib>
#include <cstring>

// ReplayKit fires up to 60 fps while Unity reads frames at 15 fps (~66.7 ms).
// Throttle conversion slightly faster than 15 fps so Unity never misses a slot
// without burning CPU on 4x redundant YUV->RGBA conversions and heap churn.
static constexpr int64_t MinConvertIntervalMs = 60;

// Start state values polled by IosScreenShareCapturer.cs.
static constexpr int StartPending = 0;
static constexpr int StartGranted = 1;
static constexpr int StartFailed = 2;

// Plugin-defined negative error codes outside Apple's RPRecordingErrorCode range (-5800..-5899).
static constexpr int ErrorUnavailable = -1;
static constexpr int ErrorAppBackgrounded = -2;

static constexpr int MaxStartRecoveryAttempts = 2;
static constexpr int64_t StopCompletionTimeoutMs = 3000;
static constexpr int64_t PostStopSettleMs = 150;
static constexpr int64_t RecoveryRetryBaseDelayMs = 250;
static constexpr int64_t UnavailableRetryDelayMs = 250;
static constexpr int64_t BecomeActiveWaitTimeoutMs = 1000;
static constexpr int64_t ForegroundResumeVerifyDelayMs = 350;

static std::atomic<int> startState{StartFailed};
static std::atomic<int> lastErrorCode{0};
static std::atomic<bool> capturing{false};
static std::atomic<int> frameWidth{0};
static std::atomic<int> frameHeight{0};
static std::atomic<bool> audioActive{false};
static std::atomic<int> sessionGeneration{0};
static std::atomic<int64_t> lastConvertMs{0};
static std::atomic<NSUInteger> stopBackgroundTaskId{UIBackgroundTaskInvalid};

static NSObject *frameLock = nil;
static NSObject *convertLock = nil;
static uint8_t *latestFrame = nullptr;
static size_t latestFrameBytes = 0;
static uint8_t *stagingFrame = nullptr;
static size_t stagingFrameBytes = 0;
static uint8_t *argbScratch = nullptr;
static size_t argbScratchBytes = 0;

// Main-queue-only ReplayKit control-plane state.
static bool recorderTouched = false;
static bool recorderSessionActive = false;
static bool stopInFlight = false;
static int stopSequence = 0;

static bool pendingStartAfterStop = false;
static int pendingStartAfterStopGeneration = 0;
static int pendingStartAfterStopIncludeAudio = 0;
static int pendingStartAfterStopAttempt = 0;
static int64_t pendingStartAfterStopDelayMs = 0;

static bool pendingStartAfterBecomeActive = false;
static int pendingStartAfterBecomeActiveGeneration = 0;
static int pendingStartAfterBecomeActiveIncludeAudio = 0;
static int pendingStartAfterBecomeActiveAttempt = 0;

@interface StreamVideoScreenShareDelegate : NSObject <RPScreenRecorderDelegate>
@end

static StreamVideoScreenShareDelegate *recorderDelegate = nil;

static void StopRecorderOnMainQueue(bool forceStop);
static void BeginStartOnMainQueue(int generation, int includeAudio, int attempt, bool allowInactive);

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

static void EndStopBackgroundTask()
{
    UIBackgroundTaskIdentifier taskId =
        (UIBackgroundTaskIdentifier)stopBackgroundTaskId.exchange(UIBackgroundTaskInvalid);
    if (taskId != UIBackgroundTaskInvalid)
    {
        [[UIApplication sharedApplication] endBackgroundTask:taskId];
    }
}

static void BeginStopBackgroundTask()
{
    if ((UIBackgroundTaskIdentifier)stopBackgroundTaskId.load() != UIBackgroundTaskInvalid)
    {
        return;
    }

    UIApplication *app = [UIApplication sharedApplication];
    if (app == nil)
    {
        return;
    }

    UIBackgroundTaskIdentifier taskId = [app beginBackgroundTaskWithName:@"StreamVideoScreenShareStop"
                                                       expirationHandler:^{
        EndStopBackgroundTask();
    }];
    if (taskId != UIBackgroundTaskInvalid)
    {
        UIBackgroundTaskIdentifier previous =
            (UIBackgroundTaskIdentifier)stopBackgroundTaskId.exchange(taskId);
        if (previous != UIBackgroundTaskInvalid)
        {
            [app endBackgroundTask:previous];
        }
    }
}

static void ClearPendingStartsOnMainQueue()
{
    pendingStartAfterStop = false;
    pendingStartAfterBecomeActive = false;
}

static void DetachDelegateIfIdleOnMainQueue(RPScreenRecorder *recorder)
{
    if (recorder != nil
        && recorderDelegate != nil
        && recorder.delegate == recorderDelegate
        && !capturing.load()
        && startState.load() != StartPending)
    {
        recorder.delegate = nil;
    }
}

static bool IsRecoverableStartError(NSError *error)
{
    if (error == nil || ![error.domain isEqualToString:RPRecordingErrorDomain])
    {
        return false;
    }

    switch (error.code)
    {
        case RPRecordingErrorAttemptToStartInRecordingState:
        case RPRecordingErrorRecordingInvalidSession:
        case RPRecordingErrorFailedToStartCaptureStack:
        case RPRecordingErrorFailedApplicationConnectionInvalid:
        case RPRecordingErrorFailedApplicationConnectionInterrupted:
            return true;
        default:
            return false;
    }
}

static bool IsFatalCaptureError(NSError *error)
{
    if (error == nil)
    {
        return false;
    }

    if ([error.domain isEqualToString:RPRecordingErrorDomain])
    {
        switch (error.code)
        {
            case RPRecordingErrorInterrupted:
            case RPRecordingErrorContentResize:
            case RPRecordingErrorSystemDormancy:
            case RPRecordingErrorActivePhoneCall:
            case RPRecordingErrorFailedApplicationConnectionInvalid:
            case RPRecordingErrorFailedApplicationConnectionInterrupted:
            case RPRecordingErrorFailedMediaServicesFailure:
            case RPRecordingErrorFailed:
                return true;
            default:
                return false;
        }
    }

    return true;
}

// Terminal cleanup after ReplayKit has already stopped capture (e.g. via delegate).
// Matches stream-video-swift: do not call stopCapture again here.
static void HandleUnexpectedStopOnMainQueue(NSError *error, int fallbackErrorCode)
{
    recorderSessionActive = false;
    if (!capturing.load())
    {
        if (recorderTouched)
        {
            DetachDelegateIfIdleOnMainQueue([RPScreenRecorder sharedRecorder]);
        }
        return;
    }

    ++sessionGeneration;
    capturing.store(false);
    audioActive.store(false);
    startState.store(StartFailed);
    lastErrorCode.store(error != nil ? (int)error.code : fallbackErrorCode);
    ClearPendingStartsOnMainQueue();
    ClearFrame();
    if (recorderTouched)
    {
        DetachDelegateIfIdleOnMainQueue([RPScreenRecorder sharedRecorder]);
    }
}

@implementation StreamVideoScreenShareDelegate

- (void)screenRecorder:(RPScreenRecorder *)screenRecorder
    didStopRecordingWithPreviewViewController:(RPPreviewViewController *)previewViewController
                                        error:(NSError *)error
{
    (void)screenRecorder;
    (void)previewViewController;
    NSError *capturedError = error;
    dispatch_async(dispatch_get_main_queue(), ^{
        if (capturedError != nil)
        {
            NSLog(@"[StreamVideo iOS ScreenShare] ReplayKit stopped recording with error: %@ (%ld)",
                  capturedError.domain, (long)capturedError.code);
        }
        HandleUnexpectedStopOnMainQueue(capturedError, 0);
    });
}

- (void)screenRecorderDidChangeAvailability:(RPScreenRecorder *)screenRecorder
{
    RPScreenRecorder *capturedRecorder = screenRecorder;
    dispatch_async(dispatch_get_main_queue(), ^{
        NSLog(@"[StreamVideo iOS ScreenShare] ReplayKit availability changed: isAvailable=%d",
              capturedRecorder.isAvailable ? 1 : 0);
        if (capturing.load() && !capturedRecorder.isAvailable)
        {
            ++sessionGeneration;
            capturing.store(false);
            audioActive.store(false);
            startState.store(StartFailed);
            lastErrorCode.store(ErrorUnavailable);
            ClearPendingStartsOnMainQueue();
            ClearFrame();
            StopRecorderOnMainQueue(false);
        }
    });
}

@end

static void EnsureLifecycleInstalledOnMainQueue()
{
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        recorderDelegate = [StreamVideoScreenShareDelegate new];

        NSNotificationCenter *center = [NSNotificationCenter defaultCenter];

        // Match stream-video-swift: do not force-stop in-app ReplayKit capture when the app
        // backgrounds. ReplayKit pauses frame delivery automatically in the background and
        // resumes on foreground (or ends via RPScreenRecorderDelegate). Only keep a background
        // task alive if an explicit stopCaptureWithHandler: is already in flight.
        [center addObserverForName:UIApplicationDidEnterBackgroundNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification *note) {
            (void)note;
            if (stopInFlight)
            {
                BeginStopBackgroundTask();
            }
        }];

        [center addObserverForName:UIApplicationDidBecomeActiveNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification *note) {
            (void)note;
            if (pendingStartAfterBecomeActive)
            {
                int queuedGen = pendingStartAfterBecomeActiveGeneration;
                int queuedIncludeAudio = pendingStartAfterBecomeActiveIncludeAudio;
                int queuedAttempt = pendingStartAfterBecomeActiveAttempt;
                pendingStartAfterBecomeActive = false;

                if (queuedGen == sessionGeneration.load())
                {
                    BeginStartOnMainQueue(queuedGen, queuedIncludeAudio, queuedAttempt, false);
                }
            }

            // Safety net for iOS versions where ReplayKit ends capture in the background without
            // delivering screenRecorder:didStopRecordingWithPreviewViewController:error:.
            if (capturing.load() && recorderTouched)
            {
                int activeGen = sessionGeneration.load();
                dispatch_after(
                    dispatch_time(DISPATCH_TIME_NOW, ForegroundResumeVerifyDelayMs * NSEC_PER_MSEC),
                    dispatch_get_main_queue(),
                    ^{
                        if (activeGen != sessionGeneration.load() || !capturing.load())
                        {
                            return;
                        }

                        UIApplication *app = [UIApplication sharedApplication];
                        if (app != nil && app.applicationState != UIApplicationStateActive)
                        {
                            return;
                        }

                        RPScreenRecorder *recorder = [RPScreenRecorder sharedRecorder];
                        if (!recorder.isAvailable)
                        {
                            NSLog(@"[StreamVideo iOS ScreenShare] ReplayKit unavailable after foreground resume; stopping.");
                            ++sessionGeneration;
                            capturing.store(false);
                            audioActive.store(false);
                            startState.store(StartFailed);
                            lastErrorCode.store(ErrorUnavailable);
                            ClearPendingStartsOnMainQueue();
                            ClearFrame();
                            StopRecorderOnMainQueue(false);
                            return;
                        }

                        if (!recorder.isRecording)
                        {
                            NSLog(@"[StreamVideo iOS ScreenShare] ReplayKit is no longer recording after foreground resume; cleaning up.");
                            HandleUnexpectedStopOnMainQueue(nil, 0);
                        }
                    });
            }
        }];
    });
}

static void SchedulePendingStartAfterStopOnMainQueue(
    int generation, int includeAudio, int attempt, int64_t delayMs)
{
    pendingStartAfterStop = true;
    pendingStartAfterStopGeneration = generation;
    pendingStartAfterStopIncludeAudio = includeAudio;
    pendingStartAfterStopAttempt = attempt;
    pendingStartAfterStopDelayMs = delayMs;
}

static void FinishStopOnMainQueue(int completedStopSeq, bool timedOut, NSError *stopError)
{
    if (!stopInFlight || completedStopSeq != stopSequence)
    {
        return;
    }

    stopInFlight = false;
    if (timedOut)
    {
        NSLog(@"[StreamVideo iOS ScreenShare] Timed out waiting for stopCaptureWithHandler completion.");
    }
    else
    {
        recorderSessionActive = false;
        if (stopError != nil
            && !([stopError.domain isEqualToString:RPRecordingErrorDomain]
                 && stopError.code == RPRecordingErrorAttemptToStopNonRecording))
        {
            NSLog(@"[StreamVideo iOS ScreenShare] stopCaptureWithHandler finished with error: %@ (%ld)",
                  stopError.domain, (long)stopError.code);
        }
    }

    if (recorderTouched)
    {
        DetachDelegateIfIdleOnMainQueue([RPScreenRecorder sharedRecorder]);
    }
    EndStopBackgroundTask();

    if (pendingStartAfterStop)
    {
        int queuedGen = pendingStartAfterStopGeneration;
        int queuedIncludeAudio = pendingStartAfterStopIncludeAudio;
        int queuedAttempt = pendingStartAfterStopAttempt;
        int64_t queuedDelayMs = pendingStartAfterStopDelayMs;
        pendingStartAfterStop = false;

        if (queuedGen == sessionGeneration.load())
        {
            if (queuedDelayMs > 0)
            {
                dispatch_after(
                    dispatch_time(DISPATCH_TIME_NOW, queuedDelayMs * NSEC_PER_MSEC),
                    dispatch_get_main_queue(),
                    ^{
                        BeginStartOnMainQueue(queuedGen, queuedIncludeAudio, queuedAttempt, false);
                    });
            }
            else
            {
                BeginStartOnMainQueue(queuedGen, queuedIncludeAudio, queuedAttempt, false);
            }
        }
    }
}

static void StopRecorderOnMainQueue(bool forceStop)
{
    if (stopInFlight)
    {
        BeginStopBackgroundTask();
        return;
    }

    if (!forceStop && !recorderTouched)
    {
        EndStopBackgroundTask();
        return;
    }

    recorderTouched = true;
    RPScreenRecorder *recorder = [RPScreenRecorder sharedRecorder];
    // Do not rely solely on recorder.isRecording; Apple's flag can lag behind replayd state.
    bool needsStop = forceStop || recorder.isRecording || recorderSessionActive;
    if (!needsStop)
    {
        DetachDelegateIfIdleOnMainQueue(recorder);
        EndStopBackgroundTask();
        return;
    }

    if (@available(iOS 11.0, *))
    {
        stopInFlight = true;
        int currentStopSeq = ++stopSequence;
        BeginStopBackgroundTask();

        dispatch_after(
            dispatch_time(DISPATCH_TIME_NOW, StopCompletionTimeoutMs * NSEC_PER_MSEC),
            dispatch_get_main_queue(),
            ^{
                FinishStopOnMainQueue(currentStopSeq, true, nil);
            });

        [recorder stopCaptureWithHandler:^(NSError *error) {
            NSError *capturedError = error;
            dispatch_async(dispatch_get_main_queue(), ^{
                FinishStopOnMainQueue(currentStopSeq, false, capturedError);
            });
        }];
    }
    else
    {
        recorderSessionActive = false;
        DetachDelegateIfIdleOnMainQueue(recorder);
        EndStopBackgroundTask();
    }
}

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
    if (CVPixelBufferGetPlaneCount(pixelBuffer) < 2 || width == 0 || height == 0)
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
    size_t requiredUvWidth = (width + 1) / 2;
    size_t requiredUvHeight = (height + 1) / 2;
    if (yBase == nullptr || uvBase == nullptr || yWidth < width || yHeight < height
        || uvWidth < requiredUvWidth || uvHeight < requiredUvHeight
        || yStride < width || uvStride < requiredUvWidth * 2)
    {
        return false;
    }

    uint8_t *argb = EnsureBuffer(&argbScratch, &argbScratchBytes, width * height * 4);
    if (argb == nullptr)
    {
        return false;
    }

    vImage_Buffer yBuffer = { yBase, height, width, yStride };
    vImage_Buffer uvBuffer = { uvBase, requiredUvHeight, requiredUvWidth, uvStride };
    vImage_Buffer argbBuffer = { argb, height, width, width * 4 };
    vImage_Buffer packedBuffer = { packed, height, width, width * 4 };
    vImage_YpCbCrPixelRange pixelRange = {};
    if (fullRange)
    {
        pixelRange.Yp_bias = 0;
        pixelRange.CbCr_bias = 128;
        pixelRange.YpRangeMax = 255;
        pixelRange.CbCrRangeMax = 255;
        pixelRange.YpMax = 255;
        pixelRange.YpMin = 0;
        pixelRange.CbCrMax = 255;
        pixelRange.CbCrMin = 0;
    }
    else
    {
        pixelRange.Yp_bias = 16;
        pixelRange.CbCr_bias = 128;
        pixelRange.YpRangeMax = 235;
        pixelRange.CbCrRangeMax = 240;
        pixelRange.YpMax = 235;
        pixelRange.YpMin = 16;
        pixelRange.CbCrMax = 240;
        pixelRange.CbCrMin = 16;
    }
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
        // vImage ARGB8888 stores channels in memory as [A, R, G, B]; permute to Unity RGBA32 [R, G, B, A].
        const uint8_t permuteMap[4] = { 1, 2, 3, 0 };
        conversionError = vImagePermuteChannels_ARGB8888(
            &argbBuffer,
            &packedBuffer,
            permuteMap,
            kvImageNoFlags);
    }

    return conversionError == kvImageNoError;
}

static void ResolveCaptureDimensions(CVPixelBufferRef pixelBuffer, size_t *width, size_t *height)
{
    size_t resolvedWidth = CVPixelBufferGetWidth(pixelBuffer);
    size_t resolvedHeight = CVPixelBufferGetHeight(pixelBuffer);
    OSType format = CVPixelBufferGetPixelFormatType(pixelBuffer);
    if ((format == kCVPixelFormatType_420YpCbCr8BiPlanarFullRange
         || format == kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange)
        && CVPixelBufferGetPlaneCount(pixelBuffer) >= 2)
    {
        size_t yWidth = CVPixelBufferGetWidthOfPlane(pixelBuffer, 0);
        size_t yHeight = CVPixelBufferGetHeightOfPlane(pixelBuffer, 0);
        size_t uvWidth = CVPixelBufferGetWidthOfPlane(pixelBuffer, 1);
        size_t uvHeight = CVPixelBufferGetHeightOfPlane(pixelBuffer, 1);
        if (yWidth < resolvedWidth)
        {
            resolvedWidth = yWidth;
        }
        if (yHeight < resolvedHeight)
        {
            resolvedHeight = yHeight;
        }
        if (uvWidth * 2 < resolvedWidth)
        {
            resolvedWidth = uvWidth * 2;
        }
        if (uvHeight * 2 < resolvedHeight)
        {
            resolvedHeight = uvHeight * 2;
        }
    }

    *width = resolvedWidth;
    *height = resolvedHeight;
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

static void BeginStartOnMainQueue(int generation, int includeAudio, int attempt, bool allowInactive)
{
    if (generation != sessionGeneration.load())
    {
        return;
    }

    UIApplication *app = [UIApplication sharedApplication];
    if (app != nil)
    {
        UIApplicationState appState = app.applicationState;
        if (appState == UIApplicationStateBackground)
        {
            lastErrorCode.store(ErrorAppBackgrounded);
            startState.store(StartFailed);
            return;
        }

        if (appState == UIApplicationStateInactive && !allowInactive)
        {
            pendingStartAfterBecomeActive = true;
            pendingStartAfterBecomeActiveGeneration = generation;
            pendingStartAfterBecomeActiveIncludeAudio = includeAudio;
            pendingStartAfterBecomeActiveAttempt = attempt;
            dispatch_after(
                dispatch_time(DISPATCH_TIME_NOW, BecomeActiveWaitTimeoutMs * NSEC_PER_MSEC),
                dispatch_get_main_queue(),
                ^{
                    if (!pendingStartAfterBecomeActive
                        || pendingStartAfterBecomeActiveGeneration != generation)
                    {
                        return;
                    }
                    pendingStartAfterBecomeActive = false;
                    BeginStartOnMainQueue(generation, includeAudio, attempt, true);
                });
            return;
        }
    }

    if (stopInFlight)
    {
        SchedulePendingStartAfterStopOnMainQueue(generation, includeAudio, attempt, PostStopSettleMs);
        return;
    }

    if (@available(iOS 11.0, *))
    {
        recorderTouched = true;
        RPScreenRecorder *recorder = [RPScreenRecorder sharedRecorder];
        if (!recorder.isAvailable)
        {
            if (attempt == 0)
            {
                dispatch_after(
                    dispatch_time(DISPATCH_TIME_NOW, UnavailableRetryDelayMs * NSEC_PER_MSEC),
                    dispatch_get_main_queue(),
                    ^{
                        BeginStartOnMainQueue(generation, includeAudio, attempt + 1, allowInactive);
                    });
                return;
            }

            lastErrorCode.store(ErrorUnavailable);
            startState.store(StartFailed);
            return;
        }

        if (recorder.isRecording)
        {
            if (attempt >= MaxStartRecoveryAttempts)
            {
                lastErrorCode.store((int)RPRecordingErrorAttemptToStartInRecordingState);
                startState.store(StartFailed);
                return;
            }

            NSLog(@"[StreamVideo iOS ScreenShare] Recorder still reporting isRecording before start; stopping first (attempt %d).",
                  attempt + 1);
            int64_t retryDelayMs = RecoveryRetryBaseDelayMs * (attempt + 1);
            SchedulePendingStartAfterStopOnMainQueue(generation, includeAudio, attempt + 1, retryDelayMs);
            StopRecorderOnMainQueue(true);
            return;
        }

        if (recorder.delegate == nil)
        {
            recorder.delegate = recorderDelegate;
        }

        // Match stream-video-swift: disable ReplayKit mic and camera PiP capture.
        recorder.microphoneEnabled = NO;
        recorder.cameraEnabled = NO;
        recorderSessionActive = true;
        [recorder startCaptureWithHandler:^(CMSampleBufferRef sampleBuffer, RPSampleBufferType type, NSError *error) {
            if (generation != sessionGeneration.load())
            {
                return;
            }

            if (error != nil)
            {
                NSError *capturedError = error;
                dispatch_async(dispatch_get_main_queue(), ^{
                    if (generation != sessionGeneration.load() || !capturing.load())
                    {
                        return;
                    }

                    RPScreenRecorder *currentRecorder = [RPScreenRecorder sharedRecorder];
                    if (!currentRecorder.isRecording)
                    {
                        NSLog(@"[StreamVideo iOS ScreenShare] Capture sample handler error (already stopped): %@ (%ld)",
                              capturedError.domain, (long)capturedError.code);
                        HandleUnexpectedStopOnMainQueue(capturedError, 0);
                        return;
                    }

                    if (IsFatalCaptureError(capturedError))
                    {
                        NSLog(@"[StreamVideo iOS ScreenShare] Capture sample handler fatal error: %@ (%ld)",
                              capturedError.domain, (long)capturedError.code);
                        ++sessionGeneration;
                        capturing.store(false);
                        audioActive.store(false);
                        startState.store(StartFailed);
                        lastErrorCode.store((int)capturedError.code);
                        ClearPendingStartsOnMainQueue();
                        ClearFrame();
                        StopRecorderOnMainQueue(false);
                    }
                });
                return;
            }

            if (sampleBuffer == nil)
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

            if (CMSampleBufferGetNumSamples(sampleBuffer) != 1
                || !CMSampleBufferIsValid(sampleBuffer)
                || !CMSampleBufferDataIsReady(sampleBuffer))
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

            size_t width = 0;
            size_t height = 0;
            ResolveCaptureDimensions(pixelBuffer, &width, &height);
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
            NSError *capturedError = error;
            dispatch_async(dispatch_get_main_queue(), ^{
                if (generation != sessionGeneration.load())
                {
                    // A newer start or stop owns the recorder. Record that capture started, and
                    // only force-stop if no newer start is currently pending or live.
                    if (capturedError == nil)
                    {
                        recorderSessionActive = true;
                        if (startState.load() == StartFailed)
                        {
                            StopRecorderOnMainQueue(true);
                        }
                    }
                    return;
                }

                if (capturedError != nil)
                {
                    NSLog(@"[StreamVideo iOS ScreenShare] startCaptureWithHandler failed (attempt %d): %@ (%ld)",
                          attempt + 1, capturedError.domain, (long)capturedError.code);
                    capturing.store(false);

                    if (IsRecoverableStartError(capturedError) && attempt < MaxStartRecoveryAttempts)
                    {
                        int64_t retryDelayMs = RecoveryRetryBaseDelayMs * (attempt + 1);
                        SchedulePendingStartAfterStopOnMainQueue(
                            generation, includeAudio, attempt + 1, retryDelayMs);
                        StopRecorderOnMainQueue(true);
                        return;
                    }

                    recorderSessionActive = false;
                    DetachDelegateIfIdleOnMainQueue([RPScreenRecorder sharedRecorder]);
                    lastErrorCode.store((int)capturedError.code);
                    startState.store(StartFailed);
                    return;
                }

                lastErrorCode.store(0);
                capturing.store(true);
                startState.store(StartGranted);
            });
        }];
    }
    else
    {
        lastErrorCode.store(ErrorUnavailable);
        startState.store(StartFailed);
    }
}

extern "C" void StreamVideoScreenShareStart(int includeAudio)
{
    int generation = ++sessionGeneration;
    startState.store(StartPending);
    lastErrorCode.store(0);
    capturing.store(false);
    audioActive.store(false);
    lastConvertMs.store(0);
    dispatch_async(dispatch_get_main_queue(), ^{
        EnsureLifecycleInstalledOnMainQueue();
        BeginStartOnMainQueue(generation, includeAudio, 0, false);
    });
}

extern "C" void StreamVideoScreenShareStop()
{
    ++sessionGeneration;
    capturing.store(false);
    audioActive.store(false);
    startState.store(StartFailed);
    ClearFrame();
    if ([NSThread isMainThread])
    {
        ClearPendingStartsOnMainQueue();
        StopRecorderOnMainQueue(false);
        return;
    }

    dispatch_async(dispatch_get_main_queue(), ^{
        ClearPendingStartsOnMainQueue();
        StopRecorderOnMainQueue(false);
    });
}

extern "C" int StreamVideoScreenShareGetStartState()
{
    return startState.load();
}

extern "C" int StreamVideoScreenShareGetLastErrorCode()
{
    return lastErrorCode.load();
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
