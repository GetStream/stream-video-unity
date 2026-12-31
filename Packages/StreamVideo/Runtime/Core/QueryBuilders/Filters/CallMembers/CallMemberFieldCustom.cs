using System.Collections.Generic;
using StreamVideo.Core.Models;

namespace StreamVideo.Core.QueryBuilders.Filters.CallMembers
{
    /// <summary>
    /// Filter by <see cref="CallMember"/> custom field.
    /// </summary>
    public sealed class CallMemberFieldCustom : BaseFieldToFilter
    {
        public override string FieldName { get; }

        public CallMemberFieldCustom(string customFieldName)
        {
            //StreamAsserts.AssertNotNullOrEmpty(customFieldName, nameof(customFieldName));
            FieldName = NormalizeCustomFieldName(customFieldName);
        }

        /// <summary>
        /// Return only members where <see cref="CallMember"/> custom field has a value EQUAL to the provided one.
        /// </summary>
        public FieldFilterRule EqualsTo(string value) => InternalEqualsTo(value);
        
        /// <summary>
        /// Return only members where <see cref="CallMember"/> custom field has a value EQUAL to ANY of the provided values.
        /// </summary>
        public FieldFilterRule In(IEnumerable<string> values) => InternalIn(values);
        
        /// <summary>
        /// Return only members where <see cref="CallMember"/> custom field has a value EQUAL to ANY of the provided values.
        /// </summary>
        public FieldFilterRule In(params string[] values) => InternalIn(values);
    }
}