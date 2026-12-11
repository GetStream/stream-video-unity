using System.Reflection;

namespace StreamVideo.Libs.Serialization
{
    internal delegate bool SerializerIgnorePropertyHandler(MemberInfo propertyInfo);
}