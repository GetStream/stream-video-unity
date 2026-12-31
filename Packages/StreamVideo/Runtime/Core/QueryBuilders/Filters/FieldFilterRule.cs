using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StreamVideo.Core.QueryBuilders.Filters
{
    public sealed class FieldFilterRule : IFieldFilterRule
    {
        public string Field { get; }
        public QueryOperatorType OperatorType { get; }
        public object Value { get; }

        public FieldFilterRule(string field, QueryOperatorType operatorType, bool value)
        {
            Field = field;
            OperatorType = operatorType;
            Value = value;
        }

        public FieldFilterRule(string field, QueryOperatorType operatorType, string value)
        {
            Field = field;
            OperatorType = operatorType;
            Value = value;
        }
        
        public FieldFilterRule(string field, QueryOperatorType operatorType, int value)
        {
            Field = field;
            OperatorType = operatorType;
            Value = value;
        }

        public FieldFilterRule(string field, QueryOperatorType operatorType, DateTime value)
        {
            Field = field;
            OperatorType = operatorType;
            Value = ToRfc3339String(value);
        }

        public FieldFilterRule(string field, QueryOperatorType operatorType, DateTimeOffset value)
        {
            Field = field;
            OperatorType = operatorType;
            Value = ToRfc3339String(value);
        }

        public FieldFilterRule(string field, QueryOperatorType operatorType, IEnumerable<string> value)
        {
            Field = field;
            OperatorType = operatorType;
            Value = value.ToArray();
        }
        
        public FieldFilterRule(string field, QueryOperatorType operatorType, IEnumerable<DateTime> value)
        {
            Field = field;
            OperatorType = operatorType;
            Value = value.ToArray();
        }
        
        public FieldFilterRule(string field, QueryOperatorType operatorType, IEnumerable<DateTimeOffset> value)
        {
            Field = field;
            OperatorType = operatorType;
            Value = value.ToArray();
        }

        //StreamTodo: research how to reduce allocation here
        public KeyValuePair<string, object> GenerateFilterEntry()
            => new KeyValuePair<string, object>
            (
                Field, new Dictionary<string, object>
                {
                    {
                        OperatorType.ToOperatorKeyword(), Value
                    }
                }
            );

        /// <summary>
        /// Builds the <c>filter_conditions</c> payload from <paramref name="filters"/>.
        /// Rules targeting the same field with different operators are merged into a single operator dictionary
        /// (for example, <c>$gt</c> and <c>$lt</c> range bounds on one field). When multiple rules target the
        /// same field with the same operator key, last-write-wins applies and the later value overwrites the
        /// earlier one without throwing.
        /// </summary>
        internal static Dictionary<string, object> BuildFilterConditions(IEnumerable<IFieldFilterRule> filters)
        {
            if (filters == null)
            {
                return null;
            }

            Dictionary<string, object> result = null;
            foreach (var filter in filters)
            {
                if (filter == null)
                {
                    continue;
                }

                result ??= new Dictionary<string, object>();
                var entry = filter.GenerateFilterEntry();

                if (!result.TryGetValue(entry.Key, out var existing))
                {
                    result[entry.Key] = entry.Value is IDictionary<string, object> newDict
                        ? new Dictionary<string, object>(newDict)
                        : entry.Value;
                    continue;
                }

                if (existing is Dictionary<string, object> existingDict &&
                    entry.Value is IDictionary<string, object> incomingDict)
                {
                    foreach (var op in incomingDict)
                    {
                        existingDict[op.Key] = op.Value;
                    }
                }
                else
                {
                    result[entry.Key] = entry.Value is IDictionary<string, object> replacementDict
                        ? new Dictionary<string, object>(replacementDict)
                        : entry.Value;
                }
            }

            return result;
        }
        
        private static string ToRfc3339String(DateTime dateTime)
            => dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", DateTimeFormatInfo.InvariantInfo);
        
        private static string ToRfc3339String(DateTimeOffset dateTimeOffset)
            => dateTimeOffset.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", DateTimeFormatInfo.InvariantInfo);
    }
}