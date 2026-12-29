#!/usr/bin/env bash
# End-to-end smoke test for the whole stack (used by CI).
#
# Expects the stack from docker-compose.yml to be running with SHORT
# recovery timings, e.g. in .env:
#   WORKER_LEASE_SECONDS=20
#   WORKER_RETRY_BASE_DELAY_SECONDS=1
#   RECOVERY_INTERVAL_SECONDS=3
#   RECOVERY_PENDING_TIMEOUT_SECONDS=15
#
# Scenarios:
#   1. Normal campaign to all employees completes, nothing is lost.
#   2. Jobs lost on the broker + workers that died while holding a
#      delivery: the campaign still completes (recovery service).
#   3. A duplicate job never touches a delivery that is in progress or
#      already finished (no double send).
#   4. A malformed message is parked in the dead queue, not dropped.
#   5. Employee side: a sent notification shows up in the employee's
#      inbox, can be read and acknowledged, the admin statistics follow,
#      and nobody can touch another person's notifications.

set -euo pipefail

cd "$(dirname "$0")/.."

# shellcheck disable=SC1091
set -a; source .env; set +a

API="http://localhost:${API_PORT:-5050}"
RABBIT_UI="http://localhost:${RABBITMQ_UI_PORT:-15672}"
ADMIN_EMAIL="admin@company.example"
TOKEN=""

# Annotations go to stderr so they are not swallowed when a helper runs
# inside $(...). GitHub reads workflow commands from both streams.
note() { echo "::notice title=smoke-test::$*" >&2; }

fail() {
    local logs
    logs="$(docker compose logs --no-color --tail=25 campaign-api notification-worker 2>&1 | tail -n 40 || true)"
    # GitHub annotations are single-line: encode line breaks.
    logs="${logs//'%'/'%25'}"
    logs="${logs//$'\r'/}"
    logs="${logs//$'\n'/'%0A'}"
    echo "::error title=smoke-test::$*%0A--- last log lines ---%0A${logs}" >&2
    exit 1
}

api() {
    curl -fsS -H "Authorization: Bearer ${TOKEN}" \
        -H "Content-Type: application/json" "$@"
}

psql_q() {
    docker compose exec -T postgres \
        psql -U "${POSTGRES_USER}" -d "${POSTGRES_DB}" -tA -c "$1"
}

log_count() {
    # $1 = service, $2 = text -> number of log lines containing it
    docker compose logs --no-color "$1" 2>&1 | grep -c "$2" || true
}

queue_depth() {
    docker compose exec -T rabbitmq \
        rabbitmqctl -q list_queues name messages 2>/dev/null |
        awk -v q="$1" '$1 == q { print $2 }'
}

publish_raw() {
    # $1 = payload string, published like a normal job
    local body
    body="$(jq -n --arg p "$1" \
        '{properties: {}, routing_key: "notification.send",
          payload: $p, payload_encoding: "string"}')"
    curl -fsS -u "${RABBITMQ_USER}:${RABBITMQ_PASSWORD}" \
        -H "Content-Type: application/json" -X POST \
        "${RABBIT_UI}/api/exchanges/%2F/notification.exchange/publish" \
        -d "${body}" | jq -e '.routed == true' >/dev/null ||
        fail "Could not publish a test message through the RabbitMQ API"
}

create_campaign() {
    api -X POST "${API}/campaigns" \
        -d "{\"title\":\"$1\",\"content\":\"smoke test\",\"recipientType\":\"All\"}" |
        jq -r '.id'
}

start_campaign() { api -X POST "${API}/campaigns/$1/start" >/dev/null; }

campaign_status() { api "${API}/campaigns/$1" | jq -r '.status'; }

# wait_done <campaignId> <timeoutSeconds> -> prints elapsed seconds
wait_done() {
    local id="$1" timeout="$2" start now status
    start="$(date +%s)"
    while true; do
        status="$(campaign_status "$id")"
        now="$(date +%s)"
        if [[ "$status" != "Running" ]]; then
            echo $((now - start))
            return 0
        fi
        if (( now - start > timeout )); then
            fail "Campaign $id still Running after ${timeout}s: $(api "${API}/campaigns/$id/statistics")"
        fi
        sleep 1
    done
}

assert_all_accounted() {
    local id="$1" stats total sent failed pending processing
    stats="$(api "${API}/campaigns/$id/statistics")"
    total="$(jq -r '.totalRecipients' <<<"$stats")"
    sent="$(jq -r '.sent' <<<"$stats")"
    failed="$(jq -r '.failed' <<<"$stats")"
    pending="$(jq -r '.pending' <<<"$stats")"
    processing="$(jq -r '.processing' <<<"$stats")"
    if (( total != 100 || sent + failed != total || pending != 0 || processing != 0 )); then
        fail "Campaign $id: deliveries not all accounted for: $stats"
    fi
    echo "$sent sent, $failed failed of $total"
}

