namespace StreamVideo.Libs.Serialization
{
    internal class SerializationOptions : ISerializationOptions
    {
        public SerializerIgnorePropertyHandler IgnorePropertyHandler { get; set; }
        public ISerializationConverter[] Converters { get; set; }
        public SerializationNamingStrategy? NamingStrategy { get; set; }
    }
}