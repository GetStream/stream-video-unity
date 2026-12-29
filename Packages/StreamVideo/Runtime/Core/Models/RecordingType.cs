using System;

namespace StreamVideo.Core.Models
{
    /// <summary>
    /// Identifies the type of a call recording (e.g., <see cref="Composite"/>, <see cref="Individual"/>,
    /// or <see cref="Raw"/>). Extensible for future backend recording types via <see cref="RecordingType(string)"/>.
    /// </summary>
    public readonly struct RecordingType : IEquatable<RecordingType>
    {
        public static readonly RecordingType Composite = new RecordingType("composite");
        public static readonly RecordingType Individual = new RecordingType("individual");
        public static readonly RecordingType Raw = new RecordingType("raw");

        public RecordingType(string value)
        {
            _value = value;
        }

        public string Value => _value;

        public override string ToString() => _value ?? string.Empty;

        public bool Equals(RecordingType other) => string.Equals(_value, other._value, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is RecordingType other && Equals(other);

        public override int GetHashCode() => _value != null ? StringComparer.Ordinal.GetHashCode(_value) : 0;

        public static bool operator ==(RecordingType left, RecordingType right) => left.Equals(right);

        public static bool operator !=(RecordingType left, RecordingType right) => !left.Equals(right);

        public static implicit operator RecordingType(string value) => new RecordingType(value);

        public static implicit operator string(RecordingType type) => type._value;

        internal static RecordingType FromDtoOrDefault(string value)
            => string.IsNullOrWhiteSpace(value) ? Composite : new RecordingType(value);

        private readonly string _value;
    }
}