# ---------------------------------------------------------------- start
echo "Waiting for the API..."
for i in $(seq 1 120); do
    if curl -fsS "${API}/health/database" >/dev/null 2>&1; then break; fi
    if (( i == 120 )); then fail "API did not become healthy in 240s"; fi
    sleep 2
done

TOKEN="$(curl -fsS -X POST "${API}/auth/login" \
    -H "Content-Type: application/json" \
    -d "{\"email\":\"${ADMIN_EMAIL}\",\"password\":\"${SEED_ADMIN_PASSWORD}\"}" |
    jq -r '.accessToken')"
[[ -n "$TOKEN" && "$TOKEN" != "null" ]] || fail "Login failed"

# ----------------------------------------------------------- scenario 1
C1="$(create_campaign "Smoke 1 - normal run")"
start_campaign "$C1"
ELAPSED="$(wait_done "$C1" 120)"
SUMMARY="$(assert_all_accounted "$C1")"
STATUS="$(campaign_status "$C1")"

MAX_ATTEMPTS="$(api "${API}/campaigns/$C1/deliveries" | jq '[.[].attemptCount] | max')"
(( MAX_ATTEMPTS <= 3 )) || fail "Scenario 1: a delivery was attempted ${MAX_ATTEMPTS} times (max 3)"

note "Scenario 1: 100 deliveries finished in ${ELAPSED}s (${SUMMARY}; status ${STATUS}; max attempts ${MAX_ATTEMPTS})"

if [[ "$STATUS" == "CompletedWithFailures" ]]; then
    api -X POST "${API}/campaigns/$C1/retry-failed" >/dev/null
    ELAPSED="$(wait_done "$C1" 120)"
    SUMMARY="$(assert_all_accounted "$C1")"
    note "Scenario 1: retry-failed finished in ${ELAPSED}s (${SUMMARY})"
fi

# ----------------------------------------------------------- scenario 2
docker compose stop notification-worker >/dev/null 2>&1

C2="$(create_campaign "Smoke 2 - lost jobs and dead workers")"
start_campaign "$C2"

for i in $(seq 1 60); do
    LEFT="$(psql_q "SELECT count(*) FROM outbox_messages WHERE \"CampaignId\"='${C2}' AND \"PublishedAt\" IS NULL")"
    if [[ "$LEFT" == "0" ]]; then break; fi
    if (( i == 60 )); then fail "Scenario 2: outbox not drained after 60s (${LEFT} rows left)"; fi
    sleep 1
done

DEPTH="$(queue_depth notification.jobs)"
[[ "$DEPTH" == "100" ]] || fail "Scenario 2: expected 100 queued jobs, found '${DEPTH}'"

# Simulate a broker that lost every job.
docker compose exec -T rabbitmq rabbitmqctl -q purge_queue notification.jobs >/dev/null

# Simulate workers that died while holding a delivery:
#  - 5 with a lease that is still running (first attempt)
#  - 2 on their last attempt, lease already expired
psql_q "UPDATE deliveries SET \"Status\"='Processing', \"AttemptCount\"=1,
            \"LockedUntil\"=now() + interval '45 seconds'
        WHERE \"Id\" IN (SELECT \"Id\" FROM deliveries
                         WHERE \"CampaignId\"='${C2}' AND \"Status\"='Pending'
                         ORDER BY \"Id\" LIMIT 5)" >/dev/null
psql_q "UPDATE deliveries SET \"Status\"='Processing', \"AttemptCount\"=3,
            \"LockedUntil\"=now() - interval '1 second'
        WHERE \"Id\" IN (SELECT \"Id\" FROM deliveries
                         WHERE \"CampaignId\"='${C2}' AND \"Status\"='Pending'
                         ORDER BY \"Id\" LIMIT 2)" >/dev/null

HELD="$(psql_q "SELECT \"Id\" || '|' || \"EmployeeId\" FROM deliveries
                WHERE \"CampaignId\"='${C2}' AND \"Status\"='Processing'
                  AND \"AttemptCount\"=1 ORDER BY \"Id\" LIMIT 1")"
HELD_ID="${HELD%%|*}"
HELD_EMPLOYEE="${HELD##*|}"
[[ -n "$HELD_ID" ]] || fail "Scenario 2: could not prepare a held delivery"

CONSUMING_BEFORE="$(log_count notification-worker "Worker consuming")"
T0="$(date +%s)"
docker compose start notification-worker >/dev/null 2>&1

