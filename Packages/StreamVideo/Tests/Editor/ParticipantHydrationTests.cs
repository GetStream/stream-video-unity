#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Google.Protobuf.WellKnownTypes;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.v1.Sfu.Events;
using SfuCallState = StreamVideo.v1.Sfu.Models.CallState;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;
using SfuParticipantCount = StreamVideo.v1.Sfu.Models.ParticipantCount;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for SFU/Coordinator participant hydration on <see cref="StreamVideoCallParticipant"/>
    /// and nullable <see cref="IStreamVideoCallParticipant.JoinedAt"/> ordering in <see cref="CallParticipantComparer"/>.
    /// </summary>
    internal sealed class ParticipantHydrationTests
    {
        [SetUp]
        public void SetUp()
        {
            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _session = new RtcSession(
                sfuWebSocketFactory: factory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: StreamClientConfig.Default,
                networkMonitor: Substitute.For<INetworkMonitor>());
            _session.SessionId.Regenerate();

            _cache = Substitute.For<ICache>();
            _context = Substitute.For<IStatefulModelContext>();
            _context.Cache.Returns(_cache);
            var client = CreateLowLevelClientShim(_session);
            _context.Client.Returns(client);
            _context.Logs.Returns(Substitute.For<ILogs>());
            _context.Serializer.Returns(Substitute.For<ISerializer>());

            _usersRepository = new CacheRepository<StreamVideoUser>(
                id => new StreamVideoUser(id, _usersRepository, _context),
                _cache);
            _participantsRepository = new CacheRepository<StreamVideoCallParticipant>(
                id => new StreamVideoCallParticipant(id, _participantsRepository, _context),
                _cache);

            _usersRepository.RegisterDtoIdMapping<StreamVideoUser, UserResponseInternalDTO>(dto => dto.Id);
            _usersRepository.RegisterDtoIdMapping<StreamVideoUser, OwnUserResponseInternalDTO>(dto => dto.Id);
            _participantsRepository.RegisterDtoIdMapping<StreamVideoCallParticipant, CallParticipantResponseInternalDTO>(
                dto => dto.UserSessionId);
            _participantsRepository.RegisterDtoIdMapping<StreamVideoCallParticipant, SfuParticipant>(
                dto => dto.SessionId);

            _cache.Users.Returns(_usersRepository);
            _cache.CallParticipants.Returns(_participantsRepository);

            _session.SetCache(_cache);
        }

        [TearDown]
        public void TearDown()
        {
            _participantsRepository?.Clear();
            _usersRepository?.Clear();
            _session?.Dispose();
        }

        [Test]
        public void When_sfu_only_participant_has_joined_at_expect_joined_at_and_identity_populated()
        {
            var joinedAt = new DateTimeOffset(2026, 12, 29, 10, 15, 30, TimeSpan.Zero);

            var participant = _cache.TryCreateOrUpdate(new SfuParticipant
            {
                SessionId = "session-sfu-1",
                UserId = "user-sfu-1",
                Name = "Alice",
                Image = "https://example.com/alice.png",
                JoinedAt = Timestamp.FromDateTimeOffset(joinedAt),
            });

            Assert.That(participant.JoinedAt, Is.EqualTo(joinedAt),
                "SFU participant with joined_at must populate JoinedAt.");
            Assert.That(participant.UserId, Is.EqualTo("user-sfu-1"),
                "SFU participant must populate UserId.");
            Assert.That(participant.SessionId, Is.EqualTo("session-sfu-1"),
                "SFU participant must populate SessionId.");
            Assert.That(participant.Name, Is.EqualTo("Alice"),
                "SFU participant must populate Name.");
            Assert.That(participant.Image, Is.EqualTo("https://example.com/alice.png"),
                "SFU participant must populate Image.");
            Assert.That(participant.User, Is.Null,
                "SFU-only participant without a cached user must leave User null.");
        }

        [Test]
        public void When_sfu_only_participant_has_null_joined_at_expect_joined_at_is_null()
        {
            var participant = _cache.TryCreateOrUpdate(new SfuParticipant
            {
                SessionId = "session-sfu-null",
                UserId = "user-sfu-null",
                Name = "Bob",
                JoinedAt = null,
            });

            Assert.That(participant.JoinedAt, Is.Null,
                "SFU participant omitting joined_at must expose null JoinedAt instead of DateTimeOffset.MinValue.");
            Assert.That(participant.Name, Is.EqualTo("Bob"),
                "SFU participant omitting joined_at must still populate Name.");
            Assert.That(participant.User, Is.Null,
                "SFU-only participant without a cached user must leave User null.");
        }

        [Test]
        public void When_sfu_only_participant_has_cached_user_expect_user_resolved_and_empty_profile_hydrated()
        {
            var cachedUser = _cache.TryCreateOrUpdate(new UserResponseInternalDTO
            {
                Id = "user-cached",
                Name = "Cached Carol",
                Image = "https://example.com/carol.png",
            });
            var joinedAt = new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.Zero);

            var participant = _cache.TryCreateOrUpdate(new SfuParticipant
            {
                SessionId = "session-cached",
                UserId = "user-cached",
                JoinedAt = Timestamp.FromDateTimeOffset(joinedAt),
            });

            Assert.That(participant.User, Is.SameAs(cachedUser),
                "SFU participant must resolve User from Cache.Users when present.");
            Assert.That(participant.Name, Is.EqualTo("Cached Carol"),
                "SFU participant with empty Name must hydrate Name from resolved cached User.");
            Assert.That(participant.Image, Is.EqualTo("https://example.com/carol.png"),
                "SFU participant with empty Image must hydrate Image from resolved cached User.");
            Assert.That(participant.JoinedAt, Is.EqualTo(joinedAt),
                "SFU participant must populate JoinedAt alongside cached User resolution.");
        }

        [Test]
        public void When_partial_sfu_update_omits_joined_at_name_and_image_expect_existing_values_preserved()
        {
            var joinedAt = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
            var participant = _cache.TryCreateOrUpdate(new SfuParticipant
            {
                SessionId = "session-partial",
                UserId = "user-partial",
                Name = "Dana",
                Image = "https://example.com/dana.png",
                JoinedAt = Timestamp.FromDateTimeOffset(joinedAt),
            });

            participant.UpdateIdentityFromSfu(new SfuParticipant
            {
                SessionId = "session-partial",
                UserId = "user-partial",
                Name = string.Empty,
                Image = string.Empty,
                JoinedAt = null,
                PublishedTracks = { SfuTrackType.Video },
            });

            Assert.That(participant.JoinedAt, Is.EqualTo(joinedAt),
                "Partial SFU update omitting joined_at must not overwrite an existing non-null JoinedAt.");
            Assert.That(participant.Name, Is.EqualTo("Dana"),
                "Partial SFU update with empty Name must not clobber existing non-empty Name.");
            Assert.That(participant.Image, Is.EqualTo("https://example.com/dana.png"),
                "Partial SFU update with empty Image must not clobber existing non-empty Image.");
            Assert.That(participant.IsVideoEnabled, Is.True,
                "Partial SFU update must still apply updated published tracks.");
        }

        [Test]
        public void When_coordinator_only_participant_arrives_expect_name_image_and_joined_at_hydrated()
        {
            var joinedAt = new DateTimeOffset(2026, 12, 29, 13, 30, 0, TimeSpan.Zero);

            var participant = _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-coord-1",
                JoinedAt = joinedAt,
                Role = "host",
                User = new UserResponseInternalDTO
                {
                    Id = "user-coord-1",
                    Name = "Eve",
                    Image = "https://example.com/eve.png",
                },
            });

            Assert.That(participant.SessionId, Is.EqualTo("session-coord-1"),
                "Coordinator participant must populate SessionId.");
            Assert.That(participant.UserId, Is.EqualTo("user-coord-1"),
                "Coordinator participant must populate UserId from User.Id.");
            Assert.That(participant.User, Is.Not.Null,
                "Coordinator participant must populate User.");
            Assert.That(participant.Name, Is.EqualTo("Eve"),
                "Coordinator-only participant must hydrate Name from User.Name.");
            Assert.That(participant.Image, Is.EqualTo("https://example.com/eve.png"),
                "Coordinator-only participant must hydrate Image from User.Image.");
            Assert.That(participant.JoinedAt, Is.EqualTo(joinedAt),
                "Coordinator participant with non-default JoinedAt must populate JoinedAt.");
        }

        [Test]
        public void When_coordinator_only_participant_has_default_joined_at_expect_joined_at_is_null()
        {
            var participant = _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-coord-default",
                JoinedAt = default,
                Role = "user",
                User = new UserResponseInternalDTO
                {
                    Id = "user-coord-default",
                    Name = "Frank",
                },
            });

            Assert.That(participant.JoinedAt, Is.Null,
                "Coordinator DTO with default DateTimeOffset must leave JoinedAt null instead of DateTimeOffset.MinValue.");
            Assert.That(participant.Name, Is.EqualTo("Frank"),
                "Coordinator DTO must still hydrate Name from User.Name.");
        }

        [Test]
        public void When_coordinator_arrives_then_sfu_expect_state_hydrated_and_not_clobbered()
        {
            var coordJoinedAt = new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero);

            var participant = _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-c-then-s",
                JoinedAt = coordJoinedAt,
                Role = "host",
                User = new UserResponseInternalDTO
                {
                    Id = "user-c-then-s",
                    Name = "Grace",
                    Image = "https://example.com/grace.png",
                },
            });

            // Partial SFU update arrives without joined_at, name, or image.
            _cache.TryCreateOrUpdate(new SfuParticipant
            {
                SessionId = "session-c-then-s",
                UserId = "user-c-then-s",
                JoinedAt = null,
                Name = string.Empty,
                Image = string.Empty,
                PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video },
            });

            Assert.That(participant.User, Is.Not.Null,
                "SFU update after Coordinator must preserve User.");
            Assert.That(participant.UserId, Is.EqualTo("user-c-then-s"),
                "SFU update after Coordinator must preserve UserId.");
            Assert.That(participant.Name, Is.EqualTo("Grace"),
                "Partial SFU update after Coordinator must preserve Name hydrated from User.Name.");
            Assert.That(participant.Image, Is.EqualTo("https://example.com/grace.png"),
                "Partial SFU update after Coordinator must preserve Image hydrated from User.Image.");
            Assert.That(participant.JoinedAt, Is.EqualTo(coordJoinedAt),
                "Partial SFU update omitting joined_at must preserve Coordinator JoinedAt.");
            Assert.That(participant.IsVideoEnabled, Is.True,
                "SFU update after Coordinator must apply published tracks.");
        }

        [Test]
        public void When_sfu_arrives_then_coordinator_expect_same_converged_state_as_coordinator_then_sfu()
        {
            var joinedAt = new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);

            // Order 1: Coordinator then SFU
            var coordThenSfu = _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-order-1",
                JoinedAt = joinedAt,
                Role = "user",
                User = new UserResponseInternalDTO
                {
                    Id = "user-order-1",
                    Name = "Heidi",
                    Image = "https://example.com/heidi.png",
                },
            });
            _cache.TryCreateOrUpdate(new SfuParticipant
            {
                SessionId = "session-order-1",
                UserId = "user-order-1",
                Name = "Heidi",
                Image = "https://example.com/heidi.png",
                JoinedAt = Timestamp.FromDateTimeOffset(joinedAt),
                PublishedTracks = { SfuTrackType.Audio },
            });

            // Order 2: SFU then Coordinator (user is not yet in cache when SFU arrives)
            var sfuThenCoord = _cache.TryCreateOrUpdate(new SfuParticipant
            {
                SessionId = "session-order-2",
                UserId = "user-order-2",
                Name = "Heidi",
                Image = "https://example.com/heidi.png",
                JoinedAt = Timestamp.FromDateTimeOffset(joinedAt),
                PublishedTracks = { SfuTrackType.Audio },
            });
            Assert.That(sfuThenCoord.User, Is.Null,
                "Precondition: SFU-only participant has null User before Coordinator arrives.");

            _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-order-2",
                JoinedAt = joinedAt,
                Role = "user",
                User = new UserResponseInternalDTO
                {
                    Id = "user-order-2",
                    Name = "Heidi",
                    Image = "https://example.com/heidi.png",
                },
            });

            Assert.That(sfuThenCoord.User, Is.Not.Null,
                "Coordinator update after SFU must hydrate User.");
            Assert.That(sfuThenCoord.Name, Is.EqualTo(coordThenSfu.Name),
                "SFU-then-Coordinator and Coordinator-then-SFU must converge on Name.");
            Assert.That(sfuThenCoord.Image, Is.EqualTo(coordThenSfu.Image),
                "SFU-then-Coordinator and Coordinator-then-SFU must converge on Image.");
            Assert.That(sfuThenCoord.JoinedAt, Is.EqualTo(coordThenSfu.JoinedAt),
                "SFU-then-Coordinator and Coordinator-then-SFU must converge on JoinedAt.");
            Assert.That(sfuThenCoord.User.Name, Is.EqualTo(coordThenSfu.User.Name),
                "SFU-then-Coordinator and Coordinator-then-SFU must converge on User.Name.");
            Assert.That(sfuThenCoord.User.Image, Is.EqualTo(coordThenSfu.User.Image),
                "SFU-then-Coordinator and Coordinator-then-SFU must converge on User.Image.");
            Assert.That(sfuThenCoord.IsAudioEnabled, Is.EqualTo(coordThenSfu.IsAudioEnabled),
                "SFU-then-Coordinator and Coordinator-then-SFU must converge on published audio state.");
        }

        [Test]
        public void When_sfu_arrives_without_joined_at_then_coordinator_provides_it_expect_joined_at_populated()
        {
            var joinedAt = new DateTimeOffset(2026, 12, 29, 16, 0, 0, TimeSpan.Zero);

            var participant = _cache.TryCreateOrUpdate(new SfuParticipant
            {
                SessionId = "session-late-ts",
                UserId = "user-late-ts",
                Name = "Ivan",
                JoinedAt = null,
            });
            Assert.That(participant.JoinedAt, Is.Null,
                "Precondition: JoinedAt is null after SFU update without joined_at.");

            _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-late-ts",
                JoinedAt = joinedAt,
                User = new UserResponseInternalDTO
                {
                    Id = "user-late-ts",
                    Name = "Ivan",
                },
            });

            Assert.That(participant.JoinedAt, Is.EqualTo(joinedAt),
                "Coordinator update arriving after SFU must fill in missing JoinedAt.");
            Assert.That(participant.User, Is.Not.Null,
                "Coordinator update arriving after SFU must populate User.");
        }

        [Test]
        public void When_comparer_sorts_mixed_null_and_non_null_joined_at_expect_earlier_first_and_nulls_last()
        {
            var t1 = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
            var t2 = new DateTimeOffset(2026, 12, 29, 10, 5, 0, TimeSpan.Zero);
            var t3 = new DateTimeOffset(2026, 12, 29, 10, 10, 0, TimeSpan.Zero);

            var pNullPinned = CreateSfuParticipant("s-null-pinned", "u-1", null);
            pNullPinned.SetIsPinned(true);

            var pNullVideo = CreateSfuParticipant("s-null-video", "u-2", null, SfuTrackType.Video);
            var pT2 = CreateSfuParticipant("s-t2", "u-3", t2);
            var pNullA = CreateSfuParticipant("s-null-a", "u-4", null);
            var pT1 = CreateSfuParticipant("s-t1", "u-5", t1);
            var pNullB = CreateSfuParticipant("s-null-b", "u-6", null);
            var pT3 = CreateSfuParticipant("s-t3", "u-7", t3);

            var participants = new List<IStreamVideoCallParticipant>
            {
                pNullA, pT3, pNullB, pT1, pNullVideo, pT2, pNullPinned
            };

            var comparer = new CallParticipantComparer();
            participants.Sort(comparer);

            Assert.That(participants[0], Is.SameAs(pNullPinned),
                "Pinned participant must sort first even when JoinedAt is null.");
            Assert.That(participants[1], Is.SameAs(pNullVideo),
                "Video-publishing participant must sort ahead of non-video participants even when JoinedAt is null.");
            Assert.That(participants[2], Is.SameAs(pT1),
                "Earliest non-null JoinedAt must sort first among equal-priority participants.");
            Assert.That(participants[3], Is.SameAs(pT2),
                "Second earliest non-null JoinedAt must sort second.");
            Assert.That(participants[4], Is.SameAs(pT3),
                "Latest non-null JoinedAt must sort after earlier timestamps and before null JoinedAt.");
            Assert.That(participants[5].JoinedAt, Is.Null,
                "Participants with null JoinedAt must sort after participants with non-null JoinedAt.");
            Assert.That(participants[6].JoinedAt, Is.Null,
                "Participants with null JoinedAt must sort after participants with non-null JoinedAt.");
            Assert.That(comparer.Compare(pNullA, pNullB), Is.EqualTo(0),
                "Two equal-priority participants with null JoinedAt must compare as equal.");
        }

        [Test]
        public void When_comparer_evaluates_all_pairs_and_sorts_large_mixed_list_expect_strict_weak_ordering()
        {
            var t1 = new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
            var t1SameInstantOtherOffset = new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.FromHours(2));
            var t2 = new DateTimeOffset(2026, 12, 29, 9, 30, 0, TimeSpan.Zero);
            var t3 = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

            var pinnedNull = CreateSfuParticipant("ord-pinned-null", "u-p1", null);
            pinnedNull.SetIsPinned(true);

            var pinnedT1 = CreateSfuParticipant("ord-pinned-t1", "u-p2", t1);
            pinnedT1.SetIsPinned(true);

            var items = new List<IStreamVideoCallParticipant>
            {
                null,
                pinnedT1,
                pinnedNull,
                CreateSfuParticipant("ord-video-t1", "u-v1", t1, SfuTrackType.Video),
                CreateSfuParticipant("ord-video-null", "u-v2", null, SfuTrackType.Video),
                CreateSfuParticipant("ord-audio-t1", "u-a1", t1, SfuTrackType.Audio),
                CreateSfuParticipant("ord-audio-null", "u-a2", null, SfuTrackType.Audio),
                CreateSfuParticipant("ord-t1", "u-1", t1),
                CreateSfuParticipant("ord-t1-offset", "u-2", t1SameInstantOtherOffset),
                CreateSfuParticipant("ord-t2", "u-3", t2),
                CreateSfuParticipant("ord-t3", "u-4", t3),
                CreateSfuParticipant("ord-null-1", "u-5", null),
                CreateSfuParticipant("ord-null-2", "u-6", null),
            };

            var comparer = new CallParticipantComparer();

            for (var i = 0; i < items.Count; i++)
            {
                Assert.That(comparer.Compare(items[i], items[i]), Is.EqualTo(0),
                    $"Reflexivity failed at index {i}.");

                for (var j = 0; j < items.Count; j++)
                {
                    var ab = comparer.Compare(items[i], items[j]);
                    var ba = comparer.Compare(items[j], items[i]);
                    Assert.That(Math.Sign(ab), Is.EqualTo(-Math.Sign(ba)),
                        $"Antisymmetry failed for pair ({i}, {j}): Compare(a,b)={ab}, Compare(b,a)={ba}.");

                    for (var k = 0; k < items.Count; k++)
                    {
                        var bc = comparer.Compare(items[j], items[k]);
                        var ac = comparer.Compare(items[i], items[k]);

                        if (ab <= 0 && bc <= 0)
                        {
                            Assert.That(ac, Is.LessThanOrEqualTo(0),
                                $"Transitivity failed for ({i}, {j}, {k}): ab={ab}, bc={bc}, ac={ac}.");
                        }

                        if (ab < 0 && bc <= 0)
                        {
                            Assert.That(ac, Is.LessThan(0),
                                $"Strict transitivity failed for ({i}, {j}, {k}): ab={ab}, bc={bc}, ac={ac}.");
                        }
                    }
                }
            }

            // Build a 32-element mixed list to exercise List<T>.Sort introsort/quicksort partition paths.
            var largeList = new List<IStreamVideoCallParticipant>(32);
            for (var i = 0; i < 32; i++)
            {
                DateTimeOffset? joinedAt = i % 3 == 0
                    ? (DateTimeOffset?)null
                    : t1.AddSeconds((32 - i) % 7);
                largeList.Add(CreateSfuParticipant($"large-{i}", $"u-large-{i}", joinedAt));
            }

            Assert.DoesNotThrow(() => largeList.Sort(comparer),
                "List<T>.Sort must never throw on mixed null and non-null JoinedAt participants.");

            var sawNull = false;
            DateTimeOffset? previousTimestamp = null;
            for (var i = 0; i < largeList.Count; i++)
            {
                var current = largeList[i].JoinedAt;
                if (!current.HasValue)
                {
                    sawNull = true;
                }
                else
                {
                    Assert.That(sawNull, Is.False,
                        $"Non-null JoinedAt at index {i} must not appear after a null JoinedAt.");
                    if (previousTimestamp.HasValue)
                    {
                        Assert.That(current.Value, Is.GreaterThanOrEqualTo(previousTimestamp.Value),
                            $"Non-null JoinedAt values must be sorted ascending at index {i}.");
                    }

                    previousTimestamp = current;
                }
            }
        }

        [Test]
        public void When_coordinator_payload_omits_user_or_has_empty_user_id_expect_no_exception_and_existing_user_preserved()
        {
            var omittedUserJoinedAt = new DateTimeOffset(2026, 12, 29, 16, 0, 0, TimeSpan.Zero);

            // Default-initialized UserResponseInternalDTO has Id == null (mirrors JSON omitting "user").
            StreamVideoCallParticipant freshParticipant = null;
            Assert.DoesNotThrow(() =>
            {
                freshParticipant = _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "session-omitted-user",
                    JoinedAt = omittedUserJoinedAt,
                    Role = "user",
                });
            }, "Coordinator payload with default-initialized User (null Id) must not throw.");

            Assert.That(freshParticipant, Is.Not.Null, "Participant should still be created when User.Id is missing.");
            Assert.That(freshParticipant.User, Is.Null, "User must remain null when coordinator payload omits User.Id.");
            Assert.That(freshParticipant.JoinedAt, Is.EqualTo(omittedUserJoinedAt),
                "JoinedAt must still be applied when User.Id is missing.");

            // Hydrate a participant with a valid user, then apply a partial coordinator payload with empty User.Id.
            var hydrated = _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-preserve-user",
                Role = "user",
                User = new UserResponseInternalDTO
                {
                    Id = "user-preserve",
                    Name = "Ivan",
                    Image = "https://example.com/ivan.png",
                },
            });
            var originalUser = hydrated.User;
            Assert.That(originalUser, Is.Not.Null, "Precondition: participant must have a hydrated User.");

            var laterJoinedAt = new DateTimeOffset(2026, 12, 29, 16, 5, 0, TimeSpan.Zero);
            Assert.DoesNotThrow(() =>
            {
                _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "session-preserve-user",
                    JoinedAt = laterJoinedAt,
                    Role = "host",
                    User = new UserResponseInternalDTO { Id = string.Empty },
                });
            }, "Coordinator payload with empty User.Id must not throw.");

            Assert.That(hydrated.User, Is.SameAs(originalUser),
                "Partial coordinator payload with empty User.Id must preserve existing User.");
            Assert.That(hydrated.UserId, Is.EqualTo("user-preserve"),
                "Partial coordinator payload with empty User.Id must preserve UserId.");
            Assert.That(hydrated.Name, Is.EqualTo("Ivan"),
                "Partial coordinator payload with empty User.Id must preserve Name.");
            Assert.That(hydrated.Image, Is.EqualTo("https://example.com/ivan.png"),
                "Partial coordinator payload with empty User.Id must preserve Image.");
            Assert.That(hydrated.JoinedAt, Is.EqualTo(laterJoinedAt),
                "Partial coordinator payload with empty User.Id must still apply non-default JoinedAt.");
        }

        [Test]
        public void When_partial_coordinator_payload_omits_role_expect_existing_role_preserved()
        {
            var participant = _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-preserve-role",
                Role = "host",
                User = new UserResponseInternalDTO
                {
                    Id = "user-preserve-role",
                    Name = "Judy",
                },
            });
            Assert.That(participant.Role, Is.EqualTo("host"),
                "Precondition: coordinator payload must populate Role.");

            _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-preserve-role",
                Role = null,
            });
            Assert.That(participant.Role, Is.EqualTo("host"),
                "Partial coordinator payload with null Role must not overwrite an existing Role.");

            _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-preserve-role",
                Role = string.Empty,
            });
            Assert.That(participant.Role, Is.EqualTo("host"),
                "Partial coordinator payload with empty Role must not overwrite an existing Role.");

            _cache.TryCreateOrUpdate(new CallParticipantResponseInternalDTO
            {
                UserSessionId = "session-preserve-role",
                Role = "user",
            });
            Assert.That(participant.Role, Is.EqualTo("user"),
                "Coordinator payload with non-empty Role must still update Role.");
        }

        [Test]
        public void When_sfu_participant_updated_populates_joined_at_expect_sorted_participants_refreshed()
        {
            var earlier = new DateTimeOffset(2026, 12, 29, 17, 0, 0, TimeSpan.Zero);
            var later = earlier.AddMinutes(1);

            var call = CreateJoinedCall(
                new SfuParticipant { SessionId = "s-null-first", UserId = "u-1", Name = "First", JoinedAt = null },
                new SfuParticipant
                {
                    SessionId = "s-known-later",
                    UserId = "u-2",
                    Name = "Second",
                    JoinedAt = Timestamp.FromDateTimeOffset(later),
                });

            var initialSorted = call.SortedParticipants.ToList();
            Assert.That(initialSorted[0].SessionId, Is.EqualTo("s-known-later"),
                "Precondition: non-null JoinedAt sorts ahead of null JoinedAt.");
            Assert.That(initialSorted[1].SessionId, Is.EqualTo("s-null-first"),
                "Precondition: null JoinedAt sorts after non-null JoinedAt.");

            var sortedUpdatedCount = 0;
            call.SortedParticipantsUpdated += () => sortedUpdatedCount++;

            InvokeSfuParticipantUpdated(new ParticipantUpdated
            {
                Participant = new SfuParticipant
                {
                    SessionId = "s-null-first",
                    UserId = "u-1",
                    Name = "First",
                    JoinedAt = Timestamp.FromDateTimeOffset(earlier),
                },
            });

            Assert.That(sortedUpdatedCount, Is.EqualTo(1),
                "SFU ParticipantUpdated that populates JoinedAt must refresh SortedParticipants.");
            var updatedSorted = call.SortedParticipants.ToList();
            Assert.That(updatedSorted[0].SessionId, Is.EqualTo("s-null-first"),
                "Participant whose JoinedAt arrived later with an earlier timestamp must move ahead.");
            Assert.That(updatedSorted[1].SessionId, Is.EqualTo("s-known-later"),
                "Later-joining participant must move after the earlier-joining participant.");
        }

        [Test]
        public void When_coordinator_participant_joined_populates_joined_at_on_existing_participant_expect_sorted_participants_refreshed()
        {
            var earlier = new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero);
            var later = earlier.AddMinutes(1);

            var call = CreateJoinedCall(
                new SfuParticipant { SessionId = "s-coord-null", UserId = "u-c1", Name = "First", JoinedAt = null },
                new SfuParticipant
                {
                    SessionId = "s-coord-later",
                    UserId = "u-c2",
                    Name = "Second",
                    JoinedAt = Timestamp.FromDateTimeOffset(later),
                });

            var initialSorted = call.SortedParticipants.ToList();
            Assert.That(initialSorted[0].SessionId, Is.EqualTo("s-coord-later"),
                "Precondition: non-null JoinedAt sorts ahead of null JoinedAt.");

            var joinedCount = 0;
            var sortedUpdatedCount = 0;
            call.ParticipantJoined += _ => joinedCount++;
            call.SortedParticipantsUpdated += () => sortedUpdatedCount++;

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-coord-null",
                    JoinedAt = earlier,
                    Role = "user",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-c1",
                        Name = "First",
                    },
                },
            }, _cache);

            Assert.That(joinedCount, Is.EqualTo(0),
                "Updating an existing participant via Coordinator must not re-fire ParticipantJoined.");
            Assert.That(sortedUpdatedCount, Is.EqualTo(1),
                "Coordinator update populating JoinedAt on an existing participant must refresh SortedParticipants.");
            var updatedSorted = call.SortedParticipants.ToList();
            Assert.That(updatedSorted[0].SessionId, Is.EqualTo("s-coord-null"),
                "Participant hydrated with an earlier JoinedAt via Coordinator must move ahead.");
            Assert.That(updatedSorted[1].SessionId, Is.EqualTo("s-coord-later"),
                "Later-joining participant must move after the earlier-joining participant.");
        }

        [Test]
        public void When_sfu_participant_joined_populates_joined_at_on_existing_participant_expect_sorted_participants_refreshed()
        {
            var earlier = new DateTimeOffset(2026, 12, 29, 19, 0, 0, TimeSpan.Zero);
            var later = earlier.AddMinutes(1);

            var call = CreateJoinedCall(
                new SfuParticipant { SessionId = "s-sfu-null", UserId = "u-s1", Name = "First", JoinedAt = null },
                new SfuParticipant
                {
                    SessionId = "s-sfu-later",
                    UserId = "u-s2",
                    Name = "Second",
                    JoinedAt = Timestamp.FromDateTimeOffset(later),
                });

            var initialSorted = call.SortedParticipants.ToList();
            Assert.That(initialSorted[0].SessionId, Is.EqualTo("s-sfu-later"),
                "Precondition: non-null JoinedAt sorts ahead of null JoinedAt.");

            var joinedCount = 0;
            var sortedUpdatedCount = 0;
            call.ParticipantJoined += _ => joinedCount++;
            call.SortedParticipantsUpdated += () => sortedUpdatedCount++;

            call.UpdateFromSfu(new ParticipantJoined
            {
                CallCid = call.Cid,
                Participant = new SfuParticipant
                {
                    SessionId = "s-sfu-null",
                    UserId = "u-s1",
                    Name = "First",
                    JoinedAt = Timestamp.FromDateTimeOffset(earlier),
                },
            }, _cache);

            Assert.That(joinedCount, Is.EqualTo(0),
                "Updating an existing participant via SFU ParticipantJoined must not re-fire ParticipantJoined.");
            Assert.That(sortedUpdatedCount, Is.EqualTo(1),
                "SFU ParticipantJoined populating JoinedAt on an existing participant must refresh SortedParticipants.");
            var updatedSorted = call.SortedParticipants.ToList();
            Assert.That(updatedSorted[0].SessionId, Is.EqualTo("s-sfu-null"),
                "Participant hydrated with an earlier JoinedAt via SFU ParticipantJoined must move ahead.");
            Assert.That(updatedSorted[1].SessionId, Is.EqualTo("s-sfu-later"),
                "Later-joining participant must move after the earlier-joining participant.");
        }

        [Test]
        public void When_coordinator_participant_joined_omits_role_expect_no_exception_and_events_and_sort_refreshed()
        {
            var earlier = new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero);
            var later = earlier.AddMinutes(1);

            var call = CreateJoinedCall(
                new SfuParticipant { SessionId = "s-existing-null-role", UserId = "u-e1", Name = "First", JoinedAt = null },
                new SfuParticipant
                {
                    SessionId = "s-existing-later",
                    UserId = "u-e2",
                    Name = "Second",
                    JoinedAt = Timestamp.FromDateTimeOffset(later),
                });

            var joinedSessions = new List<string>();
            var sortedUpdatedCount = 0;
            call.ParticipantJoined += p => joinedSessions.Add(p.SessionId);
            call.SortedParticipantsUpdated += () => sortedUpdatedCount++;

            Assert.DoesNotThrow(() =>
            {
                call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
                {
                    CallCid = call.Cid,
                    Participant = new CallParticipantResponseInternalDTO
                    {
                        UserSessionId = "s-existing-null-role",
                        JoinedAt = earlier,
                        Role = null,
                        User = new UserResponseInternalDTO
                        {
                            Id = "u-e1",
                            Name = "First",
                        },
                    },
                }, _cache);
            }, "Coordinator participant joined with null Role on existing participant must not throw.");

            Assert.That(joinedSessions, Is.Empty,
                "Updating an existing participant via Coordinator with omitted Role must not re-fire ParticipantJoined.");
            Assert.That(sortedUpdatedCount, Is.EqualTo(1),
                "Coordinator participant joined with omitted Role must still refresh SortedParticipants when JoinedAt changes.");
            var sortedAfterHydration = call.SortedParticipants.ToList();
            Assert.That(sortedAfterHydration[0].SessionId, Is.EqualTo("s-existing-null-role"),
                "Participant hydrated via Coordinator with omitted Role must move ahead based on earlier JoinedAt.");
            Assert.That(call.Session.ParticipantsCountByRole, Is.Empty,
                "Omitting Role when participant has no preserved Role must not insert a null or empty key into ParticipantsCountByRole.");

            Assert.DoesNotThrow(() =>
            {
                call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
                {
                    CallCid = call.Cid,
                    Participant = new CallParticipantResponseInternalDTO
                    {
                        UserSessionId = "s-new-null-role",
                        JoinedAt = later.AddMinutes(1),
                        Role = null,
                        User = new UserResponseInternalDTO
                        {
                            Id = "u-n1",
                            Name = "Third",
                        },
                    },
                }, _cache);

                call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
                {
                    CallCid = call.Cid,
                    Participant = new CallParticipantResponseInternalDTO
                    {
                        UserSessionId = "s-new-empty-role",
                        JoinedAt = later.AddMinutes(2),
                        Role = string.Empty,
                        User = new UserResponseInternalDTO
                        {
                            Id = "u-n2",
                            Name = "Fourth",
                        },
                    },
                }, _cache);
            }, "Coordinator participant joined for new participants with null or empty Role must not throw.");

            Assert.That(joinedSessions, Is.EqualTo(new[] { "s-new-null-role", "s-new-empty-role" }),
                "ParticipantJoined must still fire when Coordinator payload omits Role.");
            Assert.That(call.Session.ParticipantsCountByRole, Is.Empty,
                "Null or empty Role must not populate bogus keys in ParticipantsCountByRole.");
            Assert.That(call.Session.ParticipantCount.Total, Is.EqualTo(4u),
                "ParticipantCount.Total must still reflect all participants even when Role is omitted.");
        }

        [Test]
        public void When_coordinator_participant_left_omits_role_expect_preserved_role_count_decremented_and_participant_removed()
        {
            var call = CreateJoinedCall();
            var leftSessions = new List<(string sessionId, string userId)>();
            call.ParticipantLeft += (sessionId, userId) => leftSessions.Add((sessionId, userId));

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-left-host",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-left-host",
                        Name = "Host",
                    },
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-left-norole",
                    Role = null,
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-left-norole",
                        Name = "NoRole",
                    },
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole.TryGetValue("host", out var hostCountBefore) && hostCountBefore == 1,
                Is.True, "Precondition: host role count must be 1 after host joins.");

            Assert.DoesNotThrow(() =>
            {
                call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
                {
                    CallCid = call.Cid,
                    Participant = new CallParticipantResponseInternalDTO
                    {
                        UserSessionId = "s-left-host",
                        Role = null,
                    },
                }, _cache);

                call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
                {
                    CallCid = call.Cid,
                    Participant = new CallParticipantResponseInternalDTO
                    {
                        UserSessionId = "s-left-norole",
                        Role = null,
                    },
                }, _cache);
            }, "Coordinator participant left with omitted Role must not throw.");

            Assert.That(call.Session.ParticipantsCountByRole.ContainsKey("host"), Is.False,
                "Coordinator participant left omitting Role must fall back to preserved participant.Role and decrement role counts.");
            Assert.That(call.Participants, Is.Empty,
                "Both participants must be removed from Call.Participants.");
            Assert.That(call.Session.ParticipantCount.Total, Is.EqualTo(0u),
                "ParticipantCount.Total must drop to 0 after both participants leave.");
            Assert.That(leftSessions, Is.EqualTo(new[] { ("s-left-host", "u-left-host"), ("s-left-norole", "u-left-norole") }),
                "ParticipantLeft must still fire for both participants when Role is omitted.");
        }

        [Test]
        public void When_coordinator_participant_joined_repeats_with_omitted_role_expect_role_count_not_double_counted()
        {
            var call = CreateJoinedCall();
            var joinedCount = 0;
            call.ParticipantJoined += _ => joinedCount++;

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-repeat-host",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-repeat-host",
                        Name = "Host",
                    },
                },
            }, _cache);

            // Repeated Coordinator Joined with omitted, empty, and identical Role must not double-count.
            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-repeat-host",
                    Role = null,
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-repeat-host",
                    Role = string.Empty,
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-repeat-host",
                    Role = "host",
                },
            }, _cache);

            Assert.That(joinedCount, Is.EqualTo(1),
                "Repeated Coordinator ParticipantJoined for the same session must not re-fire ParticipantJoined.");
            Assert.That(call.Session.ParticipantsCountByRole.TryGetValue("host", out var hostCountAfterRepeats),
                Is.True, "Host role must remain tracked after repeated joins.");
            Assert.That(hostCountAfterRepeats, Is.EqualTo(1),
                "Repeated Coordinator ParticipantJoined with omitted or identical Role must not double-count the role.");
            Assert.That(call.Session.ParticipantCount.Total, Is.EqualTo(1u),
                "ParticipantCount.Total must not be inflated by repeated Coordinator ParticipantJoined events.");

            // Server count snapshot must preserve tracking for active participants so a subsequent duplicate still does not double-count.
            call.UpdateFromCoordinator(new CallSessionParticipantCountsUpdatedEventInternalDTO
            {
                CallCid = call.Cid,
                AnonymousParticipantCount = 0,
                ParticipantsCountByRole = new Dictionary<string, int>
                {
                    ["host"] = 1,
                },
            });

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-repeat-host",
                    Role = null,
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Repeated Coordinator ParticipantJoined with omitted Role after ParticipantCountsUpdated must not double-count.");
            Assert.That(call.Session.ParticipantCount.Total, Is.EqualTo(1u),
                "ParticipantCount.Total must stay 1 after repeated Coordinator ParticipantJoined following ParticipantCountsUpdated.");

            // A single Coordinator Left with omitted Role must decrement host to 0 and remove the key cleanly.
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-repeat-host",
                    Role = null,
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole.ContainsKey("host"), Is.False,
                "Single Coordinator ParticipantLeft must remove the host role key without leaving a phantom count.");
            Assert.That(call.Participants, Is.Empty,
                "Participant must be removed from Call.Participants on Coordinator ParticipantLeft.");
            Assert.That(call.Session.ParticipantCount.Total, Is.EqualTo(0u),
                "ParticipantCount.Total must drop to 0 after the sole participant leaves.");
        }

        [Test]
        public void When_coordinator_participant_without_counted_role_or_duplicate_leave_arrives_expect_other_role_counts_preserved()
        {
            var call = CreateJoinedCall();

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-host-1",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-host-1",
                        Name = "Host 1",
                    },
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-host-2",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-host-2",
                        Name = "Host 2",
                    },
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-uncounted",
                    Role = null,
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-uncounted",
                        Name = "Uncounted",
                    },
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(2),
                "Precondition: two hosts must be counted.");

            // Counts snapshot must preserve uncounted tracking for s-uncounted.
            call.UpdateFromCoordinator(new CallSessionParticipantCountsUpdatedEventInternalDTO
            {
                CallCid = call.Cid,
                AnonymousParticipantCount = 0,
                ParticipantsCountByRole = new Dictionary<string, int>
                {
                    ["host"] = 2,
                },
            });

            // Participant joined via Coordinator with omitted role (tracked as uncounted) leaving with Role="host"
            // after a counts snapshot must NOT decrement the active hosts' count.
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-uncounted",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(2),
                "Participant joined via Coordinator without a role must not decrement another participant's role count on leave.");

            // SFU-only participant with no prior Coordinator Joined must NOT steal a live tracked host's count on leave.
            call.UpdateFromSfu(new ParticipantJoined
            {
                Participant = new SfuParticipant
                {
                    SessionId = "s-sfu-only",
                    UserId = "u-sfu-only",
                    Name = "SfuOnly",
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-only",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(2),
                "Untracked SFU-only participant leaving with Role=host must not decrement live tracked hosts.");

            // Duplicate Coordinator Left for s-host-2 (both immediately and after a counts snapshot) must only decrement host once.
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-host-2",
                    Role = "host",
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-host-2",
                    Role = "host",
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantCountsUpdatedEventInternalDTO
            {
                CallCid = call.Cid,
                AnonymousParticipantCount = 0,
                ParticipantsCountByRole = new Dictionary<string, int>
                {
                    ["host"] = 1,
                },
            });

            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-host-2",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Duplicate Coordinator ParticipantLeft (including after a counts snapshot) must not decrement the remaining host's role count.");
            Assert.That(call.Session.ParticipantCount.Total, Is.EqualTo(1u),
                "ParticipantCount.Total must still reflect the remaining host.");
        }

        [Test]
        public void When_coordinator_participant_joined_follows_sfu_join_and_changes_role_expect_role_counts_stay_accurate()
        {
            var call = CreateJoinedCall(
                new SfuParticipant
                {
                    SessionId = "s-sfu-first",
                    UserId = "u-sfu-first",
                    Name = "SfuFirst",
                });

            Assert.That(call.Session.ParticipantsCountByRole, Is.Empty,
                "Precondition: SFU snapshot alone does not populate ParticipantsCountByRole.");

            // Coordinator join arrives after SFU already added the participant to the roster.
            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-first",
                    Role = "user",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-sfu-first",
                        Name = "SfuFirst",
                    },
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole.TryGetValue("user", out var userCount) && userCount == 1,
                Is.True, "Coordinator join arriving after SFU join must still count the participant's role once.");

            // Repeated Coordinator join with omitted role must not double-count.
            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-first",
                    Role = null,
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["user"], Is.EqualTo(1),
                "Repeated Coordinator join with omitted role must not double-count after SFU-first join.");

            // Coordinator join updating the participant's role must move the count from user to host.
            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-first",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole.ContainsKey("user"), Is.False,
                "Previous role count must be decremented when a participant's role changes.");
            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "New role count must be incremented when a participant's role changes.");

            // Leave with stale role must still decrement the counted role ("host").
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-first",
                    Role = "user",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole, Is.Empty,
                "Coordinator ParticipantLeft must decrement the role that was counted even if the leave payload carries a stale role.");
            Assert.That(call.Session.ParticipantCount.Total, Is.EqualTo(0u),
                "ParticipantCount.Total must drop to 0 after the participant leaves.");
        }

        [Test]
        public void When_sfu_snapshot_omits_coordinator_participant_and_counts_update_arrives_expect_role_tracking_preserved()
        {
            var call = CreateJoinedCall();

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-truncated-host",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-truncated-host",
                        Name = "TruncatedHost",
                    },
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Precondition: Coordinator join must count the host role once.");

            // SFU snapshot omits s-truncated-host (e.g., large-call truncated roster).
            call.UpdateFromSfu(new JoinResponse
            {
                CallState = new SfuCallState
                {
                    ParticipantCount = new SfuParticipantCount(),
                },
            });

            Assert.That(call.Participants, Is.Empty,
                "Precondition: SFU snapshot omitting the participant removes it from the local roster.");

            // Counts snapshot still reports host=1; tracking for s-truncated-host must NOT be pruned.
            call.UpdateFromCoordinator(new CallSessionParticipantCountsUpdatedEventInternalDTO
            {
                CallCid = call.Cid,
                AnonymousParticipantCount = 0,
                ParticipantsCountByRole = new Dictionary<string, int>
                {
                    ["host"] = 1,
                },
            });

            // Repeated Coordinator ParticipantJoined with same or omitted Role must not double-count.
            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-truncated-host",
                    Role = "host",
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-truncated-host",
                    Role = null,
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Repeated Coordinator ParticipantJoined after SFU truncation and counts snapshot must not double-count.");

            // Role change must decrement the previously tracked role ("host") and increment the new role ("user").
            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-truncated-host",
                    Role = "user",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole.ContainsKey("host"), Is.False,
                "Role change after SFU truncation and counts snapshot must still decrement the previous role.");
            Assert.That(call.Session.ParticipantsCountByRole["user"], Is.EqualTo(1),
                "Role change after SFU truncation and counts snapshot must increment the new role.");

            // Leave with omitted role must decrement the updated tracked role cleanly.
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-truncated-host",
                    Role = null,
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole, Is.Empty,
                "Coordinator ParticipantLeft must remove the updated role count cleanly.");
        }

        [Test]
        public void When_preexisting_snapshot_participant_leaves_without_prior_joined_expect_role_count_decremented_once()
        {
            var call = CreateJoinedCall();

            // Simulate two hosts already present before this client observed any Coordinator ParticipantJoined events.
            call.UpdateFromCoordinator(new CallSessionParticipantCountsUpdatedEventInternalDTO
            {
                CallCid = call.Cid,
                AnonymousParticipantCount = 0,
                ParticipantsCountByRole = new Dictionary<string, int>
                {
                    ["host"] = 2,
                },
            });

            // First Coordinator ParticipantLeft for an untracked pre-existing host uses the payload role fallback.
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-preexisting-host",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Coordinator ParticipantLeft for a pre-existing participant from a counts snapshot must decrement its role count.");

            // Immediate duplicate Coordinator ParticipantLeft must not decrement the remaining host.
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-preexisting-host",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Duplicate Coordinator ParticipantLeft for a pre-existing participant must not decrement another host's role count.");

            // A subsequent counts snapshot must preserve the left tombstone so another duplicate Left still does not decrement.
            call.UpdateFromCoordinator(new CallSessionParticipantCountsUpdatedEventInternalDTO
            {
                CallCid = call.Cid,
                AnonymousParticipantCount = 0,
                ParticipantsCountByRole = new Dictionary<string, int>
                {
                    ["host"] = 1,
                },
            });

            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-preexisting-host",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Duplicate Coordinator ParticipantLeft after a counts snapshot must not decrement the remaining host.");
        }

        [Test]
        public void When_sfu_participant_left_and_counts_snapshot_precede_coordinator_left_expect_remaining_role_count_preserved()
        {
            var call = CreateJoinedCall();

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-left-host-1",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-sfu-left-host-1",
                        Name = "Host 1",
                    },
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-left-host-2",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-sfu-left-host-2",
                        Name = "Host 2",
                    },
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-left-host-3",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-sfu-left-host-3",
                        Name = "Host 3",
                    },
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(3),
                "Precondition: three hosts must be counted.");

            // Host 1 leaves via SFU, then a Coordinator counts snapshot already reflects host=2.
            call.UpdateFromSfu(new ParticipantLeft
            {
                Participant = new SfuParticipant
                {
                    SessionId = "s-sfu-left-host-1",
                    UserId = "u-sfu-left-host-1",
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantCountsUpdatedEventInternalDTO
            {
                CallCid = call.Cid,
                AnonymousParticipantCount = 0,
                ParticipantsCountByRole = new Dictionary<string, int>
                {
                    ["host"] = 2,
                },
            });

            // Delayed Coordinator ParticipantLeft with omitted Role must NOT decrement remaining hosts.
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-left-host-1",
                    Role = null,
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(2),
                "Coordinator ParticipantLeft with omitted Role after SFU ParticipantLeft and counts snapshot must not decrement remaining hosts.");

            // Host 2: counts snapshot arrives BEFORE SFU ParticipantLeft, then Coordinator Left carries Role="host".
            call.UpdateFromCoordinator(new CallSessionParticipantCountsUpdatedEventInternalDTO
            {
                CallCid = call.Cid,
                AnonymousParticipantCount = 0,
                ParticipantsCountByRole = new Dictionary<string, int>
                {
                    ["host"] = 1,
                },
            });

            call.UpdateFromSfu(new ParticipantLeft
            {
                Participant = new SfuParticipant
                {
                    SessionId = "s-sfu-left-host-2",
                    UserId = "u-sfu-left-host-2",
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-left-host-2",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Coordinator ParticipantLeft with Role=host after counts snapshot and SFU ParticipantLeft must preserve the remaining host count.");

            // When the final live host leaves, host count drops to 0 cleanly.
            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-sfu-left-host-3",
                    Role = null,
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole, Is.Empty,
                "Final live host leaving must clear the host role count cleanly.");
        }

        [Test]
        public void When_sfu_participant_left_precedes_coordinator_left_without_snapshot_expect_role_count_decremented()
        {
            var call = CreateJoinedCall();

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-order-host-1",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-order-host-1",
                        Name = "Order Host 1",
                    },
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-order-host-2",
                    Role = "host",
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-order-host-2",
                        Name = "Order Host 2",
                    },
                },
            }, _cache);

            // SFU ParticipantLeft arrives before Coordinator ParticipantLeft with NO intermediate counts snapshot.
            call.UpdateFromSfu(new ParticipantLeft
            {
                Participant = new SfuParticipant
                {
                    SessionId = "s-order-host-1",
                    UserId = "u-order-host-1",
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-order-host-1",
                    Role = null,
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole["host"], Is.EqualTo(1),
                "Coordinator ParticipantLeft with omitted Role after SFU ParticipantLeft (without a snapshot) must still decrement the host count.");

            call.UpdateFromSfu(new ParticipantLeft
            {
                Participant = new SfuParticipant
                {
                    SessionId = "s-order-host-2",
                    UserId = "u-order-host-2",
                },
            }, _cache);

            call.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "s-order-host-2",
                    Role = "host",
                },
            }, _cache);

            Assert.That(call.Session.ParticipantsCountByRole, Is.Empty,
                "Second host leaving via SFU then Coordinator (without a snapshot) must clear the host role count cleanly.");
        }

        private StreamCall CreateJoinedCall(params SfuParticipant[] snapshots)
        {
            var call = new StreamCall("default:hydration-test",
                Substitute.For<ICacheRepository<StreamCall>>(),
                _context);
            _session.ActiveCall = call;

            var callState = new SfuCallState
            {
                ParticipantCount = new SfuParticipantCount(),
            };
            for (var i = 0; i < snapshots.Length; i++)
            {
                callState.Participants.Add(snapshots[i]);
            }

            call.UpdateFromSfu(new JoinResponse
            {
                CallState = callState,
            });

            return call;
        }

        private void InvokeSfuParticipantUpdated(ParticipantUpdated participantUpdated)
        {
            var method = typeof(RtcSession).GetMethod("OnSfuWebSocketOnParticipantUpdated",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "Expected RtcSession.OnSfuWebSocketOnParticipantUpdated.");
            method.Invoke(_session, new object[] { participantUpdated });
        }

        private StreamVideoCallParticipant CreateSfuParticipant(
            string sessionId,
            string userId,
            DateTimeOffset? joinedAt,
            params SfuTrackType[] publishedTracks)
        {
            var dto = new SfuParticipant
            {
                SessionId = sessionId,
                UserId = userId,
                Name = userId,
                JoinedAt = joinedAt.HasValue ? Timestamp.FromDateTimeOffset(joinedAt.Value) : null,
            };

            for (var i = 0; i < publishedTracks.Length; i++)
            {
                dto.PublishedTracks.Add(publishedTracks[i]);
            }

            return _cache.TryCreateOrUpdate(dto);
        }

        private static IInternalStreamVideoClient CreateLowLevelClientShim(RtcSession session)
        {
            var lowLevelClient = (StreamVideoLowLevelClient)RuntimeHelpers.GetUninitializedObject(
                typeof(StreamVideoLowLevelClient));

            var backingField = typeof(StreamVideoLowLevelClient).GetField("<RtcSession>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(backingField, Is.Not.Null, "Expected the RtcSession property backing field.");
            backingField.SetValue(lowLevelClient, session);

            foreach (var field in typeof(StreamVideoLowLevelClient).GetFields(
                         BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (field.FieldType == typeof(RtcSession))
                {
                    field.SetValue(lowLevelClient, session);
                }
            }

            var client = Substitute.For<IInternalStreamVideoClient>();
            client.InternalLowLevelClient.Returns(lowLevelClient);
            return client;
        }

        private RtcSession _session;
        private ICache _cache;
        private IStatefulModelContext _context;
        private CacheRepository<StreamVideoUser> _usersRepository;
        private CacheRepository<StreamVideoCallParticipant> _participantsRepository;
    }
}
#endif
