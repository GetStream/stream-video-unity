using System;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Unity.WebRTC
{
    // Ensure class initializer is called whenever scripts recompile
#if UNITY_EDITOR
    [InitializeOnLoad]
#endif
    class ContextManager
    {
#if UNITY_EDITOR
        static ContextManager()
        {
            Init();
        }

        static void OnBeforeAssemblyReload()
        {
            WebRTC.DisposeInternal();
        }

        static void OnAfterAssemblyReload()
        {
            WebRTC.InitializeInternal();
        }

        internal static void Init()
        {
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            AssemblyReloadEvents.afterAssemblyReload += OnAfterAssemblyReload;
            EditorApplication.quitting += Quit;
        }
#else
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Init()
        {
            Application.quitting += Quit;
            WebRTC.InitializeInternal();
        }
#endif
        internal static void Quit()
        {
#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            AssemblyReloadEvents.afterAssemblyReload -= OnAfterAssemblyReload;
#endif
            WebRTC.DisposeInternal();
        }
    }

    internal class Batch
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct BatchData
        {
            public int tracksCount;
            [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)]
            public IntPtr[] tracks;
        }

        public BatchData data;
        public IntPtr ptr;

        public Batch()
        {
            ResizeCapacity(1);
        }

        ~Batch()
        {
            this.Dispose();
        }

        public void Dispose()
        {
            if (ptr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(ptr);
                ptr = IntPtr.Zero;
            }
        }

        public void ResizeCapacity(int totalTracks)
        {
            const int roundedCapacity = 32;
            int totalCapacity = ((totalTracks + roundedCapacity) / roundedCapacity) * roundedCapacity;

            if (ptr != IntPtr.Zero && data.tracks.Length >= totalCapacity)
                return;

            data.tracksCount = 0;
            data.tracks = new IntPtr[totalCapacity];

            int size = Marshal.SizeOf(typeof(BatchData)) +
                       Marshal.SizeOf(typeof(IntPtr)) * data.tracks.Length;

            if (ptr == IntPtr.Zero)
                ptr = Marshal.AllocHGlobal(size);
            else
                ptr = Marshal.ReAllocHGlobal(ptr, (IntPtr)size);
            Marshal.StructureToPtr(data, ptr, false);
        }

        public void Submit(bool flush = false)
        {
            if (flush == false)
            {
                Marshal.StructureToPtr(data, ptr, false);
                WebRTC.Context.BatchUpdate(ptr);
            }
            else
            {
                WebRTC.Context.BatchUpdate(IntPtr.Zero);
            }
            VideoUpdateMethods.Flush();
        }
    }

    internal class Context : IDisposable
    {
        internal IntPtr self;
        internal WeakReferenceTable table;
        internal bool limitTextureSize;

        private int id;
        private bool disposed;

        private IntPtr batchUpdateFunction;
        private int batchUpdateEventID = -1;
        private IntPtr textureUpdateFunction;

        internal Batch batch;

        public static Context Create(int id = 0)
        {
            var ptr = NativeMethods.ContextCreate(id);
            return new Context(ptr, id);
        }

        public bool IsNull
        {
            get { return self == IntPtr.Zero; }
        }

        private Context(IntPtr ptr, int id)
        {
            self = ptr;
            this.id = id;
            this.table = new WeakReferenceTable();
            this.batch = new Batch();
        }

        ~Context()
        {
            this.Dispose();
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }
            if (self != IntPtr.Zero)
            {
                foreach (var value in table.CopiedValues)
                {
                    if (value == null)
                        continue;
                    var disposable = value as IDisposable;
                    disposable?.Dispose();
                }
                table.Clear();

                // Release buffers on the rendering thread
                batch.Submit(true);

                NativeMethods.ContextDestroy(id);
                self = IntPtr.Zero;
            }
            this.disposed = true;
            GC.SuppressFinalize(this);
        }

        public void AddRefPtr(IntPtr ptr)
        {
            NativeMethods.ContextAddRefPtr(self, ptr);
        }

        public void DeleteRefPtr(IntPtr ptr)
        {
            NativeMethods.ContextDeleteRefPtr(self, ptr);
        }

        public IntPtr CreateFrameTransformer()
        {
            return NativeMethods.ContextCreateFrameTransformer(self);
        }

        public IntPtr CreatePeerConnection()
        {
            return NativeMethods.ContextCreatePeerConnection(self);
        }

        public IntPtr CreatePeerConnection(string conf)
        {
            return NativeMethods.ContextCreatePeerConnectionWithConfig(self, conf);
        }

        public void DeletePeerConnection(IntPtr ptr)
        {
            NativeMethods.ContextDeletePeerConnection(self, ptr);
        }

        public IntPtr PeerConnectionGetReceivers(IntPtr ptr, out ulong length)
        {
            return NativeMethods.PeerConnectionGetReceivers(self, ptr, out length);
        }

        public IntPtr PeerConnectionGetSenders(IntPtr ptr, out ulong length)
        {
            return NativeMethods.PeerConnectionGetSenders(self, ptr, out length);
        }

        public IntPtr PeerConnectionGetTransceivers(IntPtr ptr, out ulong length)
        {
            return NativeMethods.PeerConnectionGetTransceivers(self, ptr, out length);
        }

        public CreateSessionDescriptionObserver PeerConnectionCreateOffer(IntPtr ptr, ref RTCOfferAnswerOptions options)
        {
            return NativeMethods.PeerConnectionCreateOffer(self, ptr, ref options);
        }

        public CreateSessionDescriptionObserver PeerConnectionCreateAnswer(IntPtr ptr, ref RTCOfferAnswerOptions options)
        {
            return NativeMethods.PeerConnectionCreateAnswer(self, ptr, ref options);
        }

        public IntPtr CreateDataChannel(IntPtr ptr, string label, ref RTCDataChannelInitInternal options)
        {
            return NativeMethods.ContextCreateDataChannel(self, ptr, label, ref options);
        }

        public void DeleteDataChannel(IntPtr ptr)
        {
            NativeMethods.ContextDeleteDataChannel(self, ptr);
        }

        public void DataChannelRegisterOnMessage(IntPtr channel, DelegateNativeOnMessage callback)
        {
            NativeMethods.DataChannelRegisterOnMessage(self, channel, callback);
        }
        public void DataChannelRegisterOnOpen(IntPtr channel, DelegateNativeOnOpen callback)
        {
            NativeMethods.DataChannelRegisterOnOpen(self, channel, callback);
        }
        public void DataChannelRegisterOnClose(IntPtr channel, DelegateNativeOnClose callback)
        {
            NativeMethods.DataChannelRegisterOnClose(self, channel, callback);
        }
        public void DataChannelRegisterOnError(IntPtr channel, DelegateNativeOnError callback)
        {
            NativeMethods.DataChannelRegisterOnError(self, channel, callback);
        }
        public IntPtr CreateMediaStream(string label)
        {
            return NativeMethods.ContextCreateMediaStream(self, label);
        }

        public void RegisterMediaStreamObserver(MediaStream stream)
        {
            NativeMethods.ContextRegisterMediaStreamObserver(self, stream.GetSelfOrThrow());
        }

        public void UnRegisterMediaStreamObserver(MediaStream stream)
        {
            NativeMethods.ContextUnRegisterMediaStreamObserver(self, stream.GetSelfOrThrow());
        }

        public void MediaStreamRegisterOnAddTrack(MediaStream stream, DelegateNativeMediaStreamOnAddTrack callback)
        {
            NativeMethods.MediaStreamRegisterOnAddTrack(self, stream.GetSelfOrThrow(), callback);
        }

        public void MediaStreamRegisterOnRemoveTrack(MediaStream stream, DelegateNativeMediaStreamOnRemoveTrack callback)
        {
            NativeMethods.MediaStreamRegisterOnRemoveTrack(self, stream.GetSelfOrThrow(), callback);
        }

        public IntPtr CreateAudioTrackSink()
        {
            return NativeMethods.ContextCreateAudioTrackSink(self);
        }

        public void DeleteAudioTrackSink(IntPtr sink)
        {
            NativeMethods.ContextDeleteAudioTrackSink(self, sink);
        }

        public IntPtr GetBatchUpdateEventFunc()
        {
            return NativeMethods.GetBatchUpdateEventFunc(self);
        }

        public int GetBatchUpdateEventID()
        {
            return NativeMethods.GetBatchUpdateEventID();
        }

        public IntPtr GetUpdateTextureFunc()
        {
            return NativeMethods.GetUpdateTextureFunc(self);
        }

        public IntPtr CreateVideoTrackSource()
        {
            return NativeMethods.ContextCreateVideoTrackSource(self);
        }

        public IntPtr CreateExternalVideoTrackSource(bool isScreencast)
        {
            return NativeMethods.ContextCreateExternalVideoTrackSource(self, isScreencast);
        }

        public IntPtr CreateAudioTrackSource()
        {
            return NativeMethods.ContextCreateAudioTrackSource(self);
        }

        public IntPtr CreateAudioTrack(string label, IntPtr trackSource)
        {
            return NativeMethods.ContextCreateAudioTrack(self, label, trackSource);
        }

        public IntPtr CreateVideoTrack(string label, IntPtr source)
        {
            return NativeMethods.ContextCreateVideoTrack(self, label, source);
        }

        public void StopMediaStreamTrack(IntPtr track)
        {
            NativeMethods.ContextStopMediaStreamTrack(self, track);
        }

        public IntPtr CreateVideoRenderer(
            DelegateVideoFrameResize callback, bool needFlip)
        {
            return NativeMethods.CreateVideoRenderer(self, callback, needFlip);
        }

        public void DeleteVideoRenderer(IntPtr sink)
        {
            NativeMethods.DeleteVideoRenderer(self, sink);
        }

        public IntPtr GetStatsList(IntPtr report, out ulong length, ref IntPtr types)
        {
            return NativeMethods.ContextGetStatsList(self, report, out length, ref types);
        }

        public void DeleteStatsReport(IntPtr report)
        {
            NativeMethods.ContextDeleteStatsReport(self, report);
        }

        public void GetSenderCapabilities(TrackKind kind, out IntPtr capabilities)
        {
            NativeMethods.ContextGetSenderCapabilities(self, kind, out capabilities);
        }

        public void GetReceiverCapabilities(TrackKind kind, out IntPtr capabilities)
        {
            NativeMethods.ContextGetReceiverCapabilities(self, kind, out capabilities);
        }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX || ((UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR)
        public void GetAudioProcessingModuleConfig(out bool enabled, out bool echoCancellationEnabled, out bool autoGainEnabled, out bool noiseSuppressionEnabled, out int noiseSuppressionLevel)
        {
            NativeMethods.GetAudioProcessingModuleConfig(self, out enabled, out echoCancellationEnabled, out autoGainEnabled, out noiseSuppressionEnabled, out noiseSuppressionLevel);
        }

        public void SetAudioProcessingModule(bool enabled, bool echoCancellationEnabled, bool autoGainEnabled, bool noiseSuppressionEnabled, int noiseSuppressionLevel)
        {
            NativeMethods.SetAudioProcessingModule(self, enabled, echoCancellationEnabled, autoGainEnabled, noiseSuppressionEnabled, noiseSuppressionLevel);
        }

        public void StartAudioCapture(IntPtr track, int deviceId, int sampleRate)
        {
            NativeMethods.StartAudioCapture(self, track, deviceId, sampleRate);
        }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
        public void StartAudioCapture(IntPtr track, string deviceId, int sampleRate)
        {
            NativeMethods.StartAudioCapture(self, track, deviceId, sampleRate);
        }
#endif

        public void StopAudioCapture(IntPtr track)
        {
            NativeMethods.StopAudioCapture(self, track);
        }

        public void StartAudioPlayback(int sampleRate)
        {
            NativeMethods.StartAudioPlayback(self, sampleRate);
        }

        public void StopAudioPlayback()
        {
            NativeMethods.StopAudioPlayback(self);
        }

        public void MuteAudioPlayback()
        {
            NativeMethods.MuteAudioPlayback(self);
        }

        public void UnmuteAudioPlayback()
        {
            NativeMethods.UnmuteAudioPlayback(self);
        }

        public void GetAudioHealthStats(
            out ulong playoutFrames,
            out ulong targetCaptureCallbacks,
            out ulong captureTargetToken,
            out bool playbackOpen,
            out bool captureAttached)
        {
            NativeMethods.GetAudioHealthStats(
                self,
                out playoutFrames,
                out targetCaptureCallbacks,
                out captureTargetToken,
                out playbackOpen,
                out captureAttached);
        }

        public ulong AcquireAudioRecoveryOwner(
            bool backgroundAudioEligible,
            bool mixWithOthersRequested,
            int outputRoute,
            bool capturePermissionGranted,
            bool captureDeviceValid)
        {
            return NativeMethods.AcquireAudioRecoveryOwner(
                self,
                backgroundAudioEligible,
                mixWithOthersRequested,
                outputRoute,
                capturePermissionGranted,
                captureDeviceValid);
        }

        public ulong ReleaseAudioRecoveryOwner()
        {
            return NativeMethods.ReleaseAudioRecoveryOwner(self);
        }

        public void UpdateAudioRecoveryPolicy(
            bool backgroundAudioEligible,
            bool mixWithOthersRequested,
            int outputRoute,
            bool capturePermissionGranted,
            bool captureDeviceValid,
            bool managedAudioSuspended)
        {
            NativeMethods.UpdateAudioRecoveryPolicy(
                self,
                backgroundAudioEligible,
                mixWithOthersRequested,
                outputRoute,
                capturePermissionGranted,
                captureDeviceValid,
                managedAudioSuspended);
        }

        public AudioRecoveryStatusSnapshot GetAudioRecoveryStatus()
        {
            NativeMethods.GetAudioRecoveryStatus(self, out var status);
            return status;
        }

        public AudioRecoveryStatusSnapshot TriggerForegroundAudioReconcile(bool forceIfSessionUnhealthy)
        {
            NativeMethods.TriggerForegroundAudioReconcile(self, forceIfSessionUnhealthy, out var status);
            return status;
        }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
        public int GetCaptureDeviceCount()
        {
            return NativeMethods.GetCaptureDeviceCount(self);
        }

        public string GetCaptureDeviceName(int index)
        {
            var name = new System.Text.StringBuilder(256);
            if (!NativeMethods.GetCaptureDeviceName(self, index, name, name.Capacity))
                return null;
            return name.ToString();
        }
#endif

        public void GetAudioPlayoutStats(out ulong framesMixed, out double totalEnergy)
        {
            NativeMethods.GetAudioPlayoutStats(self, out framesMixed, out totalEnergy);
        }
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
        public void SetAndroidAudioUsageMode(int usage)
        {
            NativeMethods.SetAudioUsageMode(self, usage);
        }
#endif

        internal void BatchUpdate(IntPtr batchData)
        {
            batchUpdateFunction = batchUpdateFunction == IntPtr.Zero ? GetBatchUpdateEventFunc() : batchUpdateFunction;
            batchUpdateEventID = batchUpdateEventID == -1 ? GetBatchUpdateEventID() : batchUpdateEventID;
            VideoUpdateMethods.BatchUpdate(batchUpdateFunction, batchUpdateEventID, batchData);
        }

        internal void UpdateRendererTexture(uint rendererId, UnityEngine.Texture texture)
        {
            textureUpdateFunction = textureUpdateFunction == IntPtr.Zero ? GetUpdateTextureFunc() : textureUpdateFunction;
            VideoUpdateMethods.UpdateRendererTexture(textureUpdateFunction, texture, rendererId);
        }
    }
}
