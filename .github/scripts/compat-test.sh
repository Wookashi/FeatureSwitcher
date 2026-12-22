#!/usr/bin/env bash
# Manager <-> Node compatibility test: proves that a flag toggled in the Manager reaches the Node in
# every version mix a user can run during an upgrade, and in the failure cases request signing must
# survive without anyone doing anything:
#
#   1. released Manager  + candidate Node      (Node updated first): refused by default;
#      with ManagerSettings__AllowUnsignedRequestsUntilManagerSigns=true it works, and after the Manager is upgraded in
#      place the Node requires signatures again by itself
#   2. candidate Manager + released Node       (Manager updated first)
#   3. candidate Manager + candidate Node      (+ an unsigned request straight to the Node is refused)
#   4. candidate pair, Manager database lost   (the Manager creates a new signing key; the Node fetches it)
#   5. candidate pair, Node restarted while the Manager is down (the Node verifies with the keys it stored)
#
# Released images are used as-is when present locally, otherwise pulled; if one cannot be pulled
# (e.g. nothing released yet) the scenarios that need it are skipped with a warning.
#
# Usage: compat-test.sh <released-manager> <candidate-manager> <released-node> <candidate-node>
set -euo pipefail

released_manager="${1:?released Manager image required}"
candidate_manager="${2:?candidate Manager image required}"
released_node="${3:?released Node image required}"
candidate_node="${4:?candidate Node image required}"

network="fs-compat-net"
manager="fs-compat-manager"
node="fs-compat-node"
manager_volume="fs-compat-manager-data"
node_volume="fs-compat-node-data"
manager_url="http://localhost:18091"
node_url="http://localhost:18092"
node_name="CompatNode"
admin_user="ci-admin"
admin_password="ci-password"
app="CompatApp"
flag="CompatFlag"
timeout_seconds=90

log() { echo "::group::$*"; }
endlog() { echo "::endgroup::"; }
fail() { echo "::error::$*"; return 1; }

remove_all() {
  docker rm -f "${manager}" "${node}" >/dev/null 2>&1 || true
  docker volume rm -f "${manager_volume}" "${node_volume}" >/dev/null 2>&1 || true
}

cleanup() {
  local status=$?
  if [[ ${status} -ne 0 ]]; then
    echo "::error::Compatibility test failed. Container logs:"
    for c in "${manager}" "${node}"; do
      echo "----- ${c} -----"
      docker logs "${c}" 2>&1 | tail -n 200 || true
    done
  fi
  remove_all
  docker network rm "${network}" >/dev/null 2>&1 || true
  exit "${status}"
}
trap cleanup EXIT

have_image() {
  docker image inspect "$1" >/dev/null 2>&1 || docker pull "$1" >/dev/null 2>&1
}

start_manager() {
  docker rm -f "${manager}" >/dev/null 2>&1 || true
  docker run -d --name "${manager}" --network "${network}" -p 18091:5033 \
    -v "${manager_volume}:/data" \
    -e Jwt__SecretKey=CompatTestSecretKey_OnlyForCi_AtLeast32Chars!! \
    "$1" >/dev/null
  wait_http "${manager_url}/api/auth/setup-required" "${manager}"
}

# start_node <image> [allow-legacy-manager: true|false]
start_node() {
  docker rm -f "${node}" >/dev/null 2>&1 || true
  docker run -d --name "${node}" --network "${network}" -p 18092:5216 \
    -v "${node_volume}:/data" \
    -e "ManagerSettings__AllowUnsignedRequestsUntilManagerSigns=${2:-false}" \
    -e NodeConfiguration__Environment=ci \
    -e "NodeConfiguration__Name=${node_name}" \
    -e "NodeConfiguration__Address=http://${node}:5216" \
    -e "ManagerSettings__Url=http://${manager}:5033" \
    -e "ManagerSettings__Username=${admin_user}" \
    -e "ManagerSettings__Password=${admin_password}" \
    "$1" >/dev/null
  wait_http "${node_url}/health" "${node}"
}