for i in $(seq 1 60); do
    if (( $(log_count notification-worker "Worker consuming") >= CONSUMING_BEFORE + 3 )); then break; fi
    if (( i == 60 )); then fail "Scenario 2: workers did not start consuming again within 60s"; fi
    sleep 1
done

# ----------------------------------------------------------- scenario 3
# Duplicate job for a delivery another worker is still holding.
publish_raw "$(jq -cn --arg d "$HELD_ID" --arg c "$C2" --arg e "$HELD_EMPLOYEE" \
    '{DeliveryId: $d, CampaignId: $c, EmployeeId: $e, CreatedAt: "2026-01-01T00:00:00Z"}')"
sleep 4
HELD_STATE="$(psql_q "SELECT \"Status\" || '/' || \"AttemptCount\" FROM deliveries WHERE \"Id\"='${HELD_ID}'")"
[[ "$HELD_STATE" == "Processing/1" ]] ||
    fail "Scenario 3: duplicate job touched a delivery held by another worker (now ${HELD_STATE}, expected Processing/1)"

# Duplicate job for a delivery that is already Sent.
SENT="$(psql_q "SELECT \"Id\" || '|' || \"EmployeeId\" || '|' || \"AttemptCount\" FROM deliveries
                WHERE \"CampaignId\"='${C1}' AND \"Status\"='Sent' ORDER BY \"Id\" LIMIT 1")"
IFS='|' read -r SENT_ID SENT_EMPLOYEE SENT_ATTEMPTS <<<"$SENT"
publish_raw "$(jq -cn --arg d "$SENT_ID" --arg c "$C1" --arg e "$SENT_EMPLOYEE" \
    '{DeliveryId: $d, CampaignId: $c, EmployeeId: $e, CreatedAt: "2026-01-01T00:00:00Z"}')"
sleep 3
SENT_STATE="$(psql_q "SELECT \"Status\" || '/' || \"AttemptCount\" FROM deliveries WHERE \"Id\"='${SENT_ID}'")"
[[ "$SENT_STATE" == "Sent/${SENT_ATTEMPTS}" ]] ||
    fail "Scenario 3: duplicate job re-processed a finished delivery (now ${SENT_STATE})"

(( $(log_count notification-worker "is being processed by another worker") >= 1 )) ||
    fail "Scenario 3: no worker reported skipping the held delivery"
(( $(log_count notification-worker "already finished") >= 1 )) ||
    fail "Scenario 3: no worker reported skipping the finished delivery"

note "Scenario 3: duplicate jobs were ignored (held delivery stayed ${HELD_STATE}, sent delivery stayed ${SENT_STATE})"

# ------------------------------------------------- scenario 2 (result)
wait_done "$C2" 180 >/dev/null
ELAPSED=$(( $(date +%s) - T0 ))
SUMMARY="$(assert_all_accounted "$C2")"
STATUS="$(campaign_status "$C2")"
TIMED_OUT="$(api "${API}/campaigns/$C2/deliveries" |
    jq '[.[] | select(.status == "Failed" and ((.errorMessage // "") | startswith("Processing timed out")))] | length')"

(( TIMED_OUT == 2 )) ||
    fail "Scenario 2: expected 2 deliveries failed by timeout, found ${TIMED_OUT}"
[[ "$STATUS" == "CompletedWithFailures" ]] ||
    fail "Scenario 2: expected CompletedWithFailures, got ${STATUS}"

note "Scenario 2: campaign recovered ${ELAPSED}s after workers came back (${SUMMARY}; ${TIMED_OUT} timed out)"

# ----------------------------------------------------------- scenario 4
publish_raw "this is not a job"
for i in $(seq 1 30); do
    DEAD="$(queue_depth notification.jobs.dead)"
    if [[ "${DEAD:-0}" -ge 1 ]]; then break; fi
    if (( i == 30 )); then fail "Scenario 4: malformed message did not reach notification.jobs.dead"; fi
    sleep 1
done
note "Scenario 4: malformed message parked in notification.jobs.dead (${DEAD} message)"

# ----------------------------------------------------------- scenario 5
login() {
    # $1 = email, $2 = password -> access token
    curl -fsS -X POST "${API}/auth/login" \
        -H "Content-Type: application/json" \
        -d "{\"email\":\"$1\",\"password\":\"$2\"}" | jq -r '.accessToken'
}

as_user() {
    # $1 = token, rest = curl arguments
    local token="$1"; shift
    curl -fsS -H "Authorization: Bearer ${token}" \
        -H "Content-Type: application/json" "$@"
}

http_code() {
    # $1 = token ("" for anonymous), $2 = method, $3 = url -> status code
    curl -s -o /dev/null -w '%{http_code}' -X "$2" \
        -H "Authorization: Bearer $1" "$3"
}

mapfile -t RECIPIENTS < <(psql_q "SELECT e.\"Email\" || '|' || d.\"Id\"
    FROM deliveries d JOIN employees e ON e.\"Id\" = d.\"EmployeeId\"
    WHERE d.\"CampaignId\"='${C1}' AND d.\"Status\"='Sent'
    ORDER BY e.\"Email\" LIMIT 2")
(( ${#RECIPIENTS[@]} == 2 )) || fail "Scenario 5: could not find two recipients of campaign 1"

EMP1_EMAIL="${RECIPIENTS[0]%%|*}"
EMP1_DELIVERY="${RECIPIENTS[0]##*|}"
EMP2_EMAIL="${RECIPIENTS[1]%%|*}"

EMP1="$(login "$EMP1_EMAIL" "$SEED_EMPLOYEE_PASSWORD")"
EMP2="$(login "$EMP2_EMAIL" "$SEED_EMPLOYEE_PASSWORD")"
[[ -n "$EMP1" && "$EMP1" != "null" && -n "$EMP2" && "$EMP2" != "null" ]] ||
    fail "Scenario 5: employee login failed"

ITEM="$(as_user "$EMP1" "${API}/me/notifications?pageSize=100" |
    jq -c --arg id "$EMP1_DELIVERY" '.items[] | select(.id == $id)')"
[[ -n "$ITEM" ]] || fail "Scenario 5: sent notification is missing from the employee's inbox"
[[ "$(jq -r '.readAt' <<<"$ITEM")" == "null" ]] ||
    fail "Scenario 5: notification was marked read before the employee opened it"

DELIVERED="$(psql_q "SELECT (\"DeliveredAt\" IS NOT NULL) FROM deliveries WHERE \"Id\"='${EMP1_DELIVERY}'")"
[[ "$DELIVERED" == "t" ]] || fail "Scenario 5: fetching the inbox did not record 'delivered'"

READ_1="$(as_user "$EMP1" -X POST "${API}/me/notifications/${EMP1_DELIVERY}/read" | jq -r '.readAt')"
READ_2="$(as_user "$EMP1" -X POST "${API}/me/notifications/${EMP1_DELIVERY}/read" | jq -r '.readAt')"
[[ "$READ_1" != "null" && "$READ_1" == "$READ_2" ]] ||
    fail "Scenario 5: read time not recorded once (first '${READ_1}', second '${READ_2}')"

ACKED="$(as_user "$EMP1" -X POST "${API}/me/notifications/${EMP1_DELIVERY}/acknowledge" | jq -r '.acknowledgedAt')"
[[ "$ACKED" != "null" ]] || fail "Scenario 5: acknowledge was not recorded"

CODE="$(http_code "$EMP2" POST "${API}/me/notifications/${EMP1_DELIVERY}/read")"
[[ "$CODE" == "404" ]] || fail "Scenario 5: another employee got ${CODE} on someone else's notification (expected 404)"
CODE="$(http_code "$TOKEN" GET "${API}/me/notifications")"
[[ "$CODE" == "403" ]] || fail "Scenario 5: admin got ${CODE} on the employee inbox (expected 403)"
CODE="$(http_code "$EMP1" GET "${API}/campaigns")"
[[ "$CODE" == "403" ]] || fail "Scenario 5: employee got ${CODE} on the admin API (expected 403)"
CODE="$(http_code "" GET "${API}/me/notifications")"
[[ "$CODE" == "401" ]] || fail "Scenario 5: anonymous got ${CODE} on the employee inbox (expected 401)"

STATS="$(api "${API}/campaigns/${C1}/statistics")"
[[ "$(jq -r '.read' <<<"$STATS")" == "1" && "$(jq -r '.acknowledged' <<<"$STATS")" == "1" ]] ||
    fail "Scenario 5: admin statistics do not show the read/acknowledge: ${STATS}"
(( $(jq -r '.delivered' <<<"$STATS") >= 1 )) ||
    fail "Scenario 5: admin statistics show nothing delivered: ${STATS}"

note "Scenario 5: employee inbox works (delivered, read once, acknowledged; other users blocked; admin sees read=1, acknowledged=1)"

# ------------------------------------------------------------ log check
LOGS="$(docker compose logs --no-color campaign-api notification-worker 2>&1)"
for pattern in "Delivery recovery failed" "Notification dispatcher failed" \
               "Job handling failed" "RabbitMQ consumer stopped" \
               "Unhandled exception"; do
    COUNT="$(grep -c "$pattern" <<<"$LOGS" || true)"
    (( COUNT == 0 )) || fail "Found ${COUNT}x '${pattern}' in the service logs"
done

RECOVERED="$(grep -c "Recovery:" <<<"$LOGS" || true)"
note "All scenarios passed (recovery rounds that did work: ${RECOVERED})"
