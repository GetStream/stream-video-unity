using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Core.QueryBuilders.Sort
{
    /// <summary>
    /// Fields that you can use to sort <see cref="CallMember"/> query results when using <see cref="IStreamCall.QueryMembersAsync"/>.
    /// </summary>
    public readonly struct CallMemberSortField
    {
        public static CallMemberSortField UserId => new CallMemberSortField("user_id");
        public static CallMemberSortField CreatedAt => new CallMemberSortField("created_at");

        /// <summary>
        /// Unchecked raw escape hatch for sorting by a custom field name on <see cref="CallMember"/> queries.
        /// The Stream Video API validates allowed member sort fields server-side (documented fields are
        /// <see cref="UserId"/> and <see cref="CreatedAt"/>).
        /// </summary>
        public static CallMemberSortField CustomField(string fieldName) => new CallMemberSortField(fieldName);

        internal readonly string FieldName;

        /// <summary>
        /// Unchecked raw escape hatch for specifying an arbitrary sort field wire name.
        /// The Stream Video API validates allowed member sort fields server-side.
        /// </summary>
        public CallMemberSortField(string fieldName)
        {
            FieldName = fieldName;
        }
    }
}