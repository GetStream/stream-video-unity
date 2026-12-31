using System;

namespace StreamVideo.Core.QueryBuilders.Filters
{
    /// <summary>
    /// Query filter operator type. Numeric values are pinned for binary/serialization compatibility;
    /// values 2 and 3 are intentionally reserved after removing field-wrapped logical operators.
    /// </summary>
    public enum QueryOperatorType
    {
        Exists = 0,
        Contains = 1,
        Equals = 4,
        NotEquals = 5,
        GreaterThan = 6,
        GreaterThanOrEquals = 7,
        LessThan = 8,
        LessThanOrEquals = 9,
        In = 10,
        NotIn = 11,
        Autocomplete = 12,
    }
    
    /// <summary>
    /// Extensions for <see cref="QueryOperatorType"/>
    /// </summary>
    internal static class QueryOperatorTypeExt
    {
        public static string ToOperatorKeyword(this QueryOperatorType operatorType)
        {
            switch (operatorType)
            {
                case QueryOperatorType.Exists: return "$exists";
                case QueryOperatorType.Contains: return "$contains";
                case QueryOperatorType.Equals: return "$eq";
                case QueryOperatorType.NotEquals: return "$neq";
                case QueryOperatorType.GreaterThan: return "$gt";
                case QueryOperatorType.GreaterThanOrEquals: return "$gte";
                case QueryOperatorType.LessThan: return "$lt";
                case QueryOperatorType.LessThanOrEquals: return "$lte";
                case QueryOperatorType.In: return "$in";
                case QueryOperatorType.NotIn: return "$nin";
                case QueryOperatorType.Autocomplete: return "$autocomplete";
                default:
                    throw new ArgumentOutOfRangeException(nameof(operatorType), operatorType, null);
            }
        }
    }
}