wait_http() {
  local url="$1" container="$2" deadline=$((SECONDS + timeout_seconds))
  while (( SECONDS < deadline )); do
    if [[ "$(docker inspect -f '{{.State.Running}}' "${container}")" != "true" ]]; then
      fail "${container} exited during startup."
    fi
    curl -fsS "${url}" >/dev/null 2>&1 && return 0
    sleep 2
  done
  fail "${container} did not answer ${url} within ${timeout_seconds}s."
}

json() { python3 -c "import sys, json; d = json.load(sys.stdin); print($1)"; }

setup_admin() {
  curl -fsS -X POST -H "Content-Type: application/json" \
    -d "{\"username\":\"${admin_user}\",\"password\":\"${admin_password}\"}" "${manager_url}/api/auth/setup" >/dev/null
}

login() {
  curl -fsS -X POST -H "Content-Type: application/json" \
    -d "{\"username\":\"${admin_user}\",\"password\":\"${admin_password}\"}" "${manager_url}/api/auth/login" \
    | json 'd["token"]'
}

# The node registers itself at startup; wait until the Manager lists it and print its id.
wait_node_registered() {
  local token="$1" deadline=$((SECONDS + timeout_seconds)) id
  while (( SECONDS < deadline )); do
    id="$(curl -fsS -H "Authorization: Bearer ${token}" "${manager_url}/api/nodes" \
      | json "next((n['id'] for n in d if n['name'] == '${node_name}'), '')" 2>/dev/null || true)"
    if [[ -n "${id}" ]]; then
      echo "${id}"
      return 0
    fi
    sleep 2
  done
  fail "Node did not register with the Manager within ${timeout_seconds}s."
}

register_app() {
  curl -fsS -X POST -H "Content-Type: application/json" \
    -d "{\"appName\":\"${app}\",\"environment\":\"ci\",\"features\":[{\"featureName\":\"${flag}\",\"initialState\":false}]}" \
    "${node_url}/applications" >/dev/null
}

node_state() { curl -fsS "${node_url}/applications/${app}/features/${flag}/state/"; }

# Toggles the flag through the Manager (as a user in the UI does), checks the Manager can list the
# node's applications, and that the node now serves the new state to clients.
toggle_through_manager() {
  local token="$1" node_id="$2" state="$3" status
  status="$(curl -sS -o /dev/null -w '%{http_code}' -H "Authorization: Bearer ${token}" \
    "${manager_url}/api/nodes/${node_id}/applications")"
  [[ "${status}" == "200" ]] || fail "Manager could not list the node's applications (HTTP ${status})."

  status="$(curl -sS -o /dev/null -w '%{http_code}' -X PUT -H "Authorization: Bearer ${token}" \
    -H "Content-Type: application/json" -d "{\"state\":${state}}" \
    "${manager_url}/api/nodes/${node_id}/applications/${app}/features/${flag}")"
  [[ "${status}" == "200" ]] || fail "Toggling through the Manager failed (HTTP ${status})."

  [[ "$(node_state)" == "${state}" ]] || fail "Node serves '$(node_state)' after the Manager set '${state}'."
  echo "Toggle to ${state} through the Manager reached the node."
}

fresh_pair() {
  local manager_image="$1" node_image="$2" allow_legacy="${3:-false}"
  remove_all
  start_manager "${manager_image}"
  setup_admin
  start_node "${node_image}" "${allow_legacy}"
  token="$(login)"
  node_id="$(wait_node_registered "${token}")"
  register_app
}

docker network rm "${network}" >/dev/null 2>&1 || true
remove_all
docker network create "${network}" >/dev/null

released_manager_available=false
released_node_available=false
have_image "${released_manager}" && released_manager_available=true \
  || echo "::warning::Could not pull ${released_manager}; skipping released Manager + candidate Node."
have_image "${released_node}" && released_node_available=true \
  || echo "::warning::Could not pull ${released_node}; skipping candidate Manager + released Node."

