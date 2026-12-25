using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Unity.WebRTC
{
    /// <summary>
    ///     Delegate to be called when the first frame of the video is received.
    /// </summary>
    /// <remarks>
    ///     `OnVideoReceived` delegate is called when the first frame of the video is received.
    /// </remarks>
    /// <param name="renderer">`Texture` object where the video stream is rendered.</param>
    /// <example>
    ///     <code lang="cs"><![CDATA[
    ///         [SerializeField]
    ///         RawImage receivedImage;
    ///
    ///         videoStreamTrack.OnVideoReceived += (texture) =>
    ///         {
    ///             receivedImage.texture = texture;
    ///         }
    ///     ]]></code>
    /// </example>
    /// <seealso cref="RTCPeerConnection" />
    public delegate void OnVideoReceived(Texture renderer);

    /// <summary>
    ///     Delegate to be called to copy texture.
    /// </summary>
    /// <remarks>
    ///     `CopyTexture` delegate is called to copy texture when the texture is updated.
    /// </remarks>
    /// <param name="source">Source `Texture` object.</param>
    /// <param name="dest">Destination `Texture` object.</param>
    /// <example>
    ///     <code lang="cs"><![CDATA[
    ///         VideoStreamTrack videoStreamTrack = new VideoStreamTrack(texture, CopyTextureHelper.VerticalFlipCopy);
    ///     ]]>
    ///     </code>
    /// </example>
    /// <seealso cref="VideoStreamTrack(Texture, CopyTexture)" />
    public delegate void CopyTexture(Texture source, RenderTexture dest);

    /// <summary>
    ///     Represents a single video track within a stream
    /// </summary>
    /// <remarks>
    ///     `VideoStreamTrack` is a `MediaStreamTrack` that represents a single video track within a stream.
    /// </remarks>
    /// <example>
    ///     <code lang="cs"><![CDATA[
    ///         VideoStreamTrack videoStreamTrack = new VideoStreamTrack(texture);
    ///     ]]></code>
    /// </example>
    /// <seealso cref="MediaStreamTrack" />
    /// <seealso cref="WebRTC" />
    public class VideoStreamTrack : MediaStreamTrack
    {
        /// <summary>
        ///     If the value is set to true, the received video is flipped vertically.
        /// </summary>
        /// <remarks>
        ///     Change this property before starting to receive video.
        /// </remarks>
        public static bool NeedReceivedVideoFlipVertically { get; set; } = true;

        internal static ConcurrentDictionary<IntPtr, WeakReference<VideoStreamTrack>> s_tracks =
            new ConcurrentDictionary<IntPtr, WeakReference<VideoStreamTrack>>();

        internal enum VideoStreamTrackAction
        {
            Ignore = 0,
            Decode = 1,
            Encode = 2
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct VideoStreamTrackData
        {
            public VideoStreamTrackAction action;
            public IntPtr ptrTexture;
            public IntPtr ptrSource;
            public int width;
            public int height;
            public GraphicsFormat format;
        }

        internal VideoTrackSource m_source;

        internal UnityVideoRenderer m_renderer;
        VideoStreamTrackData m_data;
        IntPtr m_dataptr = IntPtr.Zero;

        private static RenderTexture CreateRenderTexture(int width, int height)
        {
            var format = WebRTC.GetSupportedGraphicsFormat(SystemInfo.graphicsDeviceType);
            var tex = new RenderTexture(width, height, 0, format);
            tex.Create();
            return tex;
        }

        /// <summary>
        ///     When the track is configured to receive a video stream, represents the `Texture` object where the video stream is rendered.
        ///     When the track is configured to send a video stream, represents the destination `Texture` object to send.
        /// </summary>
        public Texture Texture
        {
            get
            {
                if (m_renderer != null)
                    return m_renderer.Texture;
                return m_source.destTexture_;
            }
        }

        /// <summary>
        ///     When the track is configured to receive a video stream, represents the pointer to the `Texture` object where the video stream is rendered.
        ///     When the track is configured to send a video stream, represents the pointer to the destination `Texture` object to send.
        /// </summary>
        public IntPtr TexturePtr
        {
            get
            {
                if (m_renderer != null)
                    return m_renderer.TexturePtr;
                return m_source.destTexturePtr_;
            }
        }

        /// <summary>
        ///     Indicates that the track is configured to decode an incoming video stream.
        /// </summary>
        public bool Decoding => m_renderer != null;

        /// <summary>
        ///     Indicates that the track is configured to encode and send a video stream to a remote peer.
        /// </summary>
        public bool Encoding => m_source != null;

        /// <summary>
        ///     Native source handle for tracks created with <see cref="CreateExternal"/>, or 0 for texture-backed tracks.
        ///     Safe to pass to native background capture pipelines while the track is alive.
        /// </summary>
        public ulong ExternalSourceHandle => m_source != null ? m_source.ExternalHandle : 0;

        /// <summary>
        ///     Creates a sending video track fed directly from native CPU RGBA frames instead of a Unity texture,
        ///     allowing background capture pipelines to keep publishing while Unity's render loop is paused.
        /// </summary>
        public static VideoStreamTrack CreateExternal(bool isScreencast = true)
        {
            return new VideoStreamTrack(isScreencast);
        }

        /// <summary>
        ///     Pushes a top-down RGBA frame directly into an external video track created with <see cref="CreateExternal"/>.
        ///     When <paramref name="timestampUs"/> is greater than zero, the capture timestamp in microseconds is aligned
        ///     to WebRTC's clock; pass 0 to stamp with the current time.
        /// </summary>
        public bool PushRgbaFrame(IntPtr rgba, int rowStride, int width, int height, long timestampUs = 0)
        {
            var handle = ExternalSourceHandle;
            if (handle == 0 || rgba == IntPtr.Zero)
                return false;
            return NativeMethods.VideoSourcePushRgbaFrame(handle, rgba, rowStride, width, height, timestampUs);
        }

        /// <summary>
        ///     Pointer to the video stream data in the native memory.
        /// </summary>
        public IntPtr DataPtr => m_dataptr;

        /// <summary>
        ///     Event to be fired when the first frame of the video is received.
        /// </summary>
        /// <remarks>
        ///     `OnVideoReceived` event is fired when the first frame of the video is received.
        /// </remarks>
        /// <example>
        ///     <code lang="cs"><![CDATA[
        ///         [SerializeField]
        ///         RawImage receivedImage;
        ///
        ///         videoStreamTrack.OnVideoReceived += (texture) =>
        ///         {
        ///             receivedImage.texture = texture;
        ///         }
        ///     ]]></code>
        /// </example>
        /// <seealso cref="RTCPeerConnection"/>
        public event OnVideoReceived OnVideoReceived;

        internal void UpdateTexture()
        {
            var texture = Texture;
            if (texture == null && m_renderer?.PendingTexture == null)
                return;

            m_source?.Update();
            if (m_renderer?.customTextureUpload == false)
            {
                m_renderer?.Update();
                texture = Texture;
                if (texture == null)
                    return;
            }

            var texturePtr = TexturePtr;
            if (m_data.ptrTexture != texturePtr)
            {
                m_data.ptrTexture = texturePtr;
                m_data.ptrSource = IntPtr.Zero;
                m_data.action = VideoStreamTrackAction.Ignore;
                if (Encoding == true)
                {
                    m_data.ptrSource = (IntPtr)m_source?.self;
                    m_data.action = VideoStreamTrackAction.Encode;
                }
                else if (Decoding == true && m_renderer?.customTextureUpload == true)
                {
                    m_data.ptrSource = (IntPtr)m_renderer?.self;
                    m_data.action = VideoStreamTrackAction.Decode;
                }
                m_data.width = texture.width;
                m_data.height = texture.height;
                m_data.format = texture.graphicsFormat;
                Marshal.StructureToPtr(m_data, m_dataptr, false);
            }
        }

        /// <summary>
        ///     Creates a new VideoStreamTrack object.
        /// </summary>
        /// <remarks>
        ///     `VideoStreamTrack` constructor creates an instance of `VideoStreamTrack` with a `source`.
        /// </remarks>
        /// <param name="texture">
        ///     `Texture` object that provides the input source for the video stream and is used in creating the video track.
        /// </param>
        /// <param name="copyTexture">
        ///     By default, textures are copied vertically flipped, using `CopyTextureHelper.VerticalFlipCopy`,
        ///     use `Graphics.Blit` for copy as is, `CopyTextureHelper` for flip,
        ///     or write your own `CopyTexture` function.
        /// </param>
        /// <example>
        ///     <code lang="cs"><![CDATA[
        ///         VideoStreamTrack videoStreamTrack = new VideoStreamTrack(texture, CopyTextureHelper.VerticalFlipCopy);
        ///     ]]></code>
        /// </example>
        /// <exception cref="InvalidOperationException"></exception>
        public VideoStreamTrack(Texture texture, CopyTexture copyTexture = null)
            : base(CreateVideoTrack(texture, out var source))
        {
            if (!s_tracks.TryAdd(self, new WeakReference<VideoStreamTrack>(this)))
                throw new InvalidOperationException();

            m_dataptr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(VideoStreamTrackData)));
            Marshal.StructureToPtr(m_data, m_dataptr, false);

            var dest = CreateRenderTexture(texture.width, texture.height);

            m_source = source;
            m_source.copyTexture_ = copyTexture ?? CopyTextureHelper.VerticalFlipCopy;
            m_source.sourceTexture_ = texture;
            m_source.destTexture_ = dest;
            m_source.destTexturePtr_ = dest.GetNativeTexturePtr();
        }

        /// <summary>
        ///     Replaces the source texture of a sending track, for example when its size changes, without recreating
        ///     the track or touching the RTCRtpSender. The encoder picks up the new size with the next frame.
        /// </summary>
        /// <exception cref="InvalidOperationException">The track is not a sending track.</exception>
        public void ReplaceSourceTexture(Texture texture)
        {
            if (texture == null)
                throw new ArgumentNullException(nameof(texture));
            if (m_source == null || m_source.destTexture_ == null)
                throw new InvalidOperationException("Only a texture-backed sending track has a source texture.");

            WebRTC.ValidateGraphicsFormat(texture.graphicsFormat);
            var error = WebRTC.ValidateTextureSize(texture.width, texture.height, Application.platform);
            if (error.errorType != RTCErrorType.None)
                throw new ArgumentException(error.message);

            m_source.sourceTexture_ = texture;

            var previous = m_source.destTexture_;
            if (previous != null && previous.width == texture.width && previous.height == texture.height)
                return;

            var dest = CreateRenderTexture(texture.width, texture.height);
            m_source.destTexture_ = dest;
            m_source.destTexturePtr_ = dest.GetNativeTexturePtr();

            // The render thread reads the previous texture until UpdateTexture publishes the new pointer
            if (previous != null)
                WebRTC.DestroyOnMainThread(previous, 0.1f);
        }

        private VideoStreamTrack(bool isScreencast)
            : base(CreateExternalVideoTrack(isScreencast, out var source))
        {
            if (!s_tracks.TryAdd(self, new WeakReference<VideoStreamTrack>(this)))
                throw new InvalidOperationException();

            m_source = source;
        }

        /// <summary>
        /// Video Receiver
        /// </summary>
        /// <param name="ptr"></param>
        internal VideoStreamTrack(IntPtr ptr)
            : base(CreateVideoTrack(ptr))
        {
            if (!s_tracks.TryAdd(self, new WeakReference<VideoStreamTrack>(this)))
                throw new InvalidOperationException();

            m_dataptr = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(VideoStreamTrackData)));
            Marshal.StructureToPtr(m_data, m_dataptr, false);

            m_renderer = new UnityVideoRenderer(this, NeedReceivedVideoFlipVertically);
        }

        /// <summary>
        ///     Disposes of VideoStremTrack
        /// </summary>
        /// <remarks>
        ///     `Dispose` method disposes of the `VideoStreamTrack` and releases the associated resources.
        /// </remarks>
        /// <example>
        ///     <code lang="cs"><![CDATA[
        ///         videoStreamTrack.Dispose();
        ///     ]]></code>
        /// </example>
        public override void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            var context = WebRTC.Context;
            if (self != IntPtr.Zero && context != null && !context.IsNull)
            {
                m_renderer?.Dispose();
                m_source?.Dispose();

                if (m_dataptr != IntPtr.Zero)
                {
                    // This buffer is referred from the rendering thread,
                    // so set the delay 100ms to wait the task of another thread.
                    var dataPtr = m_dataptr;
                    m_dataptr = IntPtr.Zero;
                    WebRTC.DelayActionOnMainThread(() =>
                    {
                        Marshal.FreeHGlobal(dataPtr);
                    }, 0.1f);
                }

                s_tracks.TryRemove(self, out var value);
                base.Dispose();
                return;
            }

            m_renderer?.Dispose();
            m_source?.Dispose();
            if (m_dataptr != IntPtr.Zero)
            {
                var dataPtr = m_dataptr;
                m_dataptr = IntPtr.Zero;
                Marshal.FreeHGlobal(dataPtr);
            }
            if (self != IntPtr.Zero)
            {
                s_tracks.TryRemove(self, out _);
                self = IntPtr.Zero;
            }
            this.disposed = true;
            GC.SuppressFinalize(this);
        }

        internal void OnVideoFrameResize(Texture texture)
        {
            OnVideoReceived?.Invoke(texture);
        }

        /// <summary>
        /// On Windows or macOS, VideoStreamTrack doesn't work with OpenGL.
        /// </summary>
        /// <param name="platform"></param>
        /// <param name="graphicsDeviceType"></param>
        /// <returns></returns>
        internal static bool IsSupported(RuntimePlatform platform, UnityEngine.Rendering.GraphicsDeviceType graphicsDeviceType)
        {
            if (platform != RuntimePlatform.WindowsEditor &&
                platform != RuntimePlatform.WindowsPlayer &&
                platform != RuntimePlatform.OSXEditor &&
                platform != RuntimePlatform.OSXPlayer)
                return true;
            if (graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore &&
                graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.OpenGLES2 &&
                graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3)
                return true;
            return false;
        }

        /// <summary>
        /// for sender.
        /// </summary>
        /// <param name="texture"></param>
        /// <param name="source"></param>
        /// <returns></returns>
        static IntPtr CreateVideoTrack(Texture texture, out VideoTrackSource source)
        {
            if (!IsSupported(Application.platform, SystemInfo.graphicsDeviceType))
                throw new NotSupportedException($"Not Support OpenGL API on {Application.platform} in Unity WebRTC.");

            WebRTC.ValidateGraphicsFormat(texture.graphicsFormat);

            var error = WebRTC.ValidateTextureSize(texture.width, texture.height, Application.platform);
            if (error.errorType != RTCErrorType.None)
                throw new ArgumentException(error.message);

            var label = Guid.NewGuid().ToString();
            source = new VideoTrackSource();
            return WebRTC.Context.CreateVideoTrack(label, source.GetSelfOrThrow());
        }

        static IntPtr CreateExternalVideoTrack(bool isScreencast, out VideoTrackSource source)
        {
            // Linux still ships the deferred M116 libwebrtc.so which does not export the external source API.
            if (Application.platform == RuntimePlatform.LinuxEditor ||
                Application.platform == RuntimePlatform.LinuxPlayer)
            {
                throw new NotSupportedException(
                    $"External video track sources are not supported on {Application.platform} in Unity WebRTC.");
            }

            var label = Guid.NewGuid().ToString();
            source = new VideoTrackSource(isScreencast);
            return WebRTC.Context.CreateVideoTrack(label, source.GetSelfOrThrow());
        }

        /// <summary>
        /// for receiver.
        /// </summary>
        /// <param name="ptr"></param>
        /// <returns></returns>
        static IntPtr CreateVideoTrack(IntPtr ptr)
        {
            if (!IsSupported(Application.platform, SystemInfo.graphicsDeviceType))
                throw new NotSupportedException($"Not Support OpenGL API on {Application.platform} in Unity WebRTC.");
            return ptr;
        }
    }

    internal class VideoTrackSource : RefCountedObject
    {
        internal Texture sourceTexture_;
        internal RenderTexture destTexture_;
        internal IntPtr destTexturePtr_;
        internal CopyTexture copyTexture_;
        internal ulong ExternalHandle { get; private set; }

        internal bool SyncApplicationFramerate
        {
            get => NativeMethods.VideoSourceGetSyncApplicationFramerate(GetSelfOrThrow());
            set => NativeMethods.VideoSourceSetSyncApplicationFramerate(GetSelfOrThrow(), value);
        }

        public VideoTrackSource()
            : base(WebRTC.Context.CreateVideoTrackSource())
        {
            WebRTC.Table.Add(self, this);
        }

        public VideoTrackSource(bool isScreencast)
            : base(WebRTC.Context.CreateExternalVideoTrackSource(isScreencast))
        {
            WebRTC.Table.Add(self, this);
            ExternalHandle = NativeMethods.VideoSourceRegisterExternalHandle(self);
        }

        ~VideoTrackSource()
        {
            this.Dispose();
        }

        public void Update()
        {
            if (copyTexture_ == null || sourceTexture_ == null || destTexture_ == null)
                return;

            // [Note-kazuki: 2020-03-09] Flip vertically RenderTexture
            // note: streamed video is flipped vertical if no action was taken:
            //  - duplicate RenderTexture from its source texture
            //  - call Graphics.Blit command with flip material every frame
            //  - it might be better to implement this if possible
            copyTexture_(sourceTexture_, destTexture_);
        }

        public override void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            if (ExternalHandle != 0)
            {
                NativeMethods.VideoSourceUnregisterExternalHandle(ExternalHandle);
                ExternalHandle = 0;
            }

            sourceTexture_ = null;

            if (destTexture_ != null)
            {
                // Unity API must be called from main thread.
                // This texture is referred from the rendering thread,
                // so set the delay 100ms to wait the task of another thread.
                WebRTC.DestroyOnMainThread(destTexture_, 0.1f);
            }

            var context = WebRTC.Context;
            if (self != IntPtr.Zero && context != null && !context.IsNull)
            {
                WebRTC.Table.Remove(self);
                base.Dispose();
                return;
            }

            self = IntPtr.Zero;
            this.disposed = true;
            GC.SuppressFinalize(this);
        }
    }

    internal class UnityVideoRenderer : IDisposable
    {
        // Matches VideoTrackSource / ReplaceSourceTexture so the render thread finishes
        // reading or uploading into a retired texture before Unity destroys it.
        private const float DestroyTextureDelaySeconds = 0.1f;

        // Upload into a replacement texture before publishing it so consumers never see an
        // empty Texture2D. Native conversion keeps a size-mismatched frame queued until the
        // replacement texture can consume it, instead of stretching it into the live texture.
        internal const int PendingUploadsBeforePublish = 2;

        internal IntPtr self;
        private VideoStreamTrack track;

        internal uint id => NativeMethods.GetVideoRendererId(self);
        private bool disposed;

        private Texture m_pendingTexture;
        private IntPtr m_pendingTexturePtr;
        private int m_pendingUploadCount;

        // Display texture returned by VideoStreamTrack.Texture. During an inbound resize this
        // keeps pointing at the last live texture while Update() uploads into PendingTexture.
        public Texture Texture { get; private set; }
        public IntPtr TexturePtr { get; private set; }
        internal Texture PendingTexture => m_pendingTexture;
        public bool customTextureUpload { get; private set; }

        public UnityVideoRenderer(VideoStreamTrack track, bool needFlip)
        {
            self = WebRTC.Context.CreateVideoRenderer(OnVideoFrameResize, needFlip);
            this.track = track;
            NativeMethods.VideoTrackAddOrUpdateSink(track.GetSelfOrThrow(), self);
            WebRTC.Table.Add(self, this);

            // If false, upload textures through built-in Unity plugin interface (CPU buffer upload in render thread)
            customTextureUpload = false;
        }

        public void Update()
        {
            if (disposed)
                return;

            if (m_pendingTexture != null)
            {
                WebRTC.Context.UpdateRendererTexture(id, m_pendingTexture);
                m_pendingUploadCount++;
                if (m_pendingUploadCount >= PendingUploadsBeforePublish)
                {
                    PublishPendingTexture();
                }
                return;
            }

            if (!ReferenceEquals(m_pendingTexture, null))
            {
                m_pendingTexture = null;
                m_pendingTexturePtr = IntPtr.Zero;
                m_pendingUploadCount = 0;
            }

            if (Texture == null)
                return;
            WebRTC.Context.UpdateRendererTexture(id, Texture);
        }

        ~UnityVideoRenderer()
        {
            this.Dispose();
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;

            if (self != IntPtr.Zero)
            {
                var context = WebRTC.Context;
                if (context != null && !context.IsNull)
                {
                    IntPtr trackPtr = track.self;
                    if (trackPtr != IntPtr.Zero)
                    {
                        NativeMethods.VideoTrackRemoveSink(trackPtr, self);
                    }
                }

                if (!ReferenceEquals(m_pendingTexture, null))
                {
                    WebRTC.DestroyOnMainThread(m_pendingTexture, DestroyTextureDelaySeconds);
                    m_pendingTexture = null;
                    m_pendingTexturePtr = IntPtr.Zero;
                    m_pendingUploadCount = 0;
                }

                if (!ReferenceEquals(Texture, null))
                {
                    WebRTC.DestroyOnMainThread(Texture, DestroyTextureDelaySeconds);
                    Texture = null;
                    TexturePtr = IntPtr.Zero;
                }

                if (context != null && !context.IsNull)
                {
                    context.DeleteVideoRenderer(self);
                    WebRTC.Table?.Remove(self);
                }
                self = IntPtr.Zero;
            }

            GC.SuppressFinalize(this);
        }

        internal void OnVideoFrameResizeInternal(int width, int height)
        {
            if (disposed || width <= 0 || height <= 0)
            {
                return;
            }

            if (m_pendingTexture != null)
            {
                if (m_pendingTexture.width == width && m_pendingTexture.height == height)
                {
                    return;
                }

                // Rapid resize superseded the pending texture before it was published.
                DiscardPendingTexture();
            }
            else if (!ReferenceEquals(m_pendingTexture, null))
            {
                m_pendingTexture = null;
                m_pendingTexturePtr = IntPtr.Zero;
                m_pendingUploadCount = 0;
            }

            if (Texture != null &&
                Texture.width == width &&
                Texture.height == height)
            {
                return;
            }

            var format = WebRTC.GetSupportedGraphicsFormat(SystemInfo.graphicsDeviceType);
            var nextTexture = new Texture2D(width, height, format, TextureCreationFlags.None);
            var nextTexturePtr = nextTexture.GetNativeTexturePtr();

            if (Texture == null || customTextureUpload)
            {
                var previousTexture = Texture;
                Texture = nextTexture;
                TexturePtr = nextTexturePtr;
                if (!ReferenceEquals(previousTexture, null))
                {
                    WebRTC.DestroyOnMainThread(previousTexture, DestroyTextureDelaySeconds);
                }
                track.OnVideoFrameResize(Texture);
                return;
            }

            m_pendingTexture = nextTexture;
            m_pendingTexturePtr = nextTexturePtr;
            m_pendingUploadCount = 0;
        }

        private void PublishPendingTexture()
        {
            var previousTexture = Texture;
            Texture = m_pendingTexture;
            TexturePtr = m_pendingTexturePtr;
            m_pendingTexture = null;
            m_pendingTexturePtr = IntPtr.Zero;
            m_pendingUploadCount = 0;

            if (!ReferenceEquals(previousTexture, null))
            {
                WebRTC.DestroyOnMainThread(previousTexture, DestroyTextureDelaySeconds);
            }

            track.OnVideoFrameResize(Texture);
        }

        private void DiscardPendingTexture()
        {
            var discarded = m_pendingTexture;
            var wasUploaded = m_pendingUploadCount > 0;
            m_pendingTexture = null;
            m_pendingTexturePtr = IntPtr.Zero;
            m_pendingUploadCount = 0;

            if (!ReferenceEquals(discarded, null))
            {
                WebRTC.DestroyOnMainThread(discarded, wasUploaded ? DestroyTextureDelaySeconds : 0f);
            }
        }

        [AOT.MonoPInvokeCallback(typeof(DelegateVideoFrameResize))]
        static void OnVideoFrameResize(IntPtr ptrRenderer, int width, int height)
        {
            WebRTC.Sync(ptrRenderer, () =>
            {
                if (WebRTC.Table[ptrRenderer] is UnityVideoRenderer renderer)
                {
                    renderer.OnVideoFrameResizeInternal(width, height);
                }
            });
        }
    }

    internal static class CopyTextureHelper
    {
        // Blit parameter to flip vertically
        private static readonly Vector2 s_verticalScale = new Vector2(1f, -1f);
        private static readonly Vector2 s_verticalOffset = new Vector2(0f, 1f);
        // Blit parameter to flip horizontally
        private static readonly Vector2 s_horizontalScale = new Vector2(-1f, 1f);
        private static readonly Vector2 s_horixontalOffset = new Vector2(1f, 0f);
        // Blit parameter to flip diagonally
        private static readonly Vector2 s_diagonalScale = new Vector2(-1f, -1f);
        private static readonly Vector2 s_diagonalOffset = new Vector2(1f, 1f);

        public static void HorizontalFlipCopy(Texture source, RenderTexture dest)
        {
            Graphics.Blit(source, dest, s_horizontalScale, s_horixontalOffset);
        }

        public static void VerticalFlipCopy(Texture source, RenderTexture dest)
        {
            Graphics.Blit(source, dest, s_verticalScale, s_verticalOffset);
        }

        public static void DiagonalFlipCopy(Texture source, RenderTexture dest)
        {
            Graphics.Blit(source, dest, s_diagonalScale, s_diagonalOffset);
        }
    }
}
