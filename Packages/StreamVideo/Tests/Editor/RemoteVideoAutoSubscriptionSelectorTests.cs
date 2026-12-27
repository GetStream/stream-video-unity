#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="RemoteVideoAutoSubscriptionSelector"/>.
    /// </summary>
    internal sealed class RemoteVideoAutoSubscriptionSelectorTests
    {
        [SetUp]
        public void SetUp()
        {
            _selector = new RemoteVideoAutoSubscriptionSelector(RtcSession.MaxParticipantsForVideoAutoSubscription);
        }

        [Test]
        public void When_max_auto_subscriptions_negative_expect_argument_out_of_range()
        {
            Assert.That(() => new RemoteVideoAutoSubscriptionSelector(-1),
                Throws.TypeOf<ArgumentOutOfRangeException>(),
                "Negative auto-subscription caps must be rejected.");
        }

        [Test]
        public void When_single_host_publishing_among_many_viewers_expect_host_auto_selected()
        {
            _selector.Reconcile(new[] { "host" });

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(1),
                "Only the publishing host should consume an auto slot.");
            Assert.That(_selector.ShouldSubscribe("host", isPublishingVideo: true), Is.True,
                "The publishing host must be subscribed.");
            Assert.That(_selector.ShouldSubscribe("viewer-1", isPublishingVideo: false), Is.False,
                "Non-publishing viewers must not be subscribed.");
        }

        [Test]
        public void When_six_remotes_publishing_expect_exactly_five_auto_selected()
        {
            var publishers = new[] { "p1", "p2", "p3", "p4", "p5", "p6" };
            _selector.Reconcile(publishers);

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "Auto-selection must cap at five publishing cameras.");
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.True, "p1 should hold an auto slot.");
            Assert.That(_selector.ShouldSubscribe("p2", true), Is.True, "p2 should hold an auto slot.");
            Assert.That(_selector.ShouldSubscribe("p3", true), Is.True, "p3 should hold an auto slot.");
            Assert.That(_selector.ShouldSubscribe("p4", true), Is.True, "p4 should hold an auto slot.");
            Assert.That(_selector.ShouldSubscribe("p5", true), Is.True, "p5 should hold an auto slot.");
            Assert.That(_selector.ShouldSubscribe("p6", true), Is.False, "p6 must wait while all five slots are taken.");
        }

        [Test]
        public void When_twelve_remotes_publishing_expect_exactly_five_auto_selected()
        {
            var publishers = new[]
            {
                "p1", "p2", "p3", "p4", "p5", "p6",
                "p7", "p8", "p9", "p10", "p11", "p12"
            };
            _selector.Reconcile(publishers);

            var subscribedCount = 0;
            foreach (var sessionId in publishers)
            {
                if (_selector.ShouldSubscribe(sessionId, true))
                {
                    subscribedCount++;
                }
            }

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "Auto-selected count must remain capped at five.");
            Assert.That(subscribedCount, Is.EqualTo(5),
                "Exactly five of the twelve publishing remotes should be subscribed.");
        }

        [Test]
        public void When_new_publisher_appears_earlier_in_roster_expect_existing_auto_selection_stays_sticky()
        {
            _selector.Reconcile(new[] { "p3", "p4", "p5", "p6", "p7" });
            _selector.Reconcile(new[] { "p1", "p2", "p3", "p4", "p5", "p6", "p7" });

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "Auto-selected count must remain five.");
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.False,
                "Late publisher p1 must not evict sticky selections.");
            Assert.That(_selector.ShouldSubscribe("p2", true), Is.False,
                "Late publisher p2 must not evict sticky selections.");
            Assert.That(_selector.ShouldSubscribe("p3", true), Is.True, "Sticky selection p3 must remain subscribed.");
            Assert.That(_selector.ShouldSubscribe("p7", true), Is.True, "Sticky selection p7 must remain subscribed.");
        }

        [Test]
        public void When_auto_selected_publisher_unpublishes_expect_next_waiting_publisher_promoted_and_republish_stays_waiting()
        {
            _selector.Reconcile(new[] { "p1", "p2", "p3", "p4", "p5", "p6" });

            // p2 unpublishes video
            _selector.Reconcile(new[] { "p1", "p3", "p4", "p5", "p6" });

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "Vacated slot must refill to five.");
            Assert.That(_selector.ShouldSubscribe("p2", isPublishingVideo: false), Is.False,
                "Unpublished p2 must not be subscribed.");
            Assert.That(_selector.IsAutoSelected("p2"), Is.False,
                "Unpublished p2 must release its auto slot.");
            Assert.That(_selector.ShouldSubscribe("p6", isPublishingVideo: true), Is.True,
                "Waiting publisher p6 must be promoted into the vacated auto slot.");

            // p2 republishes video while all five slots are filled
            _selector.Reconcile(new[] { "p1", "p2", "p3", "p4", "p5", "p6" });

            Assert.That(_selector.ShouldSubscribe("p6", isPublishingVideo: true), Is.True,
                "Promoted publisher p6 must remain sticky when p2 republishes.");
            Assert.That(_selector.ShouldSubscribe("p2", isPublishingVideo: true), Is.False,
                "Republishing p2 must wait while five sticky auto slots are full.");
        }

        [Test]
        public void When_auto_selected_participant_removed_expect_next_waiting_publisher_promoted()
        {
            _selector.Reconcile(new[] { "p1", "p2", "p3", "p4", "p5", "p6" });

            _selector.RemoveParticipant("p3");
            _selector.Reconcile(new[] { "p1", "p2", "p4", "p5", "p6" });

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "Leaving participant's slot must be refilled.");
            Assert.That(_selector.IsAutoSelected("p3"), Is.False,
                "Removed participant must no longer hold an auto slot.");
            Assert.That(_selector.ShouldSubscribe("p6", true), Is.True,
                "Waiting publisher p6 must be promoted after p3 leaves.");
        }

        [Test]
        public void When_explicit_false_set_on_auto_selected_participant_expect_veto_and_slot_refilled()
        {
            var publishers = new[] { "p1", "p2", "p3", "p4", "p5", "p6" };
            _selector.Reconcile(publishers);

            _selector.SetExplicit("p1", false);
            _selector.Reconcile(publishers);

            Assert.That(_selector.ShouldSubscribe("p1", true), Is.False,
                "Explicit false must veto subscription even when publishing.");
            Assert.That(_selector.IsAutoSelected("p1"), Is.False,
                "Explicit false must not hold an auto slot.");
            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "Released slot must be refilled by the next waiting publisher.");
            Assert.That(_selector.ShouldSubscribe("p6", true), Is.True,
                "Waiting publisher p6 must fill the slot released by explicit false on p1.");
        }

        [Test]
        public void When_explicit_false_set_on_waiting_participant_expect_skipped_during_refill()
        {
            _selector.SetExplicit("p6", false);
            _selector.Reconcile(new[] { "p1", "p2", "p3", "p4", "p5", "p6", "p7" });

            _selector.RemoveParticipant("p1");
            _selector.Reconcile(new[] { "p2", "p3", "p4", "p5", "p6", "p7" });

            Assert.That(_selector.ShouldSubscribe("p6", true), Is.False,
                "Explicit false on p6 must prevent p6 from being promoted.");
            Assert.That(_selector.ShouldSubscribe("p7", true), Is.True,
                "Refill must skip vetoed p6 and promote p7 instead.");
        }

        [Test]
        public void When_explicit_true_set_on_waiting_participant_expect_exceeds_five_without_consuming_auto_slot()
        {
            var publishers = new[] { "p1", "p2", "p3", "p4", "p5", "p6" };
            _selector.Reconcile(publishers);

            _selector.SetExplicit("p6", true);
            _selector.Reconcile(publishers);

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "All five auto slots must stay with p1..p5.");
            Assert.That(_selector.IsAutoSelected("p6"), Is.False,
                "Explicit true must not consume an auto slot.");
            foreach (var sessionId in publishers)
            {
                Assert.That(_selector.ShouldSubscribe(sessionId, true), Is.True,
                    $"All six publishing remotes including explicit true ({sessionId}) should be subscribed.");
            }
        }

        [Test]
        public void When_explicit_true_set_on_auto_selected_participant_expect_auto_slot_freed_for_waiting_publisher()
        {
            var publishers = new[] { "p1", "p2", "p3", "p4", "p5", "p6" };
            _selector.Reconcile(publishers);

            _selector.SetExplicit("p1", true);
            _selector.Reconcile(publishers);

            Assert.That(_selector.IsAutoSelected("p1"), Is.False,
                "Explicit true on an auto-selected participant must release its auto slot.");
            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "The freed auto slot should be refilled by p6.");
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.True,
                "Explicit true participant p1 must remain subscribed.");
            Assert.That(_selector.ShouldSubscribe("p6", true), Is.True,
                "Waiting publisher p6 must be promoted into the freed auto slot.");
        }

        [Test]
        public void When_explicit_true_participant_unpublishes_and_republishes_expect_publish_gated_and_intent_preserved()
        {
            _selector.SetExplicit("p1", true);
            _selector.Reconcile(Array.Empty<string>());

            Assert.That(_selector.ShouldSubscribe("p1", isPublishingVideo: false), Is.False,
                "Explicit true must remain publish-gated while the participant is not publishing video.");
            Assert.That(_selector.TryGetExplicit("p1", out var enabled) && enabled, Is.True,
                "Explicit true intent must be preserved while the participant is unpublished.");

            _selector.Reconcile(new[] { "p1" });

            Assert.That(_selector.ShouldSubscribe("p1", isPublishingVideo: true), Is.True,
                "Explicit true participant must subscribe immediately once publishing.");
            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(0),
                "Explicit true participant must not consume an auto slot upon publishing.");
        }

        [Test]
        public void When_explicit_intent_toggled_expect_latest_value_wins()
        {
            _selector.SetExplicit("p1", false);
            _selector.Reconcile(new[] { "p1" });
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.False,
                "Explicit false must suppress subscription.");

            _selector.SetExplicit("p1", true);
            _selector.Reconcile(new[] { "p1" });
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.True,
                "Switching explicit intent to true must subscribe.");

            _selector.SetExplicit("p1", false);
            _selector.Reconcile(new[] { "p1" });
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.False,
                "Switching explicit intent back to false must unsubscribe.");
        }

        [Test]
        public void When_cleared_expect_explicit_and_auto_state_removed()
        {
            _selector.SetExplicit("p1", false);
            _selector.SetExplicit("p2", true);
            _selector.Reconcile(new[] { "p1", "p2", "p3" });

            _selector.Clear();

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(0),
                "Clear must remove all auto-selected slots.");
            Assert.That(_selector.TryGetExplicit("p1", out _), Is.False,
                "Clear must remove explicit false entries.");
            Assert.That(_selector.TryGetExplicit("p2", out _), Is.False,
                "Clear must remove explicit true entries.");
        }

        [Test]
        public void When_cap_is_zero_expect_no_auto_subscriptions_but_explicit_true_still_subscribes()
        {
            var zeroCap = new RemoteVideoAutoSubscriptionSelector(0);
            zeroCap.SetExplicit("p2", true);
            zeroCap.Reconcile(new[] { "p1", "p2" });

            Assert.That(zeroCap.AutoSelectedCount, Is.EqualTo(0),
                "Zero cap must never auto-select any participant.");
            Assert.That(zeroCap.ShouldSubscribe("p1", true), Is.False,
                "Non-explicit participant must not be subscribed when cap is zero.");
            Assert.That(zeroCap.ShouldSubscribe("p2", true), Is.True,
                "Explicit true participant must still subscribe when cap is zero.");
        }

        [Test]
        public void When_duplicate_or_empty_session_ids_passed_expect_ignored_safely()
        {
            _selector.Reconcile(new[] { null, string.Empty, "p1", "p1", "p2" });

            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(2),
                "Null, empty, and duplicate session IDs must not consume extra auto slots.");
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.True, "p1 must be selected.");
            Assert.That(_selector.ShouldSubscribe("p2", true), Is.True, "p2 must be selected.");
            Assert.That(_selector.ShouldSubscribe(string.Empty, true), Is.False,
                "Empty session ID must never subscribe.");
        }

        [Test]
        public void When_preference_is_unset_expect_get_preference_returns_auto()
        {
            Assert.That(_selector.GetPreference("p1"), Is.EqualTo(IncomingVideoPreference.Auto),
                "Unset participants must default to IncomingVideoPreference.Auto.");
        }

        [Test]
        public void When_set_preference_called_expect_get_preference_and_subscription_match()
        {
            var publishers = new[] { "p1", "p2", "p3", "p4", "p5", "p6" };
            _selector.Reconcile(publishers);

            _selector.SetPreference("p1", IncomingVideoPreference.Disabled);
            _selector.Reconcile(publishers);
            Assert.That(_selector.GetPreference("p1"), Is.EqualTo(IncomingVideoPreference.Disabled),
                "Disabled preference must be reported by GetPreference.");
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.False,
                "Disabled preference must suppress subscription.");
            Assert.That(_selector.ShouldSubscribe("p6", true), Is.True,
                "Disabling an auto-selected publisher must free its slot for p6.");

            _selector.SetPreference("p1", IncomingVideoPreference.Enabled);
            _selector.Reconcile(publishers);
            Assert.That(_selector.GetPreference("p1"), Is.EqualTo(IncomingVideoPreference.Enabled),
                "Enabled preference must be reported by GetPreference.");
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.True,
                "Enabled preference must subscribe without consuming an auto slot.");
            Assert.That(_selector.AutoSelectedCount, Is.EqualTo(5),
                "All five auto slots must stay with p2..p6.");

            _selector.SetPreference("p1", IncomingVideoPreference.Auto);
            _selector.Reconcile(publishers);
            Assert.That(_selector.GetPreference("p1"), Is.EqualTo(IncomingVideoPreference.Auto),
                "Returning to Auto must clear explicit preference.");
            Assert.That(_selector.TryGetExplicit("p1", out _), Is.False,
                "Auto preference must not leave an explicit override.");
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.False,
                "Returning to Auto while five sticky slots are full must not evict sticky auto selections.");
        }

        [Test]
        public void When_clear_explicit_called_with_open_slot_expect_participant_auto_selected_on_reconcile()
        {
            var publishers = new[] { "p1", "p2", "p3" };
            _selector.SetPreference("p1", IncomingVideoPreference.Disabled);
            _selector.Reconcile(publishers);
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.False,
                "Precondition: disabled participant must not subscribe.");

            _selector.ClearExplicit("p1");
            _selector.Reconcile(publishers);

            Assert.That(_selector.GetPreference("p1"), Is.EqualTo(IncomingVideoPreference.Auto),
                "ClearExplicit must restore Auto preference.");
            Assert.That(_selector.IsAutoSelected("p1"), Is.True,
                "Cleared participant must claim an open auto slot on Reconcile.");
            Assert.That(_selector.ShouldSubscribe("p1", true), Is.True,
                "Cleared participant must be subscribed once it claims an auto slot.");
        }

        [Test]
        public void When_reconcile_prunes_auto_selected_participants_expect_removed_sessions_reported()
        {
            _selector.Reconcile(new[] { "p1", "p2", "p3" });

            var removed = new List<string>();
            _selector.Reconcile(new[] { "p1", "p3" }, removed);
            Assert.That(removed, Is.EquivalentTo(new[] { "p2" }),
                "Reconcile must report auto-selected participants that stopped publishing.");

            removed.Clear();
            _selector.Reconcile(Array.Empty<string>(), removed);
            Assert.That(removed, Is.EquivalentTo(new[] { "p1", "p3" }),
                "Reconcile with no publishers must report all cleared auto-selected participants.");
        }

        [Test]
        public void When_invalid_incoming_video_preference_passed_expect_argument_out_of_range()
        {
            Assert.That(() => _selector.SetPreference("p1", (IncomingVideoPreference)99),
                Throws.TypeOf<ArgumentOutOfRangeException>(),
                "Unsupported IncomingVideoPreference values must be rejected.");
        }

        private RemoteVideoAutoSubscriptionSelector _selector;
    }
}
#endif
