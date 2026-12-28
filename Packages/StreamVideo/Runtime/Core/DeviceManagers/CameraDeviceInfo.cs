using System;
using System.Threading.Tasks;

namespace StreamVideo.Core.DeviceManagers
{
    /// <summary>
    /// Represents a Physical Camera Device that can potentially be activated to capture a video stream
    /// </summary>
    public readonly struct CameraDeviceInfo : IEquatable<CameraDeviceInfo>
    {
        public string Name { get; }
        public bool IsFrontFacing { get; }

        internal CameraDeviceInfo(string name, bool isFrontFacing, IStreamVideoDeviceManager videoDeviceManager)
        {
            _videoDeviceManager = videoDeviceManager;
            Name = name;
            IsFrontFacing = isFrontFacing;
        }

        public bool Equals(CameraDeviceInfo other)
            => Name == other.Name && IsFrontFacing == other.IsFrontFacing;

        public override bool Equals(object obj) => obj is CameraDeviceInfo other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((Name != null ? Name.GetHashCode() : 0) * 397) ^ IsFrontFacing.GetHashCode();
            }
        }

        public static bool operator ==(CameraDeviceInfo left, CameraDeviceInfo right) => left.Equals(right);

        public static bool operator !=(CameraDeviceInfo left, CameraDeviceInfo right) => !left.Equals(right);

        public Task<bool> TestDeviceAsync() => _videoDeviceManager.TestDeviceAsync(this);

        public override string ToString() => string.IsNullOrEmpty(Name) ? "None" : Name;

        internal bool IsValid => !string.IsNullOrEmpty(Name);

        private readonly IStreamVideoDeviceManager _videoDeviceManager;
    }
}