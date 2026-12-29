using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using UnityEngine;

namespace StreamVideo.Core
{
    internal interface IInternalStreamVideoClient
    {
        StreamVideoLowLevelClient InternalLowLevelClient { get; }

        string LocalUserId { get; }

        int SessionGeneration { get; }

        bool IsDisposed { get; }

        bool IsActiveOrLeavingHandle(object handle);

        void ThrowIfHandleInvalid(object handle, int handleSessionGeneration);

        CancellationTokenSource CreateSessionLinkedTokenSource(CancellationToken cancellationToken,
            out int sessionGeneration);

        void ThrowIfSessionSuperseded(int sessionGeneration);

        Task LeaveCallAsync(IStreamCall call);

        void StopWatchingCall(IStreamCall call, int handleSessionGeneration);

        Task EndCallAsync(IStreamCall call);

        Task StartHLSAsync(IStreamCall call);

        Task StopHLSAsync(IStreamCall call);

        Task GoLiveAsync(IStreamCall call, GoLiveOptions options);

        Task StopLiveAsync(IStreamCall call, StopLiveOptions options);

        Task StartRecordingAsync(IStreamCall call);

        Task StopRecordingAsync(IStreamCall call);

        Task MuteAllUsersAsync(IStreamCall call, bool audio, bool video, bool screenShare);

        Task BlockUserAsync(IStreamCall call, string userId);

        Task UnblockUserAsync(IStreamCall call, string userId);

        Task RequestPermissionAsync(IStreamCall call, List<string> capabilities);

        Task UpdateUserPermissions(IStreamCall call, string userId, List<string> grantPermissions,
            List<string> revokePermissions);

        Task RemoveMembersAsync(IStreamCall call, List<string> removeUsers);

        void SetAudioInputSource(AudioSource audioSource);

        void SetCameraInputSource(WebCamTexture webCamTexture);

        MonoBehaviour CaptureCoroutineRunner { get; }
    }
}