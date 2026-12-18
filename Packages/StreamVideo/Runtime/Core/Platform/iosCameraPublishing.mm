#include <atomic>

// The app controller is shared. Disposing one client must not pause another client's camera.
static std::atomic<int> cameraPublishers{0};

extern "C" void StreamVideoChangeCameraPublisherCount(int delta)
{
    cameraPublishers += delta;
}

extern "C" bool StreamVideoHasCameraPublisher()
{
    return cameraPublishers.load() > 0;
}
