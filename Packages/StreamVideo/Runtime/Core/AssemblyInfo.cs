#if UNITY_EDITOR || STREAM_TESTS_ENABLED || STREAM_DEBUG_ENABLED
using System.Runtime.CompilerServices;
#endif

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("StreamVideo.ExampleProject.UIToolkit")]

#if STREAM_VIDEO_ADB_TEST_HOOK && (UNITY_EDITOR || DEVELOPMENT_BUILD)
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("StreamVideo.DevTools.AdbTestHook")]
#endif

#if UNITY_EDITOR
[assembly: InternalsVisibleTo("StreamVideo.EditorTools")]
[assembly: InternalsVisibleTo("StreamVideo.Tests.Editor")]
#endif

#if STREAM_DEBUG_ENABLED
[assembly: InternalsVisibleTo("StreamVideo.DevTools.AudioProcessingDebug")]
[assembly: InternalsVisibleTo("StreamVideo.ExampleProject")]
#endif

#if STREAM_TESTS_ENABLED || UNITY_EDITOR
[assembly: InternalsVisibleTo("DynamicProxyGenAssembly2")]
[assembly: InternalsVisibleTo("StreamVideo.Tests.Runtime")]
[assembly: InternalsVisibleTo("StreamVideo.Tests.Shared")]
#endif