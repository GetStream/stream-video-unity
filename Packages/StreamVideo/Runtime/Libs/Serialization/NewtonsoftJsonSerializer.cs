using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace StreamVideo.Libs.Serialization
{
    /// <summary>
    /// https://www.newtonsoft.com/ Json implementation of <see cref="ISerializer"/>
    /// </summary>
    internal class NewtonsoftJsonSerializer : ISerializer
    {
        public string Serialize<TType>(TType obj)
            => JsonConvert.SerializeObject(obj, Formatting.None, _defaultSettings);

        public string Serialize<TType>(TType obj, ISerializationOptions serializationOptions)
        {
            var settings = CreateCustomSettings(serializationOptions);
            return JsonConvert.SerializeObject(obj, Formatting.None, settings);
        }

        private JsonSerializerSettings CreateCustomSettings(ISerializationOptions serializationOptions)
        {
            var settings = new JsonSerializerSettings(_defaultSettings);

            if (serializationOptions.IgnorePropertyHandler != null || serializationOptions.NamingStrategy != null)
            {
                settings.ContractResolver = new JsonContractResolver(serializationOptions);
            }

            if (serializationOptions.Converters != null)
            {
                var jsonConverters = new List<JsonConverter>(serializationOptions.Converters.Length);

                foreach (var sourceConverter in serializationOptions.Converters)
                {
                    var converter = new SerializationConverter(sourceConverter);
                    jsonConverters.Add(converter);
                }

                settings.Converters = jsonConverters;

            }

            return settings;
        }

        public TType Deserialize<TType>(string serializedObj) => JsonConvert.DeserializeObject<TType>(serializedObj);

        public TTargetType TryConvertTo<TTargetType>(object serializedObj)
            => TryConvertTo<TTargetType>(serializedObj, out var value) ? value : default;

        public bool TryConvertTo<TTargetType>(object serializedObj, out TTargetType value)
        {
            var targetType = typeof(TTargetType);
            var underlyingType = Nullable.GetUnderlyingType(targetType);
            var effectiveType = underlyingType ?? targetType;
            var allowsNull = !targetType.IsValueType || underlyingType != null;

            if (serializedObj == null)
            {
                value = default;
                return allowsNull;
            }

            if (serializedObj is TTargetType targetValue)
            {
                value = targetValue;
                return true;
            }

            if (serializedObj is JToken jToken)
            {
                if (jToken.Type == JTokenType.Null || jToken.Type == JTokenType.Undefined)
                {
                    value = default;
                    return allowsNull;
                }

                if (effectiveType == typeof(string) && jToken.Type != JTokenType.String)
                {
                    value = default;
                    return false;
                }

                if (effectiveType == typeof(bool) && jToken.Type != JTokenType.Boolean)
                {
                    value = default;
                    return false;
                }

                if (IsNumericType(effectiveType) &&
                    jToken.Type != JTokenType.Integer && jToken.Type != JTokenType.Float)
                {
                    value = default;
                    return false;
                }

                try
                {
                    value = jToken.ToObject<TTargetType>();
                    return true;
                }
                catch (Exception)
                {
                    value = default;
                    return false;
                }
            }

            if (effectiveType == typeof(string) || effectiveType == typeof(bool))
            {
                value = default;
                return false;
            }

            if (IsNumericType(effectiveType) && !IsNumericValue(serializedObj))
            {
                value = default;
                return false;
            }

            try
            {
                var converted = Convert.ChangeType(serializedObj, effectiveType, CultureInfo.InvariantCulture);
                value = (TTargetType)converted;
                return true;
            }
            catch (Exception)
            {
                value = default;
                return false;
            }
        }

        private static bool IsNumericType(Type type)
            => type == typeof(sbyte) || type == typeof(byte)
               || type == typeof(short) || type == typeof(ushort)
               || type == typeof(int) || type == typeof(uint)
               || type == typeof(long) || type == typeof(ulong)
               || type == typeof(float) || type == typeof(double)
               || type == typeof(decimal);

        private static bool IsNumericValue(object value)
            => value is sbyte || value is byte
               || value is short || value is ushort
               || value is int || value is uint
               || value is long || value is ulong
               || value is float || value is double
               || value is decimal;

        public object DeserializeObject(string serializedObj) => JsonConvert.DeserializeObject(serializedObj);

        public bool TryPeekValue<TValue>(string serializedObj, string key, out TValue value)
        {
            var wrapperJObject = JObject.Parse(serializedObj);
            if (!wrapperJObject.ContainsKey(key))
            {
                value = default;
                return false;
            }

            var obj = wrapperJObject[key];

            if (obj is JObject childJObject)
            {
                value = childJObject.ToObject<TValue>();
                return true;
            }

            if (obj is JToken childToken)
            {
                value = childToken.Value<TValue>();
                return true;
            }

            throw new Exception("Unhandled object type: " + obj.GetType());
        }
        
        private readonly JsonSerializerSettings _defaultSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Ignore,
        };
    }
}