if [[ "${released_manager_available}" == "true" ]]; then
  log "1. Released Manager + candidate Node: refused without ManagerSettings__AllowUnsignedRequestsUntilManagerSigns"
  fresh_pair "${released_manager}" "${candidate_node}"
  status="$(curl -sS -o /dev/null -w '%{http_code}' -H "Authorization: Bearer ${token}" \
    "${manager_url}/api/nodes/${node_id}/applications")"
  [[ "${status}" != "200" ]] || fail "The candidate node accepted the unsigned released Manager without AllowUnsignedRequestsUntilManagerSigns."
  docker logs "${node}" 2>&1 | grep -q "Rejected GET /applications" \
    || fail "The candidate node did not log why it refused the released Manager."
  echo "Without the flag the candidate node refuses the unsigned released Manager (Manager answered HTTP ${status})."
  endlog

  log "1a. Released Manager + candidate Node with ManagerSettings__AllowUnsignedRequestsUntilManagerSigns=true"
  fresh_pair "${released_manager}" "${candidate_node}" true
  toggle_through_manager "${token}" "${node_id}" true
  toggle_through_manager "${token}" "${node_id}" false
  endlog

  log "1b. Manager upgraded in place while the candidate Node keeps running"
  start_manager "${candidate_manager}"
  token="$(login)"
  toggle_through_manager "${token}" "${node_id}" true
  status="$(curl -sS -o /dev/null -w '%{http_code}' -X PUT -H "Content-Type: application/json" \
    -d '{"state":false}' "${node_url}/applications/${app}/features/${flag}")"
  [[ "${status}" == "401" ]] || fail "After the Manager upgrade the node still accepts unsigned changes (HTTP ${status})."
  echo "The node noticed the upgraded Manager and now refuses unsigned changes."
  endlog
fi

if [[ "${released_node_available}" == "true" ]]; then
  log "2. Candidate Manager + released Node"
  fresh_pair "${candidate_manager}" "${released_node}"
  toggle_through_manager "${token}" "${node_id}" true
  toggle_through_manager "${token}" "${node_id}" false
  endlog
fi

log "3. Candidate Manager + candidate Node"
fresh_pair "${candidate_manager}" "${candidate_node}"
toggle_through_manager "${token}" "${node_id}" true
status="$(curl -sS -o /dev/null -w '%{http_code}' -X PUT -H "Content-Type: application/json" \
  -d '{"state":false}' "${node_url}/applications/${app}/features/${flag}")"
[[ "${status}" == "401" ]] || fail "Unsigned state change straight to the node answered HTTP ${status}, expected 401."
[[ "$(node_state)" == "true" ]] || fail "Unsigned state change straight to the node changed the flag."
echo "Unsigned state change straight to the node was refused."
endlog

log "4. Manager database lost: new signing key, no action on the node"
docker rm -f "${manager}" >/dev/null
docker volume rm -f "${manager_volume}" >/dev/null
start_manager "${candidate_manager}"
setup_admin
token="$(login)"
# The node registers once at startup; after a lost database it is added again like the node does it.
curl -fsS -X PUT -H "Authorization: Bearer ${token}" -H "Content-Type: application/json" \
  -d "{\"nodeName\":\"${node_name}\",\"nodeAddress\":\"http://${node}:5216\"}" "${manager_url}/api/nodes" >/dev/null
node_id="$(wait_node_registered "${token}")"
toggle_through_manager "${token}" "${node_id}" false
endlog

log "5. Node restarted while the Manager is down"
docker stop "${manager}" >/dev/null
docker restart "${node}" >/dev/null
wait_http "${node_url}/health/live" "${node}"
[[ "$(node_state)" == "false" ]] || fail "Node lost the flag state across the restart."
docker logs "${node}" 2>&1 | grep -q "Loaded stored Manager signature mode Signing" \
  || fail "Node did not load the stored Manager signing keys after the restart."
docker start "${manager}" >/dev/null
wait_http "${manager_url}/api/auth/setup-required" "${manager}"
token="$(login)"
toggle_through_manager "${token}" "${node_id}" true
endlog

echo "Compatibility test passed."
