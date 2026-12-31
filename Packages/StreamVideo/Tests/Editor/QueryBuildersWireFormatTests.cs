#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.Models;
using StreamVideo.Core.QueryBuilders.Filters;
using StreamVideo.Core.QueryBuilders.Filters.CallMembers;
using StreamVideo.Core.QueryBuilders.Filters.Calls;
using StreamVideo.Core.QueryBuilders.Sort;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Serialization;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Wire-format snapshot tests for <see cref="CallFilter"/>, <see cref="CallMemberFilter"/>,
    /// <see cref="CallMemberSortField"/>, <see cref="FieldFilterRule"/>, and <see cref="QueryOperatorType"/>.
    /// </summary>
    internal sealed class QueryBuildersWireFormatTests
    {
        [SetUp]
        public void SetUp()
        {
            _serializer = new NewtonsoftJsonSerializer();
        }

        [Test]
        public void When_filtering_member_by_user_id_string_expect_user_id_wire_field()
        {
            var canonicalJson = SerializeFilterConditions(CallMemberFilter.UserId.EqualsTo("user-1"));
            Assert.That(canonicalJson, Is.EqualTo("{\"user_id\":{\"$eq\":\"user-1\"}}"),
                "CallMemberFilter.UserId.EqualsTo must emit user_id with $eq.");

            var aliasJson = SerializeFilterConditions(CallMemberFilter.Id.EqualsTo("user-1"));
            Assert.That(aliasJson, Is.EqualTo("{\"user_id\":{\"$eq\":\"user-1\"}}"),
                "CallMemberFilter.Id compatibility alias must emit user_id with $eq.");

            var inJson = SerializeFilterConditions(CallMemberFilter.UserId.In("user-1", "user-2"));
            Assert.That(inJson, Is.EqualTo("{\"user_id\":{\"$in\":[\"user-1\",\"user-2\"]}}"),
                "CallMemberFilter.UserId.In must emit user_id with $in.");
        }

        [Test]
        public void When_filtering_member_by_call_member_instance_expect_user_id_wire_field()
        {
            var member = CreateCallMember("member-42", includeUser: false);

            var canonicalJson = SerializeFilterConditions(CallMemberFilter.UserId.EqualsTo(member));
            Assert.That(canonicalJson, Is.EqualTo("{\"user_id\":{\"$eq\":\"member-42\"}}"),
                "CallMemberFilter.UserId.EqualsTo(CallMember) must emit user_id from CallMember.UserId.");

            var aliasJson = SerializeFilterConditions(CallMemberFilter.Id.EqualsTo(member));
            Assert.That(aliasJson, Is.EqualTo("{\"user_id\":{\"$eq\":\"member-42\"}}"),
                "CallMemberFilter.Id.EqualsTo(CallMember) must emit user_id from CallMember.UserId.");

            var paramsInJson = SerializeFilterConditions(CallMemberFilter.UserId.In(member));
            Assert.That(paramsInJson, Is.EqualTo("{\"user_id\":{\"$in\":[\"member-42\"]}}"),
                "CallMemberFilter.UserId.In(params CallMember[]) must emit user_id array.");

            var enumerableInJson = SerializeFilterConditions(
                CallMemberFilter.UserId.In((IEnumerable<CallMember>)new[] { member }));
            Assert.That(enumerableInJson, Is.EqualTo("{\"user_id\":{\"$in\":[\"member-42\"]}}"),
                "CallMemberFilter.UserId.In(IEnumerable<CallMember>) must emit user_id array.");
        }

        [Test]
        public void When_filtering_member_custom_field_expect_single_custom_prefix()
        {
            var bareJson = SerializeFilterConditions(CallMemberFilter.Custom("tag").EqualsTo("vip"));
            Assert.That(bareJson, Is.EqualTo("{\"custom.tag\":{\"$eq\":\"vip\"}}"),
                "Bare member custom key must be normalized with the custom. prefix.");

            var prefixedJson = SerializeFilterConditions(CallMemberFilter.Custom("custom.tag").EqualsTo("vip"));
            Assert.That(prefixedJson, Is.EqualTo("{\"custom.tag\":{\"$eq\":\"vip\"}}"),
                "Already-prefixed member custom key must not be double-prefixed.");

            var nestedInJson = SerializeFilterConditions(CallMemberFilter.Custom("custom.nested.tag").In("a", "b"));
            Assert.That(nestedInJson, Is.EqualTo("{\"custom.nested.tag\":{\"$in\":[\"a\",\"b\"]}}"),
                "Nested already-prefixed member custom key must stay normalized once.");

            var caseSensitiveJson = SerializeFilterConditions(CallMemberFilter.Custom("CUSTOM.tag").EqualsTo("vip"));
            Assert.That(caseSensitiveJson, Is.EqualTo("{\"custom.CUSTOM.tag\":{\"$eq\":\"vip\"}}"),
                "Custom prefix normalization must be ordinal and case-sensitive.");

            Assert.That(CallMemberFilter.Custom(string.Empty).FieldName, Is.EqualTo(string.Empty),
                "Empty member custom key must not throw or synthesize a bare 'custom.' prefix.");
            Assert.That(CallMemberFilter.Custom(null).FieldName, Is.Null,
                "Null member custom key must not throw or synthesize a bare 'custom.' prefix.");
        }

        [Test]
        public void When_filtering_call_custom_field_expect_single_custom_prefix()
        {
            var bareEqJson = SerializeFilterConditions(CallFilter.Custom("tag").EqualsTo("vip"));
            Assert.That(bareEqJson, Is.EqualTo("{\"custom.tag\":{\"$eq\":\"vip\"}}"),
                "Bare call custom key must be normalized with the custom. prefix.");

            var prefixedEqJson = SerializeFilterConditions(CallFilter.Custom("custom.tag").EqualsTo("vip"));
            Assert.That(prefixedEqJson, Is.EqualTo("{\"custom.tag\":{\"$eq\":\"vip\"}}"),
                "Already-prefixed call custom key must not be double-prefixed.");

            var bareInJson = SerializeFilterConditions(CallFilter.Custom("tag").In("xbox", "ps", "switch"));
            Assert.That(bareInJson, Is.EqualTo("{\"custom.tag\":{\"$in\":[\"xbox\",\"ps\",\"switch\"]}}"),
                "CallFilter.Custom(bare).In must emit custom.<key> with $in.");

            var prefixedInJson = SerializeFilterConditions(CallFilter.Custom("custom.tag").In("xbox", "ps"));
            Assert.That(prefixedInJson, Is.EqualTo("{\"custom.tag\":{\"$in\":[\"xbox\",\"ps\"]}}"),
                "CallFilter.Custom(prefixed).In must not double-prefix.");

            Assert.That(CallFilter.Custom(string.Empty).FieldName, Is.EqualTo(string.Empty),
                "Empty call custom key must not throw or synthesize a bare 'custom.' prefix.");
            Assert.That(CallFilter.Custom(null).FieldName, Is.Null,
                "Null call custom key must not throw or synthesize a bare 'custom.' prefix.");
        }

        [Test]
        public void When_filtering_updated_at_expect_updated_at_wire_field()
        {
            var ts = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

            var callUpdated = ParseJsonPreservingStrings(
                SerializeFilterConditions(CallFilter.UpdatedAt.GreaterThanOrEquals(ts)));
            Assert.That(callUpdated.ContainsKey("updated_at"), Is.True,
                "CallFilter.UpdatedAt must emit updated_at.");
            Assert.That(callUpdated.ContainsKey("update_at"), Is.False,
                "CallFilter.UpdatedAt must not emit typo update_at.");
            Assert.That(callUpdated["updated_at"]["$gte"].Type, Is.EqualTo(JTokenType.String),
                "CallFilter.UpdatedAt must serialize the timestamp as a JSON string.");
            Assert.That(callUpdated["updated_at"]["$gte"].Value<string>(), Is.EqualTo("2026-12-31T12:00:00.000+00:00"),
                "CallFilter.UpdatedAt must serialize the RFC3339 timestamp under $gte.");

            var memberUpdated = ParseJsonPreservingStrings(
                SerializeFilterConditions(CallMemberFilter.UpdatedAt.GreaterThanOrEquals(ts)));
            Assert.That(memberUpdated.ContainsKey("updated_at"), Is.True,
                "CallMemberFilter.UpdatedAt must emit updated_at.");
            Assert.That(memberUpdated.ContainsKey("update_at"), Is.False,
                "CallMemberFilter.UpdatedAt must not emit typo update_at.");
            Assert.That(memberUpdated["updated_at"]["$gte"].Type, Is.EqualTo(JTokenType.String),
                "CallMemberFilter.UpdatedAt must serialize the timestamp as a JSON string.");
            Assert.That(memberUpdated["updated_at"]["$gte"].Value<string>(),
                Is.EqualTo("2026-12-31T12:00:00.000+00:00"),
                "CallMemberFilter.UpdatedAt must serialize the RFC3339 timestamp under $gte.");

            Assert.That(CallFilter.CreatedAt.FieldName, Is.EqualTo("created_at"),
                "CallFilter.CreatedAt must continue emitting created_at.");
            Assert.That(CallMemberFilter.CreatedAt.FieldName, Is.EqualTo("created_at"),
                "CallMemberFilter.CreatedAt must continue emitting created_at.");
        }

        [Test]
        public void When_filtering_call_members_with_equals_to_expect_singleton_in_operator()
        {
            var byIdJson = SerializeFilterConditions(CallFilter.Members.EqualsTo("user-1"));
            Assert.That(byIdJson, Is.EqualTo("{\"members\":{\"$in\":[\"user-1\"]}}"),
                "CallFilter.Members.EqualsTo(string) must emit a singleton $in array.");

            var user = Substitute.For<IStreamVideoUser>();
            user.Id.Returns("user-2");

            var byUserJson = SerializeFilterConditions(CallFilter.Members.EqualsTo(user));
            Assert.That(byUserJson, Is.EqualTo("{\"members\":{\"$in\":[\"user-2\"]}}"),
                "CallFilter.Members.EqualsTo(IStreamVideoUser) must emit a singleton $in array.");

            Assert.Throws<ArgumentNullException>(() => CallFilter.Members.EqualsTo((IStreamVideoUser)null),
                "CallFilter.Members.EqualsTo(null user) must throw ArgumentNullException.");
        }

        [Test]
        public void When_filtering_call_members_with_sfu_only_participant_or_member_without_user_expect_user_id_used()
        {
            var sfuParticipant = Substitute.For<IStreamVideoCallParticipant>();
            sfuParticipant.UserId.Returns("sfu-only-user");
            sfuParticipant.User.Returns((IStreamVideoUser)null);

            var paramsParticipantJson = SerializeFilterConditions(CallFilter.Members.In(sfuParticipant));
            Assert.That(paramsParticipantJson, Is.EqualTo("{\"members\":{\"$in\":[\"sfu-only-user\"]}}"),
                "CallFilter.Members.In(params IStreamVideoCallParticipant[]) must read UserId without NRE when User is null.");

            var enumParticipantJson = SerializeFilterConditions(
                CallFilter.Members.In((IEnumerable<IStreamVideoCallParticipant>)new[] { sfuParticipant }));
            Assert.That(enumParticipantJson, Is.EqualTo("{\"members\":{\"$in\":[\"sfu-only-user\"]}}"),
                "CallFilter.Members.In(IEnumerable<IStreamVideoCallParticipant>) must read UserId without NRE when User is null.");

            var memberWithoutUser = CreateCallMember("member-no-user", includeUser: false);

            var paramsMemberJson = SerializeFilterConditions(CallFilter.Members.In(memberWithoutUser));
            Assert.That(paramsMemberJson, Is.EqualTo("{\"members\":{\"$in\":[\"member-no-user\"]}}"),
                "CallFilter.Members.In(params CallMember[]) must read UserId without NRE when User is null.");

            var enumMemberJson = SerializeFilterConditions(
                CallFilter.Members.In((IEnumerable<CallMember>)new[] { memberWithoutUser }));
            Assert.That(enumMemberJson, Is.EqualTo("{\"members\":{\"$in\":[\"member-no-user\"]}}"),
                "CallFilter.Members.In(IEnumerable<CallMember>) must read UserId without NRE when User is null.");

            Assert.Throws<ArgumentNullException>(
                () => CallFilter.Members.In((IEnumerable<IStreamVideoCallParticipant>)null),
                "Null participant sequence must throw ArgumentNullException.");
            Assert.Throws<ArgumentNullException>(
                () => CallFilter.Members.In(new IStreamVideoCallParticipant[] { null }),
                "Null participant element must throw ArgumentNullException.");
            Assert.Throws<ArgumentNullException>(
                () => CallFilter.Members.In((IEnumerable<CallMember>)null),
                "Null CallMember sequence must throw ArgumentNullException.");
            Assert.Throws<ArgumentNullException>(
                () => CallFilter.Members.In(new CallMember[] { null }),
                "Null CallMember element must throw ArgumentNullException.");
        }

        [Test]
        public void When_filtering_call_id_with_equals_to_expect_id_and_eq_operator()
        {
            var json = SerializeFilterConditions(CallFilter.Id.EqualsTo("call-123"));
            Assert.That(json, Is.EqualTo("{\"id\":{\"$eq\":\"call-123\"}}"),
                "Scalar CallFilter.Id.EqualsTo must still emit id with $eq.");
        }

        [Test]
        public void When_inspecting_query_operator_type_values_expect_pinned_integers_and_no_and_or()
        {
            Assert.That((int)QueryOperatorType.Exists, Is.EqualTo(0), "Exists must stay pinned at 0.");
            Assert.That((int)QueryOperatorType.Contains, Is.EqualTo(1), "Contains must stay pinned at 1.");
            Assert.That((int)QueryOperatorType.Equals, Is.EqualTo(4), "Equals must stay pinned at 4.");
            Assert.That((int)QueryOperatorType.NotEquals, Is.EqualTo(5), "NotEquals must stay pinned at 5.");
            Assert.That((int)QueryOperatorType.GreaterThan, Is.EqualTo(6), "GreaterThan must stay pinned at 6.");
            Assert.That((int)QueryOperatorType.GreaterThanOrEquals, Is.EqualTo(7),
                "GreaterThanOrEquals must stay pinned at 7.");
            Assert.That((int)QueryOperatorType.LessThan, Is.EqualTo(8), "LessThan must stay pinned at 8.");
            Assert.That((int)QueryOperatorType.LessThanOrEquals, Is.EqualTo(9),
                "LessThanOrEquals must stay pinned at 9.");
            Assert.That((int)QueryOperatorType.In, Is.EqualTo(10), "In must stay pinned at 10.");
            Assert.That((int)QueryOperatorType.NotIn, Is.EqualTo(11), "NotIn must stay pinned at 11.");
            Assert.That((int)QueryOperatorType.Autocomplete, Is.EqualTo(12), "Autocomplete must stay pinned at 12.");

            var names = Enum.GetNames(typeof(QueryOperatorType));
            Assert.That(names, Has.Length.EqualTo(11),
                "QueryOperatorType must contain exactly the 11 retained field operators.");
            Assert.That(names, Does.Not.Contain("And"), "QueryOperatorType.And must be removed.");
            Assert.That(names, Does.Not.Contain("Or"), "QueryOperatorType.Or must be removed.");
            Assert.That(Enum.IsDefined(typeof(QueryOperatorType), 2), Is.False,
                "Numeric slot 2 must remain unused after removing And.");
            Assert.That(Enum.IsDefined(typeof(QueryOperatorType), 3), Is.False,
                "Numeric slot 3 must remain unused after removing Or.");

            Assert.Throws<ArgumentOutOfRangeException>(() => ((QueryOperatorType)2).ToOperatorKeyword(),
                "Removed slot 2 must throw ArgumentOutOfRangeException in ToOperatorKeyword.");
            Assert.Throws<ArgumentOutOfRangeException>(() => ((QueryOperatorType)3).ToOperatorKeyword(),
                "Removed slot 3 must throw ArgumentOutOfRangeException in ToOperatorKeyword.");
        }

        [Test]
        public void When_sorting_call_members_expect_documented_fields_and_raw_escape_hatch()
        {
            var sort = CallMemberSort
                .OrderByDescending(CallMemberSortField.CreatedAt)
                .ThenByAscending(CallMemberSortField.UserId);

            var sortParams = sort.ToSortParamRequestList();
            Assert.That(sortParams, Has.Count.EqualTo(2), "Sort list must include both configured sort fields.");
            Assert.That(sortParams[0].Field, Is.EqualTo("created_at"), "First sort field must be created_at.");
            Assert.That(sortParams[0].Direction, Is.EqualTo(-1), "First sort direction must be descending (-1).");
            Assert.That(sortParams[1].Field, Is.EqualTo("user_id"), "Second sort field must be user_id.");
            Assert.That(sortParams[1].Direction, Is.EqualTo(1), "Second sort direction must be ascending (1).");

            var rawSort = CallMemberSort
                .OrderByAscending(new CallMemberSortField("raw_sort_field"))
                .ThenByDescending(CallMemberSortField.CustomField("custom_sort_field"))
                .ToSortParamRequestList();
            Assert.That(rawSort[0].Field, Is.EqualTo("raw_sort_field"),
                "Public CallMemberSortField(string) constructor must stay available as a raw escape hatch.");
            Assert.That(rawSort[1].Field, Is.EqualTo("custom_sort_field"),
                "CallMemberSortField.CustomField(string) must stay available as a raw escape hatch.");

            var predefinedProps = typeof(CallMemberSortField)
                .GetProperties(BindingFlags.Public | BindingFlags.Static)
                .Select(p => p.Name)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();
            Assert.That(predefinedProps, Is.EqualTo(new[] { "CreatedAt", "UserId" }),
                "CallMemberSortField must expose only API-accepted predefined sort fields (CreatedAt and UserId).");
        }

        [Test]
        public void When_building_filter_conditions_with_duplicate_field_rules_expect_merge_different_and_last_write_wins_same()
        {
            var t1 = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);
            var t2 = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);

            var mergedJson = SerializeFilterConditions(
                CallFilter.UpdatedAt.GreaterThan(t1),
                CallFilter.UpdatedAt.LessThan(t2));
            var merged = ParseJsonPreservingStrings(mergedJson);
            Assert.That(merged["updated_at"]["$gt"].Type, Is.EqualTo(JTokenType.String),
                "Different operators on the same field must serialize $gt as a JSON string.");
            Assert.That(merged["updated_at"]["$gt"].Value<string>(), Is.EqualTo("2026-12-30T00:00:00.000+00:00"),
                "Different operators on the same field must preserve $gt.");
            Assert.That(merged["updated_at"]["$lt"].Type, Is.EqualTo(JTokenType.String),
                "Different operators on the same field must serialize $lt as a JSON string.");
            Assert.That(merged["updated_at"]["$lt"].Value<string>(), Is.EqualTo("2026-12-31T00:00:00.000+00:00"),
                "Different operators on the same field must merge $lt alongside $gt.");

            var overwriteJson = SerializeFilterConditions(
                CallMemberFilter.Role.EqualsTo("user"),
                CallMemberFilter.Role.EqualsTo("admin"));
            Assert.That(overwriteJson, Is.EqualTo("{\"role\":{\"$eq\":\"admin\"}}"),
                "Identical operator keys on the same field must keep last-write-wins behavior without throwing.");
        }

        private string SerializeFilterConditions(params IFieldFilterRule[] rules)
        {
            var conditions = FieldFilterRule.BuildFilterConditions(rules);
            return _serializer.Serialize(conditions);
        }

        private static JObject ParseJsonPreservingStrings(string json)
        {
            using (var stringReader = new StringReader(json))
            using (var jsonReader = new JsonTextReader(stringReader) { DateParseHandling = DateParseHandling.None })
            {
                return JObject.Load(jsonReader);
            }
        }

        private static CallMember CreateCallMember(string userId, bool includeUser)
        {
            var member = new CallMember();
            var cache = Substitute.For<ICache>();
            UserResponseInternalDTO userDto = null;
            if (includeUser)
            {
                userDto = new UserResponseInternalDTO
                {
                    Id = userId,
                    Custom = new Dictionary<string, object>(),
                };
            }

            ((IStateLoadableFrom<MemberResponseInternalDTO, CallMember>)member).LoadFromDto(
                new MemberResponseInternalDTO
                {
                    UserId = userId,
                    Role = "user",
                    Custom = new Dictionary<string, object>(),
                    User = userDto,
                },
                cache);

            return member;
        }

        private NewtonsoftJsonSerializer _serializer;
    }
}
#endif
