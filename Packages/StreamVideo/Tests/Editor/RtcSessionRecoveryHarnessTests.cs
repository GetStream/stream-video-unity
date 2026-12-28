#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Libs.Auth;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.TestTools;
using SfuErrorEvent = StreamVideo.v1.Sfu.Events.Error;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;
using TrackType = StreamVideo.Core.Models.Sfu.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Deterministic EditMode recovery and lifecycle test suite for <see cref="RtcSession"/>
    /// covering recovery transition rows R-01 through R-23 and harness mutation checks (UNI-230 / V1-001).
    /// </summary>
    internal sealed class RtcSessionRecoveryHarnessTests
    {
        [SetUp]
        public void SetUp()
        {
            _savedTimeScale = Time.timeScale;
            _savedIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            _harness = new RtcSessionRecoveryHarness();
        }

        [TearDown]
        public void TearDown()
        {
            Time.timeScale = _savedTimeScale;
            LogAssert.ignoreFailingMessages = _savedIgnoreFailingMessages;
            _harness?.Dispose();
            _harness = null;
        }

        private void RecreateHarness(StreamClientConfig config)
        {
            _harness?.Dispose();
            _harness = new RtcSessionRecoveryHarness(config);
        }

        // R-01a: SFU WS closed unexpectedly while both peer connections are healthy -> FAST reconnect
        [UnityTest]
        public IEnumerator When_r01_sfu_ws_closes_unexpectedly_with_healthy_pcs_expect_fast_reconnect_keeps_session_and_pcs()
            => When_r01_sfu_ws_closes_unexpectedly_with_healthy_pcs_expect_fast_reconnect_keeps_session_and_pcs_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-01b: SFU WS closed unexpectedly while a peer connection is unhealthy -> REJOIN reconnect
        [UnityTest]
        public IEnumerator When_r01_sfu_ws_closes_unexpectedly_with_unhealthy_pc_expect_rejoin_with_new_session_and_previous_session_id()
            => When_r01_sfu_ws_closes_unexpectedly_with_unhealthy_pc_expect_rejoin_with_new_session_and_previous_session_id_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-02: Signal health-check timeout (15s on unscaled virtual clock, including when Time.timeScale = 0) -> FAST reconnect
        [UnityTest]
        public IEnumerator When_r02_sfu_health_check_times_out_while_timescale_zero_expect_fast_reconnect_within_15_seconds()
            => When_r02_sfu_health_check_times_out_while_timescale_zero_expect_fast_reconnect_within_15_seconds_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-03: SFU Error with FAST / REJOIN / Unspecified strategy
        [UnityTest]
        public IEnumerator When_r03_sfu_error_with_fast_rejoin_or_unspecified_expect_matching_recovery_strategy()
            => When_r03_sfu_error_with_fast_rejoin_or_unspecified_expect_matching_recovery_strategy_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-04: SFU Error with MIGRATE strategy
        [UnityTest]
        public IEnumerator When_r04_sfu_error_with_migrate_expect_fallback_rejoin_with_migrating_from_exclusion()
            => When_r04_sfu_error_with_migrate_expect_fallback_rejoin_with_migrating_from_exclusion_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-05: SFU Error with DISCONNECT strategy -> leaves call cleanly
        [UnityTest]
        public IEnumerator When_r05_sfu_error_with_disconnect_expect_call_stopped_and_left()
            => When_r05_sfu_error_with_disconnect_expect_call_stopped_and_left_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-06: SFU GoAway (SHUTTING_DOWN / REBALANCE) -> migrates away from draining SFU
        [UnityTest]
        public IEnumerator When_r06_sfu_go_away_received_expect_recovery_excludes_draining_sfu_and_moves_to_new_edge()
            => When_r06_sfu_go_away_received_expect_recovery_excludes_draining_sfu_and_moves_to_new_edge_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-07: ParticipantMigrationComplete event dispatched while active
        [UnityTest]
        public IEnumerator When_r07_participant_migration_complete_received_expect_event_handled_and_session_stays_joined()
            => When_r07_participant_migration_complete_received_expect_event_handled_and_session_stays_joined_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-08: ICE disconnected on publisher or subscriber -> ICE restart (and FAST escalation on ParticipantSignalLost)
        [UnityTest]
        public IEnumerator When_r08_ice_disconnected_on_publisher_or_subscriber_expect_ice_restart_and_fast_recovery_on_signal_lost()
            => When_r08_ice_disconnected_on_publisher_or_subscriber_expect_ice_restart_and_fast_recovery_on_signal_lost_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-09: PeerConnection Failed -> triggers REJOIN with new peer connections
        [UnityTest]
        public IEnumerator When_r09_peer_connection_fails_expect_rejoin_creates_new_peer_connections()
            => When_r09_peer_connection_fails_expect_rejoin_creates_new_peer_connections_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-10: SFU ICERestart event for publisher and subscriber
        [UnityTest]
        public IEnumerator When_r10_sfu_ice_restart_received_expect_indicated_peer_connection_restarts_ice()
            => When_r10_sfu_ice_restart_received_expect_indicated_peer_connection_restarts_ice_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-11: Short network offline (<= fast_reconnect_deadline_seconds) then online -> FAST reconnect
        [UnityTest]
        public IEnumerator When_r11_network_offline_then_online_within_deadline_expect_fast_reconnect()
            => When_r11_network_offline_then_online_within_deadline_expect_fast_reconnect_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-12: Long network outage (> 30s) with offline reconnect attempt in between -> REJOIN recovery when back online
        [UnityTest]
        public IEnumerator When_r12_long_outage_triggers_offline_attempt_then_network_returns_expect_rejoin_recovery_not_stuck()
            => When_r12_long_outage_triggers_offline_attempt_then_network_returns_expect_rejoin_recovery_not_stuck_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-13: Network handover (no offline gap, ICE disconnect + signal drop) -> FAST recovery and ICE restart
        [UnityTest]
        public IEnumerator When_r13_network_handover_without_offline_gap_expect_fast_reconnect_and_ice_restart()
            => When_r13_network_handover_without_offline_gap_expect_fast_reconnect_and_ice_restart_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-14: FAST attempts keep failing -> escalates to REJOIN after the FAST retries are exhausted, preserving previous_session_id and preferences
        [UnityTest]
        public IEnumerator When_r14_fast_attempts_keep_failing_expect_escalation_to_rejoin_with_original_previous_session_id()
            => When_r14_fast_attempts_keep_failing_expect_escalation_to_rejoin_with_original_previous_session_id_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-15: REJOIN keeps failing -> retries until recovery, or transitions to ReconnectingFailed on unrecoverable error
        [UnityTest]
        public IEnumerator When_r15_rejoin_keeps_failing_expect_retries_until_success_and_reconnecting_failed_on_unrecoverable_error()
            => When_r15_rejoin_keeps_failing_expect_retries_until_success_and_reconnecting_failed_on_unrecoverable_error_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-16: FAST join answered with reconnected=false -> rejected FAST escalates immediately to REJOIN
        [UnityTest]
        public IEnumerator When_r16_fast_join_answered_with_reconnected_false_expect_immediate_escalation_to_rejoin()
            => When_r16_fast_join_answered_with_reconnected_false_expect_immediate_escalation_to_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-17: SFU JoinResponse never arrives -> 5s join timeout, retry, and SFU exclusion after two failures
        [UnityTest]
        public IEnumerator When_r17_sfu_join_response_stalls_expect_5_second_timeout_retry_and_sfu_exclusion()
            => When_r17_sfu_join_response_stalls_expect_5_second_timeout_retry_and_sfu_exclusion_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-18: Coordinator WebSocket lost mid-call -> media unaffected, coordinator reconnects and refreshes call
        [UnityTest]
        public IEnumerator When_r18_coordinator_ws_lost_mid_call_expect_call_stays_joined_and_coordinator_recovers()
            => When_r18_coordinator_ws_lost_mid_call_expect_call_stays_joined_and_coordinator_recovers_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-19: Auth token expires (REST code 40) mid-call -> refreshes via ITokenProvider and retries without stopping call
        [UnityTest]
        public IEnumerator When_r19_auth_token_expires_mid_call_expect_token_refreshed_and_call_continues()
            => When_r19_auth_token_expires_mid_call_expect_token_refreshed_and_call_continues_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-20: Leave or dispose during in-flight join or recovery -> cancels work and stays Left without resurrection
        [UnityTest]
        public IEnumerator When_r20_leave_called_during_in_flight_join_or_recovery_expect_cancelled_and_final_state_left()
            => When_r20_leave_called_during_in_flight_join_or_recovery_expect_cancelled_and_final_state_left_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-21: Call ended (coordinator call.ended for other call vs active call)
        [UnityTest]
        public IEnumerator When_r21_call_ended_event_received_expect_only_active_call_leaves()
            => When_r21_call_ended_event_received_expect_only_active_call_leaves_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-22: Repeated or overlapping triggers -> single in-flight recovery via ReconnectGuard
        [UnityTest]
        public IEnumerator When_r22_overlapping_reconnect_triggers_fire_expect_single_serialized_recovery()
            => When_r22_overlapping_reconnect_triggers_fire_expect_single_serialized_recovery_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-23: App backgrounded / foregrounded -> suspends video (and optional audio) on pause and restores on resume
        [UnityTest]
        public IEnumerator When_r23_app_backgrounded_and_foregrounded_expect_media_suspended_and_restored_with_session_intact()
            => When_r23_app_backgrounded_and_foregrounded_expect_media_suspended_and_restored_with_session_intact_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reconnect_reuses_publisher_expect_resumed_video_unmuted()
            => When_fast_reconnect_reuses_publisher_expect_resumed_video_unmuted_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // Mutation check 1: Disabling FAST-to-REJOIN escalation must fail the escalation check
        [UnityTest]
        public IEnumerator When_mutation_disables_fast_to_rejoin_escalation_expect_rejoin_escalation_does_not_occur()
            => When_mutation_disables_fast_to_rejoin_escalation_expect_rejoin_escalation_does_not_occur_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // Mutation check 2: Disabling join timeout must leave a stalled join pending past 5 seconds
        [UnityTest]
        public IEnumerator When_mutation_disables_join_timeout_expect_stalled_join_does_not_time_out_at_5_seconds()
            => When_mutation_disables_join_timeout_expect_stalled_join_does_not_time_out_at_5_seconds_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_joining_second_call_after_leaving_first_call_and_first_attempt_fails_expect_retries_and_joins()
            => When_joining_second_call_after_leaving_first_call_and_first_attempt_fails_expect_retries_and_joins_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-20b: Leave during the delay between join attempts -> no further attempt and stays Left
        [UnityTest]
        public IEnumerator When_leave_called_during_join_retry_delay_expect_no_further_join_attempt_and_state_left()
            => When_leave_called_during_join_retry_delay_expect_no_further_join_attempt_and_state_left_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-20c: IStreamCall.LeaveAsync during the delay between join attempts -> passes the active-call guard and stops the join
        [UnityTest]
        public IEnumerator When_call_leave_async_called_during_join_retry_delay_expect_no_further_join_attempt()
            => When_call_leave_async_called_during_join_retry_delay_expect_no_further_join_attempt_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-08b: FAST recovery after ParticipantSignalLost must keep the SFU session
        [UnityTest]
        public IEnumerator When_fast_reconnect_after_participant_signal_lost_expect_no_leave_request_for_resumed_session()
            => When_fast_reconnect_after_participant_signal_lost_expect_no_leave_request_for_resumed_session_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // R-03b: FAST recovery after an SFU error must keep the SFU session
        [UnityTest]
        public IEnumerator When_fast_reconnect_after_sfu_error_expect_no_leave_request_for_resumed_session()
            => When_fast_reconnect_after_sfu_error_expect_no_leave_request_for_resumed_session_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-12 (network reported online): recovery keeps failing -> backoff, rejoin limit, then the call is left
        [UnityTest]
        public IEnumerator When_recovery_keeps_failing_while_network_reported_online_expect_bounded_rejoins_then_call_left()
            => When_recovery_keeps_failing_while_network_reported_online_expect_bounded_rejoins_then_call_left_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-12 (configured timeout): recovery keeps failing -> ReconnectingFailed and leave once the timeout elapses
        [UnityTest]
        public IEnumerator When_reconnect_timeout_elapses_expect_reconnecting_failed_then_call_left()
            => When_reconnect_timeout_elapses_expect_reconnecting_failed_then_call_left_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // A join after giving up must not carry the abandoned recovery's reconnect details
        [UnityTest]
        public IEnumerator When_joining_after_reconnect_gave_up_expect_fresh_join_without_reconnect_details()
            => When_joining_after_reconnect_gave_up_expect_fresh_join_without_reconnect_details_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-13: flapping network -> one recovery at a time, ends Joined
        [UnityTest]
        public IEnumerator When_network_flaps_expect_single_recovery_at_a_time_and_joined()
            => When_network_flaps_expect_single_recovery_at_a_time_and_joined_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-13: the network drops and returns during a retry delay -> the running recovery continues and ends Joined
        [UnityTest]
        public IEnumerator When_network_drops_and_returns_during_reconnect_retry_delay_expect_recovery_continues_and_joined()
            => When_network_drops_and_returns_during_reconnect_retry_delay_expect_recovery_continues_and_joined_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-13: the network drops and returns during an in-flight REJOIN -> the running recovery continues and ends Joined
        [UnityTest]
        public IEnumerator When_network_drops_and_returns_during_in_flight_rejoin_expect_recovery_continues_and_joined()
            => When_network_drops_and_returns_during_in_flight_rejoin_expect_recovery_continues_and_joined_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-12 (offline): the device stays offline past the configured timeout -> ReconnectingFailed and leave
        [UnityTest]
        public IEnumerator When_device_stays_offline_past_reconnect_timeout_expect_reconnecting_failed_then_call_left()
            => When_device_stays_offline_past_reconnect_timeout_expect_reconnecting_failed_then_call_left_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-12 (offline): time spent reconnecting before going offline counts toward the timeout
        [UnityTest]
        public IEnumerator When_recovery_fails_then_device_goes_offline_expect_timeout_measured_from_connection_loss()
            => When_recovery_fails_then_device_goes_offline_expect_timeout_measured_from_connection_loss_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-12 (offline): recovering to Joined restarts the timeout for the next outage
        [UnityTest]
        public IEnumerator When_call_recovers_between_two_offline_periods_expect_reconnect_timeout_restarts()
            => When_call_recovers_between_two_offline_periods_expect_reconnect_timeout_restarts_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        // S-12 (offline): with the default timeout of 0 a long outage keeps the call and recovers when the network returns
        [UnityTest]
        public IEnumerator When_device_stays_offline_with_reconnect_timeout_zero_expect_call_kept_and_recovered_when_online()
            => When_device_stays_offline_with_reconnect_timeout_zero_expect_call_kept_and_recovered_when_online_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_short_outage_leaves_an_unusable_peer_expect_rejoin(
            [ValueSource(nameof(UnusablePeers))] UnusablePeer peer)
            => When_short_outage_leaves_an_unusable_peer_expect_rejoin_Async(peer).RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_both_peers_are_disconnected_expect_fast()
            => When_both_peers_are_disconnected_expect_fast_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_peer_fails_after_fast_selection_expect_no_fast_join()
            => When_peer_fails_after_fast_selection_expect_no_fast_join_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_ice_fails_then_recovers_during_fast_expect_rejoin()
            => When_ice_fails_then_recovers_during_fast_expect_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_join_is_rejected_with_rejoin_strategy_expect_immediate_rejoin()
            => When_fast_join_is_rejected_with_rejoin_strategy_expect_immediate_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_rejoin_then_fast_arrive_during_fast_join_expect_rejoin_then_independent_fast()
            => When_rejoin_then_fast_arrive_during_fast_join_expect_rejoin_then_independent_fast_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_publish_track_not_found_during_fast_publisher_negotiation_expect_rejoin()
            => When_publish_track_not_found_during_fast_publisher_negotiation_expect_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_rejoin_precedes_fast_socket_disconnect_expect_rejoin()
            => When_rejoin_precedes_fast_socket_disconnect_expect_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_offline_interrupts_mandatory_recovery_expect_rejoin_on_return()
            => When_offline_interrupts_mandatory_recovery_expect_rejoin_on_return_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_leaving_with_pending_rejoin_expect_no_resurrection()
            => When_leaving_with_pending_rejoin_expect_no_resurrection_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_go_away_during_fast_expect_migrate_from_draining_edge()
            => When_go_away_during_fast_expect_migrate_from_draining_edge_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_offline_interrupts_go_away_during_fast_expect_rejoin_away_from_draining_edge()
            => When_offline_interrupts_go_away_during_fast_expect_rejoin_away_from_draining_edge_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_negotiated_subscriber_gets_offer_within_five_seconds_expect_fast()
            => When_negotiated_subscriber_gets_offer_within_five_seconds_expect_fast_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_offer_follows_fast_join_response_in_same_drain_expect_negotiation_awaited()
            => When_offer_follows_fast_join_response_in_same_drain_expect_negotiation_awaited_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_no_offer_five_seconds_after_fast_join_expect_reconnecting_then_rejoin()
            => When_no_offer_five_seconds_after_fast_join_expect_reconnecting_then_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_slow_fast_join_gets_offer_within_five_seconds_after_join_expect_fast()
            => When_slow_fast_join_gets_offer_within_five_seconds_after_join_expect_fast_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_negotiated_fast_join_times_out_expect_fast_retry_before_rejoin()
            => When_negotiated_fast_join_times_out_expect_fast_retry_before_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_old_socket_dispatches_offer_and_error_expect_fast_still_waits_for_current_offer()
            => When_old_socket_dispatches_offer_and_error_expect_fast_still_waits_for_current_offer_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reuses_healthy_socket_expect_no_subscriber_offer_wait()
            => When_fast_reuses_healthy_socket_expect_no_subscriber_offer_wait_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_first_subscriber_offer_arrives_during_fast_expect_negotiation_awaited()
            => When_first_subscriber_offer_arrives_during_fast_expect_negotiation_awaited_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_first_join_send_answer_times_out_expect_rejoin()
            => When_first_join_send_answer_times_out_expect_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_first_join_send_answer_exhausts_rpc_retries_expect_rejoin()
            => When_first_join_send_answer_exhausts_rpc_retries_expect_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_first_subscriber_negotiation_fails_while_joining_expect_rejoin_after_joined()
            => When_first_subscriber_negotiation_fails_while_joining_expect_rejoin_after_joined_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_first_answer_succeeds_after_an_early_failure_expect_no_rejoin()
            => When_first_answer_succeeds_after_an_early_failure_expect_no_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_is_queued_before_first_offer_fails_expect_one_rejoin()
            => When_fast_is_queued_before_first_offer_fails_expect_one_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_new_subscriber_fails_during_rejoin_expect_another_rejoin_after_guard_releases()
            => When_new_subscriber_fails_during_rejoin_expect_another_rejoin_after_guard_releases_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_leaving_during_first_subscriber_answer_expect_no_rejoin()
            => When_leaving_during_first_subscriber_answer_expect_no_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_send_answer_exhausts_rpc_retries_expect_rejoin()
            => When_fast_send_answer_exhausts_rpc_retries_expect_rejoin_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_in_call_send_answer_fails_expect_next_disconnect_to_restart_subscriber_ice()
            => When_in_call_send_answer_fails_expect_next_disconnect_to_restart_subscriber_ice_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_offline_cancels_send_answer_retry_expect_subscriber_ice_restart_released()
            => When_offline_cancels_send_answer_retry_expect_subscriber_ice_restart_released_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_leaving_during_fast_offer_wait_expect_immediate_cancellation()
            => When_leaving_during_fast_offer_wait_expect_immediate_cancellation_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_leaving_during_fast_negotiation_expect_immediate_cancellation()
            => When_leaving_during_fast_negotiation_expect_immediate_cancellation_Async().RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_second_outage_interrupts_rejoined_subscriber_negotiation_expect_another_rejoin()
            => When_second_outage_interrupts_rejoined_subscriber_negotiation_expect_another_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_r01_sfu_ws_closes_unexpectedly_with_healthy_pcs_expect_fast_reconnect_keeps_session_and_pcs_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var initialPublisher = _harness.PeerConnections.CurrentPublisher;
            var initialSubscriber = _harness.PeerConnections.CurrentSubscriber;

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-01: Unexpected SFU WS close with healthy PCs must recover to Joined.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-01: FAST reconnect must keep the existing SessionId.");
            Assert.That(_harness.PeerConnections.CurrentPublisher, Is.SameAs(initialPublisher),
                "R-01: FAST reconnect must reuse the existing PublisherPeerConnection.");
            Assert.That(_harness.PeerConnections.CurrentSubscriber, Is.SameAs(initialSubscriber),
                "R-01: FAST reconnect must reuse the existing SubscriberPeerConnection.");
            Assert.That(initialPublisher.RestartIceCount, Is.EqualTo(1),
                "R-01: FAST reconnect must trigger Publisher.RestartIce() after reconnecting the SFU WS.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "R-01: JoinRequest must carry Strategy = Fast.");
        }

        private async Task When_r01_sfu_ws_closes_unexpectedly_with_unhealthy_pc_expect_rejoin_with_new_session_and_previous_session_id_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var initialPublisher = _harness.PeerConnections.CurrentPublisher;

            // Mark publisher unhealthy (Closed) without firing ReconnectionNeeded yet, then drop SFU WS
            initialPublisher.MutableConnectionState = RTCPeerConnectionState.Closed;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            var lastJoin = _harness.Sfu.JoinRequests.Last();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-01: Unexpected SFU WS close with unhealthy PC must recover to Joined via REJOIN.");
            Assert.That(lastJoin.ReconnectDetails.Strategy, Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "R-01: Unhealthy peer connection on SFU WS drop must select Rejoin strategy.");
            Assert.That(lastJoin.ReconnectDetails.PreviousSessionId, Is.EqualTo(initialSessionId),
                "R-01: REJOIN must send the original SessionId as PreviousSessionId.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.Not.EqualTo(initialSessionId),
                "R-01: REJOIN must regenerate a new SessionId.");
            Assert.That(_harness.PeerConnections.CreatedPublishers.Count, Is.EqualTo(2),
                "R-01: REJOIN must create a new PublisherPeerConnection.");
        }

        private async Task When_r02_sfu_health_check_times_out_while_timescale_zero_expect_fast_reconnect_within_15_seconds_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            Time.timeScale = 0f;
            _harness.Sfu.AutoRespondToHealthChecks = false;

            await _harness.AdvanceSecondsAsync(SfuSignalHealthLimits.LossAfterSeconds - 1);
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(1),
                "R-02: Signal loss must not be declared before the 15s health timeout.");

            _harness.Sfu.AutoRespondToHealthChecks = true;
            await _harness.AdvanceSecondsAsync(2.0);

            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(2),
                "R-02: Missing SFU health responses for >15s must trigger reconnect even when Time.timeScale == 0.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "R-02: Signal health timeout with healthy PCs must recover via FAST reconnect.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-02: Session must return to Joined after FAST reconnect.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-02: FAST reconnect after health timeout must keep SessionId.");
        }

        private async Task When_r03_sfu_error_with_fast_rejoin_or_unspecified_expect_matching_recovery_strategy_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            // 1. Unspecified strategy is ignored
            _harness.Sfu.SendError(ErrorCode.Unspecified, WebsocketReconnectStrategy.Unspecified);
            await _harness.SettleAsync();
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(1),
                "R-03: SFU Error with Unspecified strategy must not trigger a reconnect.");

            // 2. FAST strategy triggers FAST reconnect
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            await _harness.SettleAsync();
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(2),
                "R-03: SFU Error with Fast strategy must trigger a reconnect.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "R-03: SFU Error with Fast strategy must send Strategy = Fast.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-03: Fast strategy must preserve SessionId.");

            // 3. REJOIN strategy triggers REJOIN reconnect
            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync();
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(3),
                "R-03: SFU Error with Rejoin strategy must trigger a reconnect.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "R-03: SFU Error with Rejoin strategy must send Strategy = Rejoin.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.PreviousSessionId,
                Is.EqualTo(initialSessionId),
                "R-03: Rejoin strategy must send PreviousSessionId.");
        }

        private async Task When_r04_sfu_error_with_migrate_expect_fallback_rejoin_with_migrating_from_exclusion_Async()
        {
            await _harness.ConnectAndJoinAsync();

            _harness.Sfu.SendError(ErrorCode.SfuFull, WebsocketReconnectStrategy.Migrate);
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "R-04: SFU Error with Migrate strategy must start a migration.");

            // The new SFU never confirms the migration
            await _harness.AdvanceSecondsAsync(RtcSession.MigrationCompleteTimeout.TotalSeconds + 1);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-04: SFU Error with Migrate strategy must recover to Joined via fallback Rejoin.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "R-04: An unconfirmed migration must fall back to Rejoin.");
            Assert.That(_harness.Coordinator.JoinRequests.Last().MigratingFrom, Is.EqualTo("sfu-a"),
                "R-04: Fallback Rejoin after Migrate must exclude the old SFU via migrating_from.");
            Assert.That(_harness.Coordinator.AssignedEdges.Last(), Is.EqualTo("sfu-b"),
                "R-04: Coordinator must assign the fallback SFU edge.");
        }

        private async Task When_r05_sfu_error_with_disconnect_expect_call_stopped_and_left_Async()
        {
            await _harness.ConnectAndJoinAsync();

            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Disconnect, shouldRetry: false);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Left),
                "R-05: SFU Error with Disconnect strategy must transition CallState to Left.");
            Assert.That(_harness.Session.ActiveCall, Is.Null,
                "R-05: SFU Error with Disconnect strategy must clear ActiveCall.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(1),
                "R-05: Disconnect strategy must not attempt to reconnect.");
        }

        private async Task When_r06_sfu_go_away_received_expect_recovery_excludes_draining_sfu_and_moves_to_new_edge_Async()
        {
            await _harness.ConnectAndJoinAsync();

            _harness.Sfu.SendGoAway(GoAwayReason.ShuttingDown);
            await _harness.SettleAsync();
            _harness.Sfu.SendParticipantMigrationComplete();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-06: GoAway must migrate the call and return to Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Migrate),
                "R-06: GoAway must recover with Strategy = Migrate.");
            Assert.That(_harness.Coordinator.JoinRequests.Last().MigratingFrom, Is.EqualTo("sfu-a"),
                "R-06: GoAway recovery must send migrating_from = sfu-a so the client does not land back on the draining SFU.");
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-b"),
                "R-06: Session must connect to the new SFU host assigned by the coordinator.");
        }

        private async Task When_r07_participant_migration_complete_received_expect_event_handled_and_session_stays_joined_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var completedCount = 0;
            CurrentSfuWebSocket.ParticipantMigrationComplete += () => completedCount++;

            _harness.Sfu.SendParticipantMigrationComplete();
            await _harness.SettleAsync();

            Assert.That(completedCount, Is.EqualTo(1),
                "R-07: ParticipantMigrationComplete must be dispatched by SfuWebSocket.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-07: ParticipantMigrationComplete must leave the session Joined.");
        }

        private async Task When_r08_ice_disconnected_on_publisher_or_subscriber_expect_ice_restart_and_fast_recovery_on_signal_lost_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            var subscriber = _harness.PeerConnections.CurrentSubscriber;

            // Publisher ICE disconnected past the grace period -> restarts publisher ICE
            publisher.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(IceRestartGraceElapsedSeconds);
            Assert.That(publisher.RestartIceCount, Is.EqualTo(1),
                "R-08: Publisher ICE Disconnected must trigger Publisher.RestartIce().");

            // Subscriber ICE disconnected past the grace period -> calls GeneratedAPI.IceRestart RPC
            subscriber.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(IceRestartGraceElapsedSeconds);
            Assert.That(_harness.Sfu.IceRestartRequests.Count, Is.EqualTo(1),
                "R-08: Subscriber ICE Disconnected must send an IceRestart RPC to the SFU.");

            // Subscriber ICE restart fails with ParticipantSignalLost -> escalates to FAST reconnect
            subscriber.ResetIceRestart();
            _harness.Sfu.NextIceRestartErrorCode = ErrorCode.ParticipantSignalLost;
            subscriber.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(IceRestartGraceElapsedSeconds);

            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(2),
                "R-08: IceRestart failing with ParticipantSignalLost must trigger a FAST reconnect.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "R-08: ParticipantSignalLost during ICE restart must use Strategy = Fast.");
        }

        private async Task When_r09_peer_connection_fails_expect_rejoin_creates_new_peer_connections_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var initialPublisher = _harness.PeerConnections.CurrentPublisher;

            initialPublisher.SimulateConnectionState(RTCPeerConnectionState.Failed);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-09: PeerConnection Failed must recover the call to Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "R-09: PeerConnection Failed must trigger REJOIN.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.Not.EqualTo(initialSessionId),
                "R-09: REJOIN after PC failure must generate a new SessionId.");
            Assert.That(initialPublisher.IsDisposed, Is.True,
                "R-09: Failed PublisherPeerConnection must be disposed when replaced.");
            Assert.That(_harness.PeerConnections.CurrentPublisher, Is.Not.SameAs(initialPublisher),
                "R-09: REJOIN must create a new PublisherPeerConnection instance.");
        }

        private async Task When_r10_sfu_ice_restart_received_expect_indicated_peer_connection_restarts_ice_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            var subscriber = _harness.PeerConnections.CurrentSubscriber;

            _harness.Sfu.SendIceRestart(PeerType.PublisherUnspecified);
            await _harness.SettleAsync();
            Assert.That(publisher.RestartIceCount, Is.EqualTo(1),
                "R-10: SFU ICERestart for Publisher must invoke Publisher.RestartIce().");

            _harness.Sfu.SendIceRestart(PeerType.Subscriber);
            await _harness.SettleAsync();
            Assert.That(subscriber.RestartIceCount, Is.EqualTo(1),
                "R-10: SFU ICERestart for Subscriber must invoke Subscriber.RestartIce().");
            Assert.That(_harness.Sfu.IceRestartRequests.Count, Is.EqualTo(1),
                "R-10: Subscriber.RestartIce() must send an IceRestart Twirp RPC.");
        }

        private async Task When_r11_network_offline_then_online_within_deadline_expect_fast_reconnect_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);

            _harness.Network.SetOnline(false);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                "R-11: Losing network must immediately set CallState to Offline.");

            await _harness.AdvanceSecondsAsync(10);
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();

            AssertFast(before);
            Assert.That(_harness.Sfu.LeaveRequests.Any(r => r.SessionId == before.SessionId), Is.False,
                "R-11: FAST reconnect after going online must not send LeaveCallRequest for the resumed session.");
        }

        private async Task When_r12_long_outage_triggers_offline_attempt_then_network_returns_expect_rejoin_recovery_not_stuck_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            // Go offline and fail any SFU connect while offline
            _harness.Network.SetOnline(false);
            _harness.Sfu.FailNextSocketConnects(1);

            // Simulate SFU disconnect / health timeout firing while offline (t = +20s)
            await _harness.AdvanceSecondsAsync(20);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                "R-12: When a reconnect attempt fails while the network is down, CallState must remain Offline.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False,
                "R-12: Reconnect guard must be released when the loop stops due to offline network.");

            // Stay offline past the 30s fast reconnect deadline (total 60s), then come back online
            await _harness.AdvanceSecondsAsync(40);
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-12: Coming back online after a >30s outage must recover to Joined instead of staying stuck.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "R-12: Coming back online after fast_reconnect_deadline_seconds must use REJOIN.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.PreviousSessionId,
                Is.EqualTo(initialSessionId),
                "R-12: REJOIN after a long outage must preserve the original SessionId as PreviousSessionId.");
        }

        private async Task When_r13_network_handover_without_offline_gap_expect_fast_reconnect_and_ice_restart_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var publisher = _harness.PeerConnections.CurrentPublisher;

            // Handover: ICE briefly disconnects and SFU signaling socket resets without an OS offline event
            publisher.SimulateIceState(RTCIceConnectionState.Disconnected);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-13: Network handover must recover the session to Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "R-13: Handover with healthy peer connections must use FAST reconnect.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-13: Handover FAST reconnect must preserve SessionId.");
            Assert.That(publisher.RestartIceCount, Is.GreaterThanOrEqualTo(1),
                "R-13: Handover recovery must restart publisher ICE.");
        }

        private async Task When_r14_fast_attempts_keep_failing_expect_escalation_to_rejoin_with_original_previous_session_id_Async()
        {
            _harness.Sfu.InitialParticipants.Add(new SfuParticipant
            {
                UserId = "remote-user",
                SessionId = "remote-session-1",
                TrackLookupPrefix = "remote-prefix",
                PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
            });

            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            // User explicitly disables incoming audio for remote-session-1 before reconnect
            _harness.Session.UpdateIncomingAudioRequested("remote-session-1", false);

            // Fail the initial FAST attempt plus CallRejoinMaxFastAttempts FAST retries, then let the escalated REJOIN succeed
            var coordinatorJoinsBeforeReconnect = _harness.Coordinator.JoinRequests.Count;
            _harness.Sfu.FailNextSocketConnects(RtcSession.CallRejoinMaxFastAttempts + 1);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.AdvanceSecondsAsync(15);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-14: After the FAST attempts are exhausted, RtcSession must escalate to REJOIN and recover to Joined.");
            Assert.That(_harness.Coordinator.JoinRequests.Count - coordinatorJoinsBeforeReconnect, Is.EqualTo(1),
                "R-14: All simulated connect failures must be consumed by FAST attempts, so a single REJOIN succeeds. " +
                "Escalating earlier would spend a failure on REJOIN and require a second coordinator join.");

            var lastJoin = _harness.Sfu.JoinRequests.Last();
            Assert.That(lastJoin.ReconnectDetails.Strategy, Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "R-14: The successful attempt after the failed FAST attempts must be REJOIN.");
            Assert.That(lastJoin.ReconnectDetails.PreviousSessionId, Is.EqualTo(initialSessionId),
                "R-14: Failed FAST attempts must not wipe SessionId; escalated REJOIN must carry the original PreviousSessionId.");
            Assert.That(
                lastJoin.ReconnectDetails.Subscriptions.Any(
                    s => s.SessionId == "remote-session-1" && s.TrackType == SfuTrackType.Audio),
                Is.False,
                "R-14: Participant incoming-audio=false preference must survive failed FAST attempts.");
        }

        private async Task When_r15_rejoin_keeps_failing_expect_retries_until_success_and_reconnecting_failed_on_unrecoverable_error_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            // Fail 2 REJOIN coordinator requests transiently, then succeed on the 3rd REJOIN
            _harness.Coordinator.FailNextJoinRequests(2, code: 500, unrecoverable: false, message: "Temporary outage");
            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.AdvanceSecondsAsync(10);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-15: Transient REJOIN failures must keep retrying until recovery succeeds.");
            var recoveredJoin = _harness.Sfu.JoinRequests.Last();
            Assert.That(recoveredJoin.ReconnectDetails.ReconnectAttempt, Is.EqualTo(3u),
                "R-15: ReconnectAttempt counter must increment across each REJOIN attempt.");
            Assert.That(recoveredJoin.ReconnectDetails.PreviousSessionId, Is.EqualTo(initialSessionId),
                "R-15: Subsequent REJOIN retries must still carry the last joined SessionId as PreviousSessionId.");

            // Unrecoverable coordinator error during REJOIN transitions to ReconnectingFailed, then leaves the call
            _harness.Coordinator.FailNextJoinRequests(1, code: 403, unrecoverable: true, message: "Call permanently forbidden");
            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync(16);

            AssertGaveUpAndLeft("R-15: An unrecoverable coordinator error during REJOIN");
        }

        private async Task When_r16_fast_join_answered_with_reconnected_false_expect_immediate_escalation_to_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            // Next JoinResponse (the FAST attempt) returns reconnected=false; the following attempt (REJOIN) returns reconnected=true
            _harness.Sfu.RespondNextJoinWithReconnectedFalse();
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync(24);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-16: Rejected FAST reconnect (reconnected=false) must escalate to REJOIN and recover to Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(3),
                "R-16: JoinRequests must be: (1) initial join, (2) rejected FAST, (3) immediate REJOIN without extra FAST retries.");
            Assert.That(_harness.Sfu.JoinRequests[1].ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "R-16: First recovery attempt must be FAST.");
            Assert.That(_harness.Sfu.JoinRequests[2].ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "R-16: Second recovery attempt must immediately escalate to REJOIN when reconnected=false.");
            Assert.That(_harness.Sfu.JoinRequests[2].ReconnectDetails.PreviousSessionId,
                Is.EqualTo(initialSessionId),
                "R-16: Escalated REJOIN must carry the original SessionId as PreviousSessionId.");
        }

        private async Task When_r17_sfu_join_response_stalls_expect_5_second_timeout_retry_and_sfu_exclusion_Async()
        {
            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            await _harness.Client.ConnectUserAsync(credentials);

            // Stall the first two SFU JoinResponses on sfu-a; 3rd attempt should exclude sfu-a and join sfu-b
            _harness.Sfu.StallNextJoinResponses(2);

            var joinTask = _harness.Client.JoinCallAsync(StreamCallType.Default, "call-stall", new JoinCallOptions { Create = true });
            await _harness.SettleAsync(4);
            Assert.That(joinTask.IsCompleted, Is.False,
                "R-17: Join must still be waiting before the 5s SFU join timeout elapses.");

            // Advance past first 5s join timeout + 0.5s retry delay
            await _harness.AdvanceSecondsAsync(5.5);
            Assert.That(joinTask.IsCompleted, Is.False,
                "R-17: First timeout must trigger retry attempt 2 on sfu-a.");

            // Advance past second 5s join timeout + 0.5s retry delay -> 3rd attempt excludes sfu-a and joins sfu-b
            await _harness.AdvanceSecondsAsync(5.5);
            await joinTask;

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-17: Third attempt must succeed on sfu-b after two 5s timeouts on sfu-a.");
            Assert.That(_harness.Coordinator.JoinRequests.Last().MigratingFrom, Is.EqualTo("sfu-a"),
                "R-17: After two SFU JoinResponse timeouts on sfu-a, coordinator join must send migrating_from = sfu-a.");
            Assert.That(_harness.Coordinator.AssignedEdges.Last(), Is.EqualTo("sfu-b"),
                "R-17: Coordinator must route the third attempt to sfu-b.");
        }

        private async Task When_r18_coordinator_ws_lost_mid_call_expect_call_stays_joined_and_coordinator_recovers_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var getCallCountBefore = _harness.Coordinator.GetCallRequestCount;

            _harness.Coordinator.SimulateUnexpectedDrop();
            _harness.Tick();

            Assert.That(_harness.LowLevelClient.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "R-18: Coordinator WS drop must schedule a coordinator reconnect.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-18: Coordinator WS drop mid-call must not interrupt RtcSession CallState.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-18: Coordinator WS drop must not change RtcSession SessionId.");

            await _harness.AdvanceSecondsAsync(1.5);

            Assert.That(_harness.LowLevelClient.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "R-18: Coordinator WS must reconnect automatically on virtual time.");
            Assert.That(_harness.Coordinator.GetCallRequestCount, Is.GreaterThan(getCallCountBefore),
                "R-18: Coordinator reconnect during an active call must refresh the active call state.");
        }

        private async Task When_r19_auth_token_expires_mid_call_expect_token_refreshed_and_call_continues_Async()
        {
            var tokenProvider = new FakeTokenProvider();

            await _harness.ConnectWithTokenProviderAndJoinAsync(tokenProvider);
            var initialSessionId = _harness.Session.SessionId.ToString();
            Assert.That(_harness.Coordinator.LastAuthToken, Is.EqualTo("token-1"),
                "R-19: Initial login must use token 1 from the ITokenProvider.");

            // Next coordinator REST call returns code 40 (expired token) once
            _harness.Coordinator.FailNextRequestWithExpiredToken();
            var refreshedCall = await _harness.Client.GetCallAsync(StreamCallType.Default, "call-1");

            Assert.That(refreshedCall, Is.Not.Null,
                "R-19: REST request failing with code 40 must refresh the token and succeed on retry.");
            Assert.That(_harness.Coordinator.LastAuthToken, Is.EqualTo("token-2"),
                "R-19: ITokenProvider must be queried for a fresh token upon code 40.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-19: Token refresh must not stop or disrupt the active RtcSession call.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-19: Token refresh must keep the active RtcSession SessionId unchanged.");
        }

        private async Task When_r20_leave_called_during_in_flight_join_or_recovery_expect_cancelled_and_final_state_left_Async()
        {
            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            await _harness.Client.ConnectUserAsync(credentials);

            // Block the coordinator join request, then call StopAsync while Joining is in flight
            var blockedJoin = _harness.Coordinator.BlockNextJoinRequest();
            var joinTask = _harness.Client.JoinCallAsync(StreamCallType.Default, "call-cancel", new JoinCallOptions { Create = true });
            await _harness.SettleAsync(2);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "R-20: Session must be in Joining state while coordinator join is in flight.");

            var stopTask = _harness.Session.StopAsync("User cancelled join");
            blockedJoin.TrySetResult(true);
            await stopTask;

            try
            {
                await joinTask;
                Assert.Fail("R-20: Leaving during an in-flight join must cancel the join task.");
            }
            catch (OperationCanceledException)
            {
            }

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Left),
                "R-20: Leave during join must leave CallState as Left and never resurrect the session.");
            Assert.That(_harness.Session.ActiveCall, Is.Null,
                "R-20: Leave during join must leave ActiveCall null.");
        }

        private async Task When_r21_call_ended_event_received_expect_only_active_call_leaves_Async()
        {
            await _harness.ConnectAndJoinAsync("call-active");

            // Coordinator sends call.ended for a DIFFERENT call -> active call must remain Joined
            _harness.Coordinator.SendCallEndedEvent("default:other-call");
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-21: Coordinator call.ended for a non-active call must not leave the active call.");
            Assert.That(_harness.Session.ActiveCall?.Cid, Is.EqualTo("default:call-active"),
                "R-21: ActiveCall must remain default:call-active.");

            // Coordinator sends call.ended for the ACTIVE call -> leaves the call
            _harness.Coordinator.SendCallEndedEvent("default:call-active");
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Left),
                "R-21: Coordinator call.ended for the active call must transition CallState to Left.");
            Assert.That(_harness.Session.ActiveCall, Is.Null,
                "R-21: ActiveCall must be cleared after active call ends.");
        }

        private async Task When_r22_overlapping_reconnect_triggers_fire_expect_single_serialized_recovery_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            await StartStalledFastAsync();
            before.Subscriber.SimulateConnectionState(RTCPeerConnectionState.Failed);
            before.Publisher.SimulateConnectionState(RTCPeerConnectionState.Failed);
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            _harness.Sfu.ReleaseStalledJoinResponse();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.PeakConcurrentAttempts, Is.EqualTo(1),
                "R-22: FAST and the mandatory follow-up must never overlap.");
            AssertRejoined(before, afterFast: true);
        }

        private async Task When_r23_app_backgrounded_and_foregrounded_expect_media_suspended_and_restored_with_session_intact_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            Assert.That(_harness.Session.IsPublisherAudioPublished, Is.True,
                "R-23: Audio should be published before backgrounding.");
            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.True,
                "R-23: Video should be published before backgrounding.");

            // Simulate mobile background pause (suspend video + audio)
            _harness.Session.SetPublisherVideoSuspended(true);
            _harness.Session.SetPublisherAudioSuspended(true);
            _harness.Session.SetAudioPlaybackSuspended(true);

            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.False,
                "R-23: Backgrounding must suspend publisher video.");
            Assert.That(_harness.Session.IsPublisherAudioPublished, Is.False,
                "R-23: Backgrounding with audio suspend must suspend publisher audio.");
            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.True,
                "R-23: User video preference must remain true while suspended.");
            Assert.That(_harness.Session.PublisherAudioTrackIsEnabled, Is.True,
                "R-23: User audio preference must remain true while suspended.");

            // Simulate foreground resume
            _harness.Session.SetPublisherVideoSuspended(false);
            _harness.Session.SetPublisherAudioSuspended(false);
            _harness.Session.SetAudioPlaybackSuspended(false);

            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.True,
                "R-23: Foregrounding must restore publisher video.");
            Assert.That(_harness.Session.IsPublisherAudioPublished, Is.True,
                "R-23: Foregrounding must restore publisher audio.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-23: Session must remain Joined across background/foreground transition.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-23: SessionId must remain unchanged across background/foreground transition.");
        }

        private async Task When_fast_reconnect_reuses_publisher_expect_resumed_video_unmuted_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            _harness.Session.SetPublisherVideoSuspended(true);
            _harness.Session.SetPublisherVideoSuspended(false);
            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.True,
                "Precondition: resume publishes video again before the socket drops.");

            var muteCountBeforeDisconnect = _harness.Sfu.UpdateMuteStatesRequests.Count;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST reconnect after resume must return to Joined.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "FAST reconnect must keep the session.");
            Assert.That(_harness.PeerConnections.CurrentPublisher, Is.SameAs(publisher),
                "FAST reconnect must reuse the publisher.");

            var sentAfterDisconnect = _harness.Sfu.UpdateMuteStatesRequests.Skip(muteCountBeforeDisconnect).ToList();
            var videoUnmuted = sentAfterDisconnect.Any(request =>
                request.MuteStates.Any(state =>
                    state.TrackType == SfuTrackType.Video && state.Muted == false));
            Assert.That(videoUnmuted, Is.True,
                "FAST reconnect that reuses the publisher must send the resumed video mute state.");
        }

        private async Task When_mutation_disables_fast_to_rejoin_escalation_expect_rejoin_escalation_does_not_occur_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Session.EnableFastToRejoinEscalation = false;

            // Fail as many FAST attempts as R-14 does, then allow the next attempt to succeed
            _harness.Sfu.FailNextSocketConnects(RtcSession.CallRejoinMaxFastAttempts + 1);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.AdvanceSecondsAsync(15);

            var escalatedToRejoin = _harness.Sfu.JoinRequests
                .Skip(1)
                .Any(r => r.ReconnectDetails.Strategy == WebsocketReconnectStrategy.Rejoin);

            Assert.That(escalatedToRejoin, Is.False,
                "Mutation check: disabling EnableFastToRejoinEscalation must prevent FAST from escalating to REJOIN, " +
                "proving the R-14 escalation test fails when escalation is disabled.");
        }

        private async Task When_mutation_disables_join_timeout_expect_stalled_join_does_not_time_out_at_5_seconds_Async()
        {
            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            await _harness.Client.ConnectUserAsync(credentials);

            // Disable the join timeout and stall the SFU JoinResponse
            _harness.Session.SfuJoinTimeoutSeconds = 0;
            _harness.Sfu.StallNextJoinResponses(1);

            var joinTask = _harness.Client.JoinCallAsync(
                StreamCallType.Default,
                "call-mutation-timeout",
                new JoinCallOptions { Create = true });

            await _harness.AdvanceSecondsAsync(12);

            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(1),
                "Mutation check: disabling SfuJoinTimeoutSeconds must prevent the stalled join from timing out and retrying at 5s, " +
                "proving the R-17 timeout test fails when the join timeout is disabled.");
            Assert.That(joinTask.IsCompleted, Is.False,
                "Mutation check: without the join timeout, the stalled join remains incomplete after 12s.");

            await _harness.Session.StopAsync("Cleanup stalled mutation test");
        }

        private async Task When_joining_second_call_after_leaving_first_call_and_first_attempt_fails_expect_retries_and_joins_Async()
        {
            var firstCall = await _harness.ConnectAndJoinAsync("call-first");
            Assert.That(_harness.Sfu.CurrentSocket.IsConnected, Is.True,
                "SFU WebSocket must remain connected after JoinCallAsync completes.");

            await firstCall.LeaveAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Left));

            _harness.Sfu.FailNextSocketConnects(1);
            var secondCall = await _harness.Client.JoinCallAsync(
                StreamCallType.Default,
                "call-second",
                new JoinCallOptions { Create = true });

            Assert.That(secondCall.Id, Is.EqualTo("call-second"));
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined));
            Assert.That(_harness.Sfu.CurrentSocket.IsConnected, Is.True,
                "SFU WebSocket must remain connected on the second call after retry succeeds.");
        }

        private async Task When_leave_called_during_join_retry_delay_expect_no_further_join_attempt_and_state_left_Async()
        {
            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            await _harness.Client.ConnectUserAsync(credentials);

            // Hold the retry delay so the leave lands between the failed attempt and the next one
            _harness.Clock.AutoAdvanceShortDelays = false;
            _harness.Coordinator.FailNextJoinRequests(1, code: 500, unrecoverable: false, message: "Temporary outage");

            var joinTask = _harness.Client.JoinCallAsync(StreamCallType.Default, "call-retry-gap", new JoinCallOptions { Create = true });
            await _harness.SettleAsync(4);

            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(1),
                "R-20b: The first coordinator join must have failed before the leave.");
            Assert.That(_harness.Clock.RequestedDelays, Does.Contain(TimeSpan.FromMilliseconds(500)),
                "R-20b: Join must be waiting in the retry delay when the leave is requested.");
            Assert.That(joinTask.IsCompleted, Is.False,
                "R-20b: Join must still be pending during the retry delay.");

            await _harness.Session.StopAsync("User left during join retry delay");
            await _harness.AdvanceSecondsAsync(1);

            try
            {
                await joinTask;
                Assert.Fail("R-20b: Leaving during the join retry delay must cancel the join task.");
            }
            catch (OperationCanceledException)
            {
            }

            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(1),
                "R-20b: No further coordinator join may be sent after the leave.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(0),
                "R-20b: No SFU join may be sent after the leave.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Left),
                "R-20b: Leave during the join retry delay must end in Left and never resurrect the session.");
            Assert.That(_harness.Session.ActiveCall, Is.Null,
                "R-20b: Leave during the join retry delay must leave ActiveCall null.");
        }

        private async Task When_call_leave_async_called_during_join_retry_delay_expect_no_further_join_attempt_Async()
        {
            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            await _harness.Client.ConnectUserAsync(credentials);
            var call = await _harness.Client.GetCallAsync(StreamCallType.Default, "call-retry-gap");

            _harness.Clock.AutoAdvanceShortDelays = false;
            _harness.Coordinator.FailNextJoinRequests(1, code: 500, unrecoverable: false, message: "Temporary outage");

            var joinTask = _harness.Client.JoinCallAsync(StreamCallType.Default, "call-retry-gap", new JoinCallOptions { Create = true });
            await _harness.SettleAsync(4);

            Assert.That(_harness.Clock.RequestedDelays, Does.Contain(TimeSpan.FromMilliseconds(500)),
                "R-20c: Join must be waiting in the retry delay when the leave is requested.");
            Assert.That(_harness.Session.CallState, Is.Not.EqualTo(CallingState.Joining),
                "R-20c: Precondition: CallState is restored to its pre-join value during the retry delay.");
            Assert.That(_harness.Client.ActiveCall, Is.Null,
                "R-20c: Precondition: ActiveCall is not set yet during the retry delay.");

            await call.LeaveAsync();
            await _harness.AdvanceSecondsAsync(1);

            try
            {
                await joinTask;
                Assert.Fail("R-20c: IStreamCall.LeaveAsync during the join retry delay must cancel the join task.");
            }
            catch (OperationCanceledException)
            {
            }

            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(1),
                "R-20c: No further coordinator join may be sent after IStreamCall.LeaveAsync.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(0),
                "R-20c: No SFU join may be sent after IStreamCall.LeaveAsync.");
            Assert.That(_harness.Client.ActiveCall, Is.Null,
                "R-20c: IStreamCall.LeaveAsync during the join retry delay must leave ActiveCall null.");
        }

        private async Task When_fast_reconnect_after_participant_signal_lost_expect_no_leave_request_for_resumed_session_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var subscriber = _harness.PeerConnections.CurrentSubscriber;

            _harness.Sfu.NextIceRestartErrorCode = ErrorCode.ParticipantSignalLost;
            subscriber.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(IceRestartGraceElapsedSeconds);
            await _harness.SettleAsync(24);

            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(2),
                "R-08b: ParticipantSignalLost must trigger exactly one FAST reconnect.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "R-08b: ParticipantSignalLost must recover with Strategy = Fast.");
            Assert.That(_harness.Sfu.LeaveRequests.Any(r => r.SessionId == initialSessionId), Is.False,
                "R-08b: FAST recovery must not send LeaveCallRequest for the session it resumes.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-08b: FAST recovery must keep SessionId.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-08b: FAST recovery must return to Joined.");
        }

        private async Task When_fast_reconnect_after_sfu_error_expect_no_leave_request_for_resumed_session_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            await _harness.SettleAsync(24);

            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(2),
                "R-03b: SFU error with Fast strategy must trigger exactly one FAST reconnect.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "R-03b: SFU error with Fast strategy must recover with Strategy = Fast.");
            Assert.That(_harness.Sfu.LeaveRequests.Any(r => r.SessionId == initialSessionId), Is.False,
                "R-03b: Closing the replaced socket after FAST must not send LeaveCallRequest for the resumed session.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "R-03b: FAST recovery must keep SessionId.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "R-03b: FAST recovery must return to Joined.");
        }

        private async Task When_recovery_keeps_failing_while_network_reported_online_expect_bounded_rejoins_then_call_left_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var callEndedCount = 0;
            _harness.Client.CallLeft += (_, __) => callEndedCount++;
            var coordinatorJoinsBefore = _harness.Coordinator.JoinRequests.Count;

            // The network monitor keeps reporting online while every SFU connect fails (e.g. upstream outage)
            _harness.Sfu.FailNextSocketConnects(1000);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.AdvanceSecondsAsync(60);

            Assert.That(_harness.Coordinator.JoinRequests.Count - coordinatorJoinsBefore, Is.LessThanOrEqualTo(15),
                "S-12: Coordinator join requests during a 60 s outage must stay at 15 or fewer.");

            await _harness.AdvanceSecondsAsync(70);

            Assert.That(_harness.Coordinator.JoinRequests.Count - coordinatorJoinsBefore,
                Is.EqualTo(RtcSession.MaxRejoinAttemptsPerWindow),
                "Each REJOIN sends one coordinator join, and REJOIN must stop at the limit of 10 per 120 s.");
            AssertGaveUpAndLeft("Exceeding the rejoin attempt limit");
            Assert.That(callEndedCount, Is.EqualTo(1),
                "Giving up must raise CallEnded exactly once so the app learns the call is over.");
        }

        private async Task When_reconnect_timeout_elapses_expect_reconnecting_failed_then_call_left_Async()
        {
            const float timeoutSeconds = 20;
            RecreateHarness(new StreamClientConfig { ReconnectTimeoutSeconds = timeoutSeconds });
            await _harness.ConnectAndJoinAsync();
            var callEndedCount = 0;
            _harness.Client.CallLeft += (_, __) => callEndedCount++;
            DateTime? gaveUpAt = null;
            _harness.Session.CallStateChanged += (_, current) =>
            {
                if (current == CallingState.ReconnectingFailed)
                {
                    gaveUpAt = _harness.Clock.UtcNow;
                }
            };

            _harness.Sfu.FailNextSocketConnects(1000);
            var reconnectStart = _harness.Clock.UtcNow;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.AdvanceSecondsAsync(timeoutSeconds - 1);

            Assert.That(gaveUpAt, Is.Null,
                "Recovery must keep retrying until the configured reconnect timeout elapses.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True,
                "Recovery must still be running before the configured reconnect timeout elapses.");
            Assert.That(callEndedCount, Is.Zero,
                "CallEnded must not be raised before the configured reconnect timeout elapses.");

            await _harness.AdvanceSecondsAsync(10);

            AssertGaveUpAndLeft("Reaching the reconnect timeout");
            Assert.That(callEndedCount, Is.EqualTo(1),
                "Reaching the reconnect timeout must raise CallEnded exactly once.");
            var maxDelaySeconds = RtcSession.MaxReconnectRetryIntervalMs / 1000.0;
            Assert.That((gaveUpAt.Value - reconnectStart).TotalSeconds,
                Is.InRange(timeoutSeconds, timeoutSeconds + maxDelaySeconds + 0.5),
                "The timeout is checked before each attempt, so giving up happens at most one retry delay after it.");
        }

        private async Task When_joining_after_reconnect_gave_up_expect_fresh_join_without_reconnect_details_Async()
        {
            await _harness.ConnectAndJoinAsync("call-first");

            _harness.Coordinator.FailNextJoinRequests(1, code: 403, unrecoverable: true, message: "Call permanently forbidden");
            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync(16);

            AssertGaveUpAndLeft("An unrecoverable coordinator error during REJOIN");

            var sfuJoinsBefore = _harness.Sfu.JoinRequests.Count;
            await _harness.Client.JoinCallAsync(StreamCallType.Default, "call-second", new JoinCallOptions { Create = true });

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Joining another call after giving up must succeed.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(sfuJoinsBefore + 1),
                "Joining another call after giving up must send a single SFU join.");
            var reconnectDetails = _harness.Sfu.JoinRequests.Last().ReconnectDetails;
            Assert.That(reconnectDetails?.Strategy ?? WebsocketReconnectStrategy.Unspecified,
                Is.EqualTo(WebsocketReconnectStrategy.Unspecified),
                "A fresh join must not carry the REJOIN strategy of the abandoned recovery.");
            Assert.That(reconnectDetails?.ReconnectAttempt ?? 0u, Is.EqualTo(0u),
                "A fresh join must not carry the attempt count of the abandoned recovery.");
            Assert.That(reconnectDetails?.PreviousSessionId ?? string.Empty, Is.Empty,
                "A fresh join must not carry a previous session ID.");
        }

        private async Task When_network_flaps_expect_single_recovery_at_a_time_and_joined_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var callEndedCount = 0;
            _harness.Client.CallLeft += (_, __) => callEndedCount++;
            var sfuJoinsBefore = _harness.Sfu.JoinRequests.Count;
            const int flaps = 5;

            for (var i = 0; i < flaps; i++)
            {
                _harness.Network.SetOnline(false);
                await _harness.AdvanceSecondsAsync(1);
                _harness.Network.SetOnline(true);
                await _harness.SettleAsync(2);
            }

            await _harness.AdvanceSecondsAsync(10);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "S-13: A flapping network must end with the call Joined.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False,
                "S-13: No recovery may remain running after the network settles.");
            Assert.That(_harness.Sfu.JoinRequests.Count - sfuJoinsBefore, Is.InRange(1, flaps),
                "S-13: Each return online may start at most one recovery.");
            Assert.That(_harness.StateTransitions.Select(t => t.current), Has.No.Member(CallingState.ReconnectingFailed),
                "S-13: Short flaps must not give up the call.");
            Assert.That(callEndedCount, Is.Zero,
                "S-13: Short flaps must not end the call.");
        }

        private async Task When_network_drops_and_returns_during_reconnect_retry_delay_expect_recovery_continues_and_joined_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var callEndedCount = 0;
            _harness.Client.CallLeft += (_, __) => callEndedCount++;

            // Keep the retry delay pending so the network can change while the recovery waits
            _harness.Clock.AutoAdvanceShortDelays = false;
            _harness.Sfu.FailNextSocketConnects(1);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.IsReconnectInProgress, Is.True,
                "Precondition: recovery must be waiting to retry after the first failed attempt.");
            Assert.That(_harness.Clock.ScheduledDelayCount, Is.GreaterThan(0),
                "Precondition: the retry delay must still be pending.");

            _harness.Network.SetOnline(false);
            _harness.Network.SetOnline(true);
            _harness.Clock.AutoAdvanceShortDelays = true;
            await _harness.AdvanceSecondsAsync(5);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "S-13: A network drop and return during the retry delay must not leave the call Offline.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False,
                "S-13: No recovery may remain running after the call is Joined.");
            Assert.That(callEndedCount, Is.Zero,
                "S-13: A short network drop during recovery must not end the call.");
        }

        private async Task When_network_drops_and_returns_during_in_flight_rejoin_expect_recovery_continues_and_joined_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var callEndedCount = 0;
            _harness.Client.CallLeft += (_, __) => callEndedCount++;

            var joinGate = _harness.Coordinator.BlockNextJoinRequest();
            _harness.Coordinator.FailNextJoinRequests(1);
            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.IsReconnectInProgress, Is.True,
                "Precondition: the REJOIN coordinator request must still be in flight.");

            _harness.Network.SetOnline(false);
            _harness.Network.SetOnline(true);
            joinGate.SetResult(true);
            await _harness.AdvanceSecondsAsync(5);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "S-13: A network drop and return during an in-flight REJOIN must not leave the call Offline.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False,
                "S-13: No recovery may remain running after the call is Joined.");
            Assert.That(callEndedCount, Is.Zero,
                "S-13: A short network drop during recovery must not end the call.");
        }

        private async Task When_device_stays_offline_past_reconnect_timeout_expect_reconnecting_failed_then_call_left_Async()
        {
            const float timeoutSeconds = 20;
            RecreateHarness(new StreamClientConfig { ReconnectTimeoutSeconds = timeoutSeconds });
            await _harness.ConnectAndJoinAsync();
            var callEndedCount = 0;
            _harness.Client.CallLeft += (_, __) => callEndedCount++;
            var gaveUpAt = RecordGiveUpTime();

            var offlineAt = _harness.Clock.UtcNow;
            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(timeoutSeconds - 1);

            Assert.That(gaveUpAt(), Is.Null,
                "The call must not give up while offline before the configured reconnect timeout elapses.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                "The call must stay Offline before the configured reconnect timeout elapses.");
            Assert.That(callEndedCount, Is.Zero,
                "CallEnded must not be raised before the configured reconnect timeout elapses.");

            await _harness.AdvanceSecondsAsync(5);

            AssertGaveUpAndLeft("Staying offline past the reconnect timeout");
            Assert.That(callEndedCount, Is.EqualTo(1),
                "Staying offline past the reconnect timeout must raise CallEnded exactly once.");
            Assert.That((gaveUpAt().Value - offlineAt).TotalSeconds, Is.InRange(timeoutSeconds, timeoutSeconds + 1),
                "While offline, the call must give up within a second of the configured reconnect timeout.");
        }

        private async Task When_recovery_fails_then_device_goes_offline_expect_timeout_measured_from_connection_loss_Async()
        {
            const float timeoutSeconds = 20;
            RecreateHarness(new StreamClientConfig { ReconnectTimeoutSeconds = timeoutSeconds });
            await _harness.ConnectAndJoinAsync();
            var gaveUpAt = RecordGiveUpTime();

            _harness.Sfu.FailNextSocketConnects(1000);
            var connectionLostAt = _harness.Clock.UtcNow;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.AdvanceSecondsAsync(10);

            Assert.That(_harness.Session.IsReconnectInProgress, Is.True,
                "Precondition: recovery must still be retrying while the network is reported online.");

            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(6);

            Assert.That(_harness.Session.IsReconnectInProgress, Is.False,
                "Recovery must stop retrying while the device is offline.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                "The call must be Offline after recovery stops for a lost network.");
            Assert.That(gaveUpAt(), Is.Null,
                "The call must not give up before the configured reconnect timeout elapses.");

            await _harness.AdvanceSecondsAsync(10);

            AssertGaveUpAndLeft("Exceeding the reconnect timeout across reconnecting and offline time");
            Assert.That((gaveUpAt().Value - connectionLostAt).TotalSeconds, Is.InRange(timeoutSeconds, timeoutSeconds + 1),
                "The reconnect timeout must be measured from the connection loss, including time spent offline.");
        }

        private async Task When_call_recovers_between_two_offline_periods_expect_reconnect_timeout_restarts_Async()
        {
            const float timeoutSeconds = 20;
            RecreateHarness(new StreamClientConfig { ReconnectTimeoutSeconds = timeoutSeconds });
            await _harness.ConnectAndJoinAsync();
            var callEndedCount = 0;
            _harness.Client.CallLeft += (_, __) => callEndedCount++;

            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(15);
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Precondition: the call must recover after the first offline period.");

            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(15);

            Assert.That(_harness.StateTransitions.Select(t => t.current), Has.No.Member(CallingState.ReconnectingFailed),
                "Offline periods that are each shorter than the reconnect timeout must not give up the call.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                "The call must still be Offline during the second offline period.");

            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "The call must recover after the second offline period.");
            Assert.That(callEndedCount, Is.Zero,
                "Offline periods shorter than the reconnect timeout must not end the call.");
        }

        private async Task When_device_stays_offline_with_reconnect_timeout_zero_expect_call_kept_and_recovered_when_online_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var callEndedCount = 0;
            _harness.Client.CallLeft += (_, __) => callEndedCount++;

            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(60);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                "With a reconnect timeout of 0, the call must stay Offline during a long outage.");
            Assert.That(callEndedCount, Is.Zero,
                "With a reconnect timeout of 0, a long outage must not end the call.");

            var onlineAt = _harness.Clock.UtcNow;
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "S-12: The call must recover after the network returns.");
            Assert.That((_harness.Clock.UtcNow - onlineAt).TotalSeconds, Is.LessThanOrEqualTo(5),
                "S-12: The call must recover within 5 s of the network returning.");
        }

        public enum UnusablePeer
        {
            FailedPublisher, FailedSubscriber, ClosedPublisher, ClosedSubscriber,
            FailedPublisherIce, ClosedSubscriberIce, MissingPublisher, MissingSubscriber
        }

        private static readonly Array UnusablePeers = Enum.GetValues(typeof(UnusablePeer));

        private async Task When_short_outage_leaves_an_unusable_peer_expect_rejoin_Async(UnusablePeer peer)
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(1);

            // No failure callback: the online path must check both peers itself.
            switch (peer)
            {
                case UnusablePeer.FailedPublisher:
                    before.Publisher.MutableConnectionState = RTCPeerConnectionState.Failed;
                    break;
                case UnusablePeer.FailedSubscriber:
                    before.Subscriber.MutableConnectionState = RTCPeerConnectionState.Failed;
                    break;
                case UnusablePeer.ClosedPublisher:
                    before.Publisher.MutableConnectionState = RTCPeerConnectionState.Closed;
                    break;
                case UnusablePeer.ClosedSubscriber:
                    before.Subscriber.MutableConnectionState = RTCPeerConnectionState.Closed;
                    break;
                case UnusablePeer.FailedPublisherIce:
                    before.Publisher.MutableIceConnectionState = RTCIceConnectionState.Failed;
                    break;
                case UnusablePeer.ClosedSubscriberIce:
                    before.Subscriber.MutableIceConnectionState = RTCIceConnectionState.Closed;
                    break;
                case UnusablePeer.MissingPublisher:
                case UnusablePeer.MissingSubscriber:
                    // Use the session's teardown to detach all handlers as well as clear the reference.
                    var method = peer == UnusablePeer.MissingPublisher ? "DisposePublisher" : "DisposeSubscriber";
                    typeof(RtcSession).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(_harness.Session, null);
                    break;
            }

            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();
            AssertRejoined(before);
        }

        private async Task When_both_peers_are_disconnected_expect_fast_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            _harness.Network.SetOnline(false);
            before.Publisher.MutableConnectionState = before.Subscriber.MutableConnectionState = RTCPeerConnectionState.Disconnected;
            before.Publisher.MutableIceConnectionState = before.Subscriber.MutableIceConnectionState = RTCIceConnectionState.Disconnected;
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();
            AssertFast(before);
        }

        private async Task When_peer_fails_after_fast_selection_expect_no_fast_join_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            before.Publisher.CreateOfferHook = () => before.Subscriber.MutableConnectionState = RTCPeerConnectionState.Failed;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            Assert.That(before.Subscriber.ConnectionState, Is.EqualTo(RTCPeerConnectionState.Failed),
                "The subscriber must fail during offer creation, after FAST selection but before ConnectAsync.");
            AssertRejoined(before);
        }

        private async Task When_ice_fails_then_recovers_during_fast_expect_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            var negotiation = await BlockFastPublisherAsync(before);
            before.Subscriber.SimulateIceState(RTCIceConnectionState.Failed);
            before.Subscriber.SimulateIceState(RTCIceConnectionState.Connected);
            negotiation.SetResult(true);
            await _harness.SettleAsync();
            AssertRejoined(before, afterFast: true);
        }

        private async Task When_fast_join_is_rejected_with_rejoin_strategy_expect_immediate_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            // SfuFull rejects ConnectAsync directly instead of raising the general SFU error event.
            _harness.Sfu.RejectNextJoinsWithSfuError(1, ErrorCode.SfuFull, WebsocketReconnectStrategy.Rejoin);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            AssertRejoined(before, afterFast: true);
        }

        private async Task When_rejoin_then_fast_arrive_during_fast_join_expect_rejoin_then_independent_fast_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            await StartStalledFastAsync();
            _harness.Sfu.SendError(ErrorCode.PublishTrackNotFound, WebsocketReconnectStrategy.Rejoin);
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            // No JoinResponse: the explicit REJOIN must wake FAST before the join timeout.
            await _harness.SettleAsync();
            AssertRejoined(before, afterFast: true);

            var recovered = new Media(_harness);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            AssertFast(recovered);
        }

        private async Task When_publish_track_not_found_during_fast_publisher_negotiation_expect_rejoin_Async()
        {
            var before = await JoinNegotiatedAsync();
            var negotiation = await BlockFastPublisherAsync(before);
            _harness.Sfu.SendError(ErrorCode.PublishTrackNotFound, WebsocketReconnectStrategy.Rejoin);
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            _harness.Tick();
            negotiation.SetResult(true);
            await _harness.SettleAsync();
            AssertRejoined(before, afterFast: true);
        }

        private async Task When_rejoin_precedes_fast_socket_disconnect_expect_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            var negotiation = await BlockFastPublisherAsync(before);
            _harness.Sfu.SendError(ErrorCode.PublishTrackNotFound, WebsocketReconnectStrategy.Rejoin);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            // Both are pending in the same Update; the socket processes the disconnect first.
            _harness.Tick();
            negotiation.SetResult(true);
            await _harness.SettleAsync();
            AssertRejoined(before, afterFast: true);
        }

        private async Task When_offline_interrupts_mandatory_recovery_expect_rejoin_on_return_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            var negotiation = await BlockFastPublisherAsync(before);
            _harness.Sfu.SendError(ErrorCode.PublishTrackNotFound, WebsocketReconnectStrategy.Rejoin);
            _harness.Tick();
            _harness.Network.SetOnline(false);
            negotiation.SetResult(true);
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                "An interrupted FAST must not restore Joined while offline.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False, "Offline must release the recovery guard.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(2), "REJOIN must wait for the network.");
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();
            AssertRejoined(before, afterFast: true);
        }

        private async Task When_leaving_with_pending_rejoin_expect_no_resurrection_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            var negotiation = await BlockFastPublisherAsync(before);
            _harness.Sfu.SendError(ErrorCode.PublishTrackNotFound, WebsocketReconnectStrategy.Rejoin);
            _harness.Tick();
            await _harness.Session.StopAsync("Leave during FAST");
            negotiation.SetResult(true);
            await _harness.AdvanceSecondsAsync(6);
            AssertLeftDuringFast(before);
        }

        private async Task When_go_away_during_fast_expect_migrate_from_draining_edge_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            var negotiation = await BlockFastPublisherAsync(before);
            _harness.Sfu.SendGoAway();
            _harness.Tick();
            negotiation.SetResult(true);
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "GoAway must supersede FAST and wait for migration confirmation.");
            Assert.That(_harness.Coordinator.JoinRequests.Last().MigratingFrom, Is.EqualTo("sfu-a"),
                "The coordinator must exclude the draining edge.");
            Assert.That(before.Publisher.IsDisposed || before.Subscriber.IsDisposed, Is.False,
                "Migration keeps old media alive until confirmation.");
            _harness.Sfu.SendParticipantMigrationComplete();
            await _harness.SettleAsync();

            AssertStrategies(before, WebsocketReconnectStrategy.Fast, WebsocketReconnectStrategy.Migrate);
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-b"), "Migration must move to the replacement edge.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(before.SessionId), "Migration keeps the session.");
            Assert.That(_harness.Sfu.JoinRequests.Last().SessionId, Is.EqualTo(before.SessionId),
                "MIGRATE must send the same session ID to the replacement SFU.");
            AssertFreshPeers(before);
        }

        private async Task When_offline_interrupts_go_away_during_fast_expect_rejoin_away_from_draining_edge_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            var negotiation = await BlockFastPublisherAsync(before);
            _harness.Sfu.SendGoAway();
            _harness.Tick();
            _harness.Network.SetOnline(false);
            negotiation.SetResult(true);
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline), "Recovery must wait for the network.");

            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();
            AssertRejoined(before, afterFast: true);
            Assert.That(_harness.Coordinator.JoinRequests.Last().MigratingFrom, Is.EqualTo("sfu-a"),
                "REJOIN must still exclude the edge that sent GoAway before the outage.");
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-b"), "Recovery must leave the draining edge.");
        }

        private async Task When_negotiated_subscriber_gets_offer_within_five_seconds_expect_fast_Async()
        {
            var before = await JoinNegotiatedAsync();
            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(2);
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(4.9);
            AssertWaitingForOffer(before);
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            AssertNegotiated(before, 2);
            AssertFast(before);
        }

        private async Task When_offer_follows_fast_join_response_in_same_drain_expect_negotiation_awaited_Async()
        {
            var before = await JoinNegotiatedAsync();
            await StartStalledFastAsync();
            var gate = before.Subscriber.RemoteDescriptionGate = new TaskCompletionSource<bool>();
            _harness.Sfu.ReleaseStalledJoinResponse();
            _harness.Sfu.SendSubscriberOffer();
            _harness.Tick();
            await _harness.AdvanceSecondsAsync(5.1);
            Assert.That(before.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(2),
                "The offer immediately behind JoinResponse must reach the reused subscriber.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True,
                "Receipt cancels the five-second deadline, but negotiation must still finish.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(1), "No answer before SDP succeeds.");
            gate.SetResult(true);
            await _harness.SettleAsync();
            AssertNegotiated(before, 2);
            AssertFast(before);
        }

        private async Task When_no_offer_five_seconds_after_fast_join_expect_reconnecting_then_rejoin_Async()
        {
            var before = await JoinNegotiatedAsync();
            _harness.Clock.AutoAdvanceShortDelays = false;
            await StartStalledFastAsync();
            var lateOffer = CaptureSocketHandler<SubscriberOffer>(nameof(SfuWebSocket.SubscriberOffer));
            await _harness.AdvanceSecondsAsync(3);
            _harness.Sfu.ReleaseStalledJoinResponse();
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(4.99);
            AssertWaitingForOffer(before);

            // Hold retry backoff to observe the failure before REJOIN can restore Joined.
            await _harness.AdvanceSecondsAsync(0.01);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Reconnecting),
                "The five-second offer budget starts after JoinResponse, not before ConnectAsync.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True, "The same recovery loop must own the fallback.");
            lateOffer(new SubscriberOffer { Sdp = "late" });
            await _harness.AdvanceSecondsAsync(1);

            AssertRejoined(before, afterFast: true);
            Assert.That(before.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(1), "A late offer cannot revive expired FAST.");
            Assert.That(_harness.PeerConnections.CurrentSubscriber.SetRemoteDescriptionCount, Is.Zero,
                "A late offer must not transfer to the replacement subscriber.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(1), "No answer may be sent for the late offer.");
        }

        private async Task When_slow_fast_join_gets_offer_within_five_seconds_after_join_expect_fast_Async()
        {
            var before = await JoinNegotiatedAsync();
            _harness.Session.SfuJoinTimeoutSeconds = 10;
            await StartStalledFastAsync();
            await _harness.AdvanceSecondsAsync(6);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "A raised join timeout must not be cut short by the offer timer before JoinResponse.");
            _harness.Sfu.ReleaseStalledJoinResponse();
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(2);
            AssertWaitingForOffer(before);
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            AssertNegotiated(before, 2);
            AssertFast(before);
        }

        private async Task When_negotiated_fast_join_times_out_expect_fast_retry_before_rejoin_Async()
        {
            var before = await JoinNegotiatedAsync();
            _harness.Sfu.StallNextJoinResponses(1);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            // Advance past the 5s SFU join timeout and retry backoff.
            await _harness.AdvanceSecondsAsync(_harness.Session.SfuJoinTimeoutSeconds + 1);
            AssertStrategies(before, WebsocketReconnectStrategy.Fast, WebsocketReconnectStrategy.Fast);
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True,
                "The retried FAST attempt must still await the subscriber offer.");
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();

            AssertStrategies(before, WebsocketReconnectStrategy.Fast, WebsocketReconnectStrategy.Fast);
            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(before.CoordinatorJoins),
                "A single join timeout must retry FAST without requesting REJOIN credentials.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(before.SessionId),
                "Retried FAST must keep the existing session ID.");
            Assert.That(_harness.Session.Publisher, Is.SameAs(before.Publisher), "Retried FAST must reuse the publisher.");
            Assert.That(_harness.Session.Subscriber, Is.SameAs(before.Subscriber), "Retried FAST must reuse the subscriber.");
            Assert.That(before.Publisher.RestartIceCount, Is.EqualTo(1), "Restart publisher ICE once after the successful join.");
            AssertNegotiated(before, 2);
            AssertRecovered();
        }

        private async Task When_old_socket_dispatches_offer_and_error_expect_fast_still_waits_for_current_offer_Async()
        {
            var before = await JoinNegotiatedAsync();
            var oldSocket = CurrentSfuWebSocket;
            var oldOffer = CaptureSocketHandler<SubscriberOffer>(nameof(SfuWebSocket.SubscriberOffer));
            var oldError = CaptureSocketHandler<SfuErrorEvent>(nameof(SfuWebSocket.Error));
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            Assert.That(CurrentSfuWebSocket, Is.Not.SameAs(oldSocket), "FAST must have replaced the dropped socket.");
            // Invoke callbacks captured before unsubscribe, not events on a now-empty invocation list.
            oldOffer(new SubscriberOffer { Sdp = "stale" });
            oldError(new SfuErrorEvent
            {
                Error_ = new StreamVideo.v1.Sfu.Models.Error { Code = ErrorCode.PublishTrackNotFound },
                ReconnectStrategy = WebsocketReconnectStrategy.Rejoin
            });
            await _harness.SettleAsync();
            AssertWaitingForOffer(before);
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            AssertNegotiated(before, 2);
            AssertFast(before);
        }

        private async Task When_fast_reuses_healthy_socket_expect_no_subscriber_offer_wait_Async()
        {
            var before = await JoinNegotiatedAsync();
            var socket = CurrentSfuWebSocket;
            _harness.Session.QueuePendingReconnectRequest(WebsocketReconnectStrategy.Fast, "Reuse healthy signaling");
            await _harness.SettleAsync();
            Assert.That(CurrentSfuWebSocket, Is.SameAs(socket), "Healthy signaling must not be replaced.");
            AssertNegotiated(before, 1);
            AssertFast(before, reusedSocket: true);
        }

        private async Task When_first_subscriber_offer_arrives_during_fast_expect_negotiation_awaited_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            Assert.That(before.Subscriber.HasReceivedRemoteDescription, Is.False, "An initial local offer is not negotiation.");
            var publisher = await BlockFastPublisherAsync(before);
            var gate = before.Subscriber.RemoteDescriptionGate = new TaskCompletionSource<bool>();
            _harness.Sfu.SendSubscriberOffer();
            _harness.Tick();
            publisher.SetResult(true);
            await _harness.SettleAsync();
            Assert.That(before.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(1), "The optional offer must be in flight.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True, "An optional offer must be awaited once received.");
            gate.SetResult(true);
            await _harness.SettleAsync();
            AssertNegotiated(before, 1);
            AssertFast(before);
        }

        private async Task When_first_join_send_answer_times_out_expect_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            var answer = _harness.Sfu.StallNextSendAnswer();
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            AssertNegotiated(before, 1);
            AssertStrategies(before);

            await _harness.AdvanceSecondsAsync(_harness.Session.SfuRpcTimeoutSeconds - 0.5);
            Assert.That(answer.Task.IsCompleted, Is.False, "Do not abandon an answer before its deadline.");
            AssertStrategies(before);
            await _harness.AdvanceSecondsAsync(1);
            Assert.That(answer.Task.IsCanceled, Is.True, "The RPC deadline must cancel the original request.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(1), "Never retry an ambiguous answer timeout.");
            AssertRejoined(before);

            var replacement = new Media(_harness);
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            AssertNegotiated(replacement, 1);
            AssertStrategies(replacement);
        }

        private async Task When_first_join_send_answer_exhausts_rpc_retries_expect_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            _harness.Sfu.RetryableAnswerErrorsLeft = RtcSession.SfuRpcMaxAttempts;
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();

            Assert.That(_harness.Sfu.SendAnswerRequests.Count(r => r.SessionId == before.SessionId),
                Is.EqualTo(RtcSession.SfuRpcMaxAttempts), "Exhaust retryable errors on the original session.");
            Assert.That(before.Subscriber.SetLocalDescriptionCount, Is.EqualTo(1), "Retry only the RPC.");
            AssertRejoined(before);
        }

        private async Task When_first_subscriber_negotiation_fails_while_joining_expect_rejoin_after_joined_Async()
        {
            Media before = default;
            _harness.PeerConnections.PublisherInitTracksHook = () => before = FailFirstOffer();
            await _harness.ConnectAndJoinAsync();

            Assert.That(before.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(1), "Fail the offer during publisher setup.");
            Assert.That(_harness.StateTransitions, Does.Contain((CallingState.Joined, CallingState.Reconnecting)),
                "The first join must finish before recovery starts.");
            AssertRejoined(before);
        }

        private async Task When_first_answer_succeeds_after_an_early_failure_expect_no_rejoin_Async()
        {
            Media before = default;
            _harness.PeerConnections.PublisherInitTracksHook = () =>
            {
                before = FailFirstOffer();
                before.Subscriber.RemoteDescriptionGate = null;
                CaptureSocketHandler<SubscriberOffer>(nameof(SfuWebSocket.SubscriberOffer))(new SubscriberOffer());
            };
            await _harness.ConnectAndJoinAsync();

            Assert.That(before.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(2), "Both offers must reach the same peer.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(1), "Only the second offer should be answered.");
            AssertStrategies(before);
            AssertRecovered();
        }

        private async Task When_fast_is_queued_before_first_offer_fails_expect_one_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Session.QueuePendingReconnectRequest(WebsocketReconnectStrategy.Fast, "Signal lost");
            var before = FailFirstOffer();
            await _harness.SettleAsync();

            AssertRejoined(before);
        }

        private async Task When_new_subscriber_fails_during_rejoin_expect_another_rejoin_after_guard_releases_Async()
        {
            var first = await JoinNegotiatedAsync();
            Media second = default;
            _harness.PeerConnections.PublisherInitTracksHook = () => second = FailFirstOffer();
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync();

            AssertStrategies(first, WebsocketReconnectStrategy.Rejoin, WebsocketReconnectStrategy.Rejoin);
            AssertRejoined(second);
        }

        private Media FailFirstOffer()
        {
            _harness.PeerConnections.PublisherInitTracksHook = null;
            var before = new Media(_harness);
            var gate = before.Subscriber.RemoteDescriptionGate = new TaskCompletionSource<bool>();
            gate.SetException(new InvalidOperationException("Failed to apply the first offer"));
            CaptureSocketHandler<SubscriberOffer>(nameof(SfuWebSocket.SubscriberOffer))(new SubscriberOffer());
            return before;
        }

        private async Task When_leaving_during_first_subscriber_answer_expect_no_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            var answer = _harness.Sfu.StallNextSendAnswer();
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            AssertNegotiated(before, 1);

            await _harness.Session.StopAsync("Leave during first answer");
            await _harness.SettleAsync();
            Assert.That(answer.Task.IsCanceled, Is.True, "Leave must cancel the outstanding answer.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Left), "Leave must win over recovery.");
            AssertStrategies(before);
        }

        private async Task When_fast_send_answer_exhausts_rpc_retries_expect_rejoin_Async()
        {
            var before = await JoinNegotiatedAsync();
            _harness.Sfu.RetryableAnswerErrorsLeft = RtcSession.SfuRpcMaxAttempts;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();

            var retries = _harness.Sfu.SendAnswerRequests.Skip(1).ToArray();
            Assert.That(retries.Length, Is.EqualTo(RtcSession.SfuRpcMaxAttempts), "SendAnswer must exhaust the RPC retry policy.");
            Assert.That(retries.All(r => r.SessionId == before.SessionId), Is.True, "All retries target the FAST session.");
            Assert.That(before.Subscriber.SetLocalDescriptionCount, Is.EqualTo(2), "Retry the RPC, not the SDP negotiation.");
            AssertRejoined(before, afterFast: true);
        }

        private async Task When_in_call_send_answer_fails_expect_next_disconnect_to_restart_subscriber_ice_Async()
        {
            var before = await JoinNegotiatedAsync();
            await before.Subscriber.RestartIce();
            _harness.Sfu.RetryableAnswerErrorsLeft = RtcSession.SfuRpcMaxAttempts;
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(1 + RtcSession.SfuRpcMaxAttempts),
                "The in-call answer must exhaust its retries.");
            Assert.That(_harness.Session.Subscriber, Is.SameAs(before.Subscriber), "Normal renegotiation keeps the peer.");
            AssertRecovered();

            before.Subscriber.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(IceRestartGraceElapsedSeconds);
            Assert.That(_harness.Sfu.IceRestartRequests.Count, Is.EqualTo(2),
                "A failed answer must not suppress the next automatic ICE restart.");
        }

        private async Task When_offline_cancels_send_answer_retry_expect_subscriber_ice_restart_released_Async()
        {
            var before = await JoinNegotiatedAsync();
            await before.Subscriber.RestartIce();
            _harness.Clock.AutoAdvanceShortDelays = false;
            _harness.Sfu.RetryableAnswerErrorsLeft = 1;
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            Assert.That(before.Subscriber.IceRestartPending, Is.True, "Keep the restart pending during answer retries.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(2), "The first retry must still be pending.");

            _harness.Network.SetOnline(false);
            await _harness.SettleAsync();
            Assert.That(before.Subscriber.IceRestartPending, Is.False, "Cancellation must release the reusable peer.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(2), "Never retry on the cancelled socket.");
        }

        private async Task When_leaving_during_fast_offer_wait_expect_immediate_cancellation_Async()
        {
            var before = await JoinNegotiatedAsync();
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            AssertWaitingForOffer(before);
            await _harness.Session.StopAsync("Leave during offer wait");
            await _harness.SettleAsync();
            AssertLeftDuringFast(before);
            Assert.That(_harness.Clock.ScheduledDelayCount, Is.Zero, "Leave must cancel the offer timer without advancing time.");
        }

        private async Task When_leaving_during_fast_negotiation_expect_immediate_cancellation_Async()
        {
            var before = await JoinNegotiatedAsync();
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            var gate = before.Subscriber.RemoteDescriptionGate = new TaskCompletionSource<bool>();
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            Assert.That(before.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(2), "Negotiation must have started before leave.");
            await _harness.Session.StopAsync("Leave during negotiation");
            await _harness.SettleAsync();
            Assert.That(gate.Task.IsCanceled, Is.True, "Leave must cancel the in-flight subscriber operation.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(1), "Never answer the cancelled offer.");
            AssertLeftDuringFast(before);
        }

        private async Task When_second_outage_interrupts_rejoined_subscriber_negotiation_expect_another_rejoin_Async()
        {
            var first = await JoinNegotiatedAsync();
            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(_harness.Sfu.FastReconnectDeadlineSeconds + 1);
            first.Publisher.SimulateConnectionState(RTCPeerConnectionState.Failed);
            first.Subscriber.SimulateConnectionState(RTCPeerConnectionState.Failed);
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();
            AssertRejoined(first);

            var second = new Media(_harness);
            var gate = second.Subscriber.RemoteDescriptionGate = new TaskCompletionSource<bool>();
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            Assert.That(second.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(1), "The second subscriber must be negotiating.");
            Assert.That(second.Subscriber.HasReceivedRemoteDescription, Is.False, "A pending remote SDP is not applied yet.");
            _harness.Network.SetOnline(false);
            second.Subscriber.SimulateConnectionState(RTCPeerConnectionState.Failed);
            await _harness.AdvanceSecondsAsync(1);
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();
            AssertRejoined(second);

            // A native operation may complete after its peer has been replaced.
            gate.TrySetResult(true);
            await _harness.SettleAsync();
            Assert.That(second.Subscriber.SetLocalDescriptionCount, Is.Zero, "Do not finish SDP on the failed peer.");
            Assert.That(_harness.PeerConnections.CurrentSubscriber.SetLocalDescriptionCount, Is.Zero,
                "Do not finish the interrupted negotiation on the replacement peer.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(1), "Only the first negotiation should have answered.");
            var third = new Media(_harness);
            Assert.That(third.SessionId, Is.Not.EqualTo(first.SessionId), "The third session must also differ from the first.");
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            AssertNegotiated(third, 1);
            AssertRecovered();
        }

        private async Task<Media> JoinNegotiatedAsync()
        {
            await _harness.ConnectAndJoinAsync();
            var before = new Media(_harness);
            _harness.Sfu.SendSubscriberOffer();
            await _harness.SettleAsync();
            AssertNegotiated(before, 1);
            return before;
        }

        private void AssertNegotiated(Media media, int count)
        {
            Assert.That(media.Subscriber.HasReceivedRemoteDescription, Is.True, "A successful remote SDP must mark this subscriber.");
            Assert.That(media.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(count), "Apply each offer once.");
            Assert.That(media.Subscriber.SetLocalDescriptionCount, Is.EqualTo(count), "Apply one local answer per offer.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count(r => r.SessionId == media.SessionId), Is.EqualTo(count),
                "Submit each answer with the negotiated session ID.");
        }

        private void AssertWaitingForOffer(Media before)
        {
            AssertStrategies(before, WebsocketReconnectStrategy.Fast);
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True, "A previously negotiated subscriber must await its offer.");
            Assert.That(before.Subscriber.SetRemoteDescriptionCount, Is.EqualTo(1), "No current FAST offer has been applied yet.");
            Assert.That(_harness.Sfu.SendAnswerRequests.Count, Is.EqualTo(1), "Only the initial offer has been answered.");
        }

        private async Task StartStalledFastAsync()
        {
            _harness.Sfu.StallNextJoinResponses();
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy, Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "The stalled request must be a FAST join.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining), "FAST must still await JoinResponse.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True, "FAST must own the recovery guard.");
        }

        private async Task<TaskCompletionSource<bool>> BlockFastPublisherAsync(Media before)
        {
            var negotiation = new TaskCompletionSource<bool>();
            before.Publisher.RestartIceTask = negotiation.Task;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            AssertStrategies(before, WebsocketReconnectStrategy.Fast);
            Assert.That(before.Publisher.RestartIceCount, Is.EqualTo(1), "FAST must have entered publisher ICE restart.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True, "FAST must await the publisher negotiation.");
            return negotiation;
        }

        private SfuWebSocket CurrentSfuWebSocket => (SfuWebSocket)typeof(RtcSession)
            .GetField("_sfuWebSocket", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_harness.Session);

        private Action<T> CaptureSocketHandler<T>(string eventName) => (Action<T>)typeof(SfuWebSocket)
            .GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(CurrentSfuWebSocket);

        private readonly struct Media
        {
            public readonly string SessionId;
            public readonly FakePublisherPeerConnection Publisher;
            public readonly FakeSubscriberPeerConnection Subscriber;
            public readonly int SfuJoins;
            public readonly int CoordinatorJoins;
            public readonly int Generation;

            public Media(RtcSessionRecoveryHarness harness)
            {
                SessionId = harness.Session.SessionId.ToString();
                Publisher = harness.PeerConnections.CurrentPublisher;
                Subscriber = harness.PeerConnections.CurrentSubscriber;
                SfuJoins = harness.Sfu.JoinRequests.Count;
                CoordinatorJoins = harness.Coordinator.JoinRequests.Count;
                Generation = harness.PeerConnections.CreatedPublishers.Count;
            }
        }

        private void AssertStrategies(Media before, params WebsocketReconnectStrategy[] expected)
        {
            var joins = _harness.Sfu.JoinRequests.Skip(before.SfuJoins).ToArray();
            Assert.That(joins.Select(j => j.ReconnectDetails.Strategy), Is.EqualTo(expected),
                "Only the expected strategies may reach the SFU, in order.");
            foreach (var join in joins.Where(j => j.ReconnectDetails.Strategy == WebsocketReconnectStrategy.Fast))
            {
                Assert.That(join.SessionId, Is.EqualTo(before.SessionId), "FAST must send the existing session ID.");
            }
        }

        private void AssertFast(Media before, bool reusedSocket = false)
        {
            if (reusedSocket)
            {
                AssertStrategies(before);
            }
            else
            {
                AssertStrategies(before, WebsocketReconnectStrategy.Fast);
            }
            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(before.CoordinatorJoins),
                "FAST must not request new credentials.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(before.SessionId), "FAST must keep the session ID.");
            Assert.That(_harness.Session.Publisher, Is.SameAs(before.Publisher), "FAST must reuse the publisher.");
            Assert.That(_harness.Session.Subscriber, Is.SameAs(before.Subscriber), "FAST must reuse the subscriber.");
            Assert.That(_harness.PeerConnections.CreatedPublishers.Count, Is.EqualTo(before.Generation),
                "FAST must not allocate an extra publisher.");
            Assert.That(_harness.PeerConnections.CreatedSubscribers.Count, Is.EqualTo(before.Generation),
                "FAST must not allocate an extra subscriber.");
            Assert.That(before.Publisher.DisposeCount, Is.Zero, "FAST must not dispose the publisher.");
            Assert.That(before.Subscriber.DisposeCount, Is.Zero, "FAST must not dispose the subscriber.");
            Assert.That(before.Publisher.RestartIceCount, Is.EqualTo(1), "FAST must restart publisher ICE once.");
            Assert.That(before.Subscriber.RestartIceCount, Is.Zero, "The SFU controls subscriber ICE during FAST.");
            AssertRecovered();
        }

        private void AssertRejoined(Media before, bool afterFast = false)
        {
            if (afterFast)
            {
                AssertStrategies(before, WebsocketReconnectStrategy.Fast, WebsocketReconnectStrategy.Rejoin);
            }
            else
            {
                AssertStrategies(before, WebsocketReconnectStrategy.Rejoin);
            }
            var join = _harness.Sfu.JoinRequests.Last();
            Assert.That(join.ReconnectDetails.PreviousSessionId, Is.EqualTo(before.SessionId),
                "REJOIN must reference the last joined session.");
            Assert.That(join.SessionId, Is.Not.Empty.And.Not.EqualTo(before.SessionId), "REJOIN must send a new session ID.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(join.SessionId),
                "The active session must match the successful REJOIN.");
            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(before.CoordinatorJoins + 1),
                "The replacement needs exactly one new coordinator join.");
            AssertFreshPeers(before);
        }

        private void AssertFreshPeers(Media before)
        {
            var peers = _harness.PeerConnections;
            Assert.That(peers.CreatedPublishers.Count, Is.EqualTo(before.Generation + 1), "Create just one new publisher.");
            Assert.That(peers.CreatedSubscribers.Count, Is.EqualTo(before.Generation + 1), "Create just one new subscriber.");
            Assert.That(before.Publisher.DisposeCount, Is.EqualTo(1), "Dispose the old publisher exactly once.");
            Assert.That(before.Subscriber.DisposeCount, Is.EqualTo(1), "Dispose the old subscriber exactly once.");
            Assert.That(_harness.Session.Publisher, Is.Not.SameAs(before.Publisher).And.SameAs(peers.CurrentPublisher),
                "The active publisher must be the newly created instance.");
            Assert.That(_harness.Session.Subscriber, Is.Not.SameAs(before.Subscriber).And.SameAs(peers.CurrentSubscriber),
                "The active subscriber must be the newly created instance.");
            Assert.That(peers.CurrentPublisher.InitTracksCount, Is.EqualTo(1), "Initialize the replacement publisher exactly once.");
            Assert.That(peers.CurrentPublisher.IsDisposed || peers.CurrentSubscriber.IsDisposed, Is.False,
                "Replacement peers must remain live.");
            AssertRecovered();
        }

        private void AssertRecovered()
        {
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined), "Recovery must finish Joined.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False, "Recovery must release its guard.");
        }

        private void AssertLeftDuringFast(Media before)
        {
            AssertStrategies(before, WebsocketReconnectStrategy.Fast);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Left), "Leave must stay final.");
            Assert.That(_harness.Session.ActiveCall, Is.Null, "Leave must clear the active call.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False, "Leave must unblock FAST.");
            Assert.That(before.Publisher.DisposeCount, Is.EqualTo(1), "Leave must dispose the publisher once.");
            Assert.That(before.Subscriber.DisposeCount, Is.EqualTo(1), "Leave must dispose the subscriber once.");
        }

        private Func<DateTime?> RecordGiveUpTime()
        {
            DateTime? gaveUpAt = null;
            _harness.Session.CallStateChanged += (_, current) =>
            {
                if (current == CallingState.ReconnectingFailed && gaveUpAt == null)
                {
                    gaveUpAt = _harness.Clock.UtcNow;
                }
            };
            return () => gaveUpAt;
        }

        private void AssertGaveUpAndLeft(string cause)
        {
            var states = _harness.StateTransitions.Select(t => t.current).ToList();
            var failedIndex = states.LastIndexOf(CallingState.ReconnectingFailed);
            Assert.That(failedIndex, Is.GreaterThanOrEqualTo(0),
                $"{cause} must transition CallState to ReconnectingFailed.");
            Assert.That(states.Skip(failedIndex + 1), Is.EqualTo(new[] { CallingState.Leaving, CallingState.Left }),
                $"{cause} must leave the call right after ReconnectingFailed.");
            Assert.That(_harness.Session.ActiveCall, Is.Null,
                $"{cause} must clear ActiveCall.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False,
                $"{cause} must release the reconnect guard.");
        }

        private const double IceRestartGraceElapsedSeconds = PeerConnectionBase.IceRestartDelaySeconds + 0.5;

        private float _savedTimeScale;
        private bool _savedIgnoreFailingMessages;
        private RtcSessionRecoveryHarness _harness;
    }
}
#endif
