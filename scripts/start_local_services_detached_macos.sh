#!/usr/bin/env bash
set -euo pipefail

export PATH="/opt/homebrew/bin:/usr/local/bin:$PATH"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
BACKEND_DIR="$REPO_ROOT/backend"
LOG_DIR="$REPO_ROOT/logs"
RUNTIME_DIR="$REPO_ROOT/runtime"
PYTHONHOME_CANDIDATE="$BACKEND_DIR/.venv"

source "$SCRIPT_DIR/aivis_model_sync_macos.sh"

load_env_file() {
  local env_file="$REPO_ROOT/.env"
  [[ -f "$env_file" ]] || return 0
  local line key value
  while IFS= read -r line || [[ -n "$line" ]]; do
    [[ -z "$line" || "$line" == \#* || "$line" != *=* ]] && continue
    key="${line%%=*}"
    value="${line#*=}"
    # .env files commonly quote values. Do not pass their delimiters to the
    # service, and never source/eval a file that can contain arbitrary text.
    value="${value%$'\r'}"
    if [[ "$value" == \"*\" && "$value" == *\" ]]; then
      value="${value:1:${#value}-2}"
    elif [[ "$value" == \'*\' && "$value" == *\' ]]; then
      value="${value:1:${#value}-2}"
    fi
    [[ "$key" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] || continue
    [[ -n "${!key:-}" ]] && continue
    export "$key=$value"
  done < "$env_file"
}

load_env_file

if [[ -d "$PYTHONHOME_CANDIDATE/lib/python3.12/encodings" ]]; then export PYTHONHOME="$PYTHONHOME_CANDIDATE"; fi

# Saved Console settings determine which local engine the launcher uses.
if [[ -f "$BACKEND_DIR/app/core/config.py" ]]; then
  settings_export="$(mktemp "${TMPDIR:-/tmp}/yui-service-settings.XXXXXX")"
  if ! "$BACKEND_DIR/.venv/bin/python" "$SCRIPT_DIR/effective_service_settings.py" --format nul > "$settings_export"; then
    rm -f "$settings_export"
    echo "Could not read saved Backend settings. No services were started." >&2
    exit 1
  fi
  while IFS= read -r -d '' service_key && IFS= read -r -d '' service_value; do
    export "$service_key=$service_value"
  done < "$settings_export"
  rm -f "$settings_export"
fi

BACKEND_HOST="${BACKEND_HOST:-127.0.0.1}"
BACKEND_PORT="${BACKEND_PORT:-8000}"
VOICEVOX_HOST="${VOICEVOX_HOST:-${VOICEVOX_URL_HOST:-127.0.0.1}}"
VOICEVOX_PORT="${VOICEVOX_PORT:-${VOICEVOX_URL_PORT:-50021}}"
AIVIS_HOST="${AIVIS_HOST:-127.0.0.1}"
AIVIS_PORT="${AIVIS_PORT:-10101}"
AIVIS_ENABLE="${AIVIS_ENABLE:-auto}"
VOICEVOX_CPU_THREADS="${VOICEVOX_CPU_THREADS:-0}"
if [[ "$VOICEVOX_CPU_THREADS" == "0" ]]; then
  VOICEVOX_CPU_THREADS="$(sysctl -n hw.logicalcpu 2>/dev/null || echo 4)"
fi
VOICEVOX_ENABLE_CANCELLABLE_SYNTHESIS="${VOICEVOX_ENABLE_CANCELLABLE_SYNTHESIS:-1}"
VOICEVOX_LOAD_ALL_MODELS="${VOICEVOX_LOAD_ALL_MODELS:-0}"
YUI_REUSE_EXISTING_BACKEND="${YUI_REUSE_EXISTING_BACKEND:-0}"
RUN_ID="$(date +%Y%m%d-%H%M%S)"

mkdir -p "$LOG_DIR" "$RUNTIME_DIR"
# Unity stops waiting after a short startup window. Keep the detached launcher's
# output on disk so closing the parent's pipes cannot terminate startup (SIGPIPE).
if [[ -n "${YUI_BACKEND_OWNERSHIP_FILE:-}" ]]; then
  exec >>"$LOG_DIR/launcher-$RUN_ID.log" 2>&1
fi

if [[ -d "$PYTHONHOME_CANDIDATE/lib/python3.12/encodings" ]]; then
  export PYTHONHOME="$PYTHONHOME_CANDIDATE"
fi

record_owned_pid() {
  local name="$1"
  local pid="$2"
  local port
  case "$name" in
    backend) port="$BACKEND_PORT" ;;
    voicevox) port="$VOICEVOX_PORT" ;;
    aivis) port="$(url_port "$AIVIS_BASE_URL")" ;;
    irodori) port="$(url_port "${IRODORI_BASE_URL:-${HTTP_TTS_BASE_URL:-http://127.0.0.1:41090}}")" ;;
  esac
  "$BACKEND_DIR/.venv/bin/python" "$SCRIPT_DIR/service_ownership.py" record --directory "$RUNTIME_DIR/owned-services" --name "$name-$port" --pid "$pid"
  [[ -n "${YUI_BACKEND_OWNERSHIP_FILE:-}" ]] || return 0
  mkdir -p "$(dirname "$YUI_BACKEND_OWNERSHIP_FILE")"
  local birth
  birth="$("$BACKEND_DIR/.venv/bin/python" "$SCRIPT_DIR/service_ownership.py" birth --pid "$pid")"
  [[ -n "$birth" ]] || return 0
  printf '%s %s %s\n' "$name" "$pid" "$birth" >> "$YUI_BACKEND_OWNERSHIP_FILE"
}

http_ok() {
  /usr/bin/curl -fsS --max-time 2 "$1" >/dev/null 2>&1
}

backend_health_ok() {
  local response
  response="$(/usr/bin/curl -fsS --max-time 2 "$1" 2>/dev/null || true)"
  [[ "$response" == *'"status":"ok"'* && "$response" == *'"database":"ok"'* ]]
}

wait_http_ok() {
  local name="$1"
  local url="$2"
  local timeout="${3:-90}"
  local deadline=$((SECONDS + timeout))
  while (( SECONDS < deadline )); do
    if http_ok "$url"; then
      echo "[Yui services] $name is ready: $url"
      return 0
    fi
    sleep 1
  done
  echo "[Yui services] WARNING: $name did not become ready within ${timeout}s: $url" >&2
  return 1
}

join_url() {
  local base="$1"
  local path="$2"
  if [[ "$path" == http://* || "$path" == https://* ]]; then
    printf '%s\n' "$path"
    return 0
  fi
  printf '%s/%s\n' "${base%/}" "${path#/}"
}

url_host() {
  local url="$1"
  url="${url#http://}"
  url="${url#https://}"
  url="${url%%/*}"
  url="${url##*@}"
  printf '%s\n' "${url%%:*}"
}

url_port() {
  local url="$1"
  url="${url#http://}"
  url="${url#https://}"
  url="${url%%/*}"
  url="${url##*@}"
  if [[ "$url" == *:* ]]; then
    printf '%s\n' "${url##*:}"
    return 0
  fi
  case "$1" in
    https://*) printf '443\n' ;;
    *) printf '80\n' ;;
  esac
}

stop_port_listener() {
  local name="$1" port="$2"
  if ! /usr/sbin/lsof -tiTCP:"$port" -sTCP:LISTEN >/dev/null 2>&1; then return 0; fi
  "$BACKEND_DIR/.venv/bin/python" "$SCRIPT_DIR/service_ownership.py" stop --directory "$RUNTIME_DIR/owned-services" --name "backend-$port"
  if /usr/sbin/lsof -tiTCP:"$port" -sTCP:LISTEN >/dev/null 2>&1; then
    echo "[Yui services] Port $port is in use by a process this installation does not own. Stop it in its own app or choose another port." >&2
    return 1
  fi
}

is_irodori_configured() {
  local enabled="${IRODORI_ENABLE:-auto}"
  [[ "$enabled" == "0" || "$enabled" == "false" || "$enabled" == "False" ]] && return 1
  [[ "$enabled" == "1" || "$enabled" == "true" || "$enabled" == "True" ]] && return 0

  local provider_key
  provider_key="$(printf '%s' "${HTTP_TTS_PROVIDER_ID:-}" | tr '[:upper:]' '[:lower:]')"
  [[ "$provider_key" == *irodori* ]]
}

resolve_irodori_mlx_python() {
  local base_dir="${IRODORI_MLX_DIR:-$HOME/Documents/Irodori TTS Local}"
  local candidates=()
  [[ -n "${IRODORI_MLX_PYTHON:-}" ]] && candidates+=("$IRODORI_MLX_PYTHON")
  candidates+=(
    "$base_dir/.venv312/bin/python"
    "$base_dir/.venv/bin/python"
  )

  local candidate
  for candidate in "${candidates[@]}"; do
    if [[ -x "$candidate" ]]; then
      printf '%s\n' "$candidate"
      return 0
    fi
  done

  return 1
}

start_irodori_if_configured() {
  is_irodori_configured || return 0

  local base_url="${IRODORI_BASE_URL:-${HTTP_TTS_BASE_URL:-http://127.0.0.1:41090}}"
  local health_endpoint="${HTTP_TTS_HEALTH_ENDPOINT:-/v1/models}"
  local health_url
  health_url="$(join_url "$base_url" "$health_endpoint")"

  if http_ok "$health_url"; then
    echo "[Yui services] Irodori TTS is already running: $health_url"
    return 0
  fi

  local out_log="$LOG_DIR/irodori-service-$RUN_ID.out.log"
  local err_log="$LOG_DIR/irodori-service-$RUN_ID.err.log"
  local host port
  case "$(url_host "$base_url")" in localhost|127.0.0.1) ;; *) echo "[Yui services] Irodori uses an external connection; start it separately: $base_url"; return 0 ;; esac
  host="${IRODORI_HOST:-$(url_host "$base_url")}"
  port="${IRODORI_PORT:-$(url_port "$base_url")}"

  if [[ -n "${IRODORI_START_COMMAND:-}" ]]; then
    echo "[Yui services] Starting Irodori TTS with IRODORI_START_COMMAND"
    # A raw executable path can contain spaces. Preserve the shell syntax of full commands.
    local launch_command="$IRODORI_START_COMMAND"
    if [[ "$launch_command" == /* && -f "$launch_command" && -x "$launch_command" ]]; then
      printf -v launch_command 'exec %q' "$IRODORI_START_COMMAND"
    fi
    nohup /usr/bin/env -u PYTHONHOME -u PYTHONPATH /bin/bash -lc "$launch_command" >"$out_log" 2>"$err_log" < /dev/null &
    local irodori_pid=$!
    echo "$irodori_pid" > "$RUNTIME_DIR/irodori.pid"
    record_owned_pid "irodori" "$irodori_pid"
    disown "$irodori_pid" 2>/dev/null || true
    wait_http_ok "Irodori TTS" "$health_url" 180 || true
    return 0
  fi

  local python_bin base_dir
  base_dir="${IRODORI_MLX_DIR:-$HOME/Documents/Irodori TTS Local}"
  if python_bin="$(resolve_irodori_mlx_python)"; then
    echo "[Yui services] Starting Irodori MLX TTS on $base_url"
    (
      cd "$base_dir"
      nohup /usr/bin/env -u PYTHONHOME -u PYTHONPATH "$python_bin" -m mlx_audio.server --host "$host" --port "$port" \
        >"$out_log" 2>"$err_log" < /dev/null &
      local irodori_pid=$!
      echo "$irodori_pid" > "$RUNTIME_DIR/irodori.pid"
      record_owned_pid "irodori" "$irodori_pid"
      disown "$irodori_pid" 2>/dev/null || true
    )
    wait_http_ok "Irodori TTS" "$health_url" 180 || true
  else
    echo "[Yui services] Irodori TTS is configured but no local runtime was found." >&2
    echo "[Yui services] Set IRODORI_START_COMMAND or IRODORI_MLX_DIR, or start Irodori separately." >&2
  fi
}

resolve_voicevox_engine() {
  local candidates=()
  [[ -n "${VOICEVOX_ENGINE_EXE:-}" ]] && candidates+=("$VOICEVOX_ENGINE_EXE")
  candidates+=(
    "/Applications/VOICEVOX.app/Contents/Resources/vv-engine/run"
    "$HOME/Applications/VOICEVOX.app/Contents/Resources/vv-engine/run"
  )

  local candidate
  for candidate in "${candidates[@]}"; do
    if [[ -x "$candidate" ]]; then
      printf '%s\n' "$candidate"
      return 0
    fi
  done

  return 1
}

is_aivis_configured() {
  [[ "$AIVIS_ENABLE" == "0" || "$AIVIS_ENABLE" == "false" || "$AIVIS_ENABLE" == "False" ]] && return 1
  [[ "$AIVIS_ENABLE" == "1" || "$AIVIS_ENABLE" == "true" || "$AIVIS_ENABLE" == "True" ]] && return 0
  resolve_aivis_engine >/dev/null
}

resolve_aivis_engine() {
  local candidates=()
  [[ -n "${AIVIS_ENGINE_EXE:-}" ]] && candidates+=("$AIVIS_ENGINE_EXE")
  candidates+=(
    "$REPO_ROOT/tools/tts/aivis-engine/extracted/macOS-arm64/run"
    "/Applications/AivisSpeech.app/Contents/Resources/engine/run"
    "$HOME/Applications/AivisSpeech.app/Contents/Resources/engine/run"
  )

  local candidate
  for candidate in "${candidates[@]}"; do
    if [[ -x "$candidate" ]]; then
      printf '%s\n' "$candidate"
      return 0
    fi
  done

  return 1
}

VOICEVOX_BASE_URL="${VOICEVOX_BASE_URL:-http://$VOICEVOX_HOST:$VOICEVOX_PORT}"
AIVIS_BASE_URL="${AIVIS_BASE_URL:-http://$AIVIS_HOST:$AIVIS_PORT}"
BACKEND_BASE_URL="http://$BACKEND_HOST:$BACKEND_PORT"

echo "[Yui services] Repository: $REPO_ROOT"
echo "[Yui services] Logs: $LOG_DIR"

# Bring up the conversation API before optional voice engines. An unavailable
# voice service must not delay text chat or connection diagnostics.
PYTHON_BIN="$BACKEND_DIR/.venv/bin/python"
if [[ ! -x "$PYTHON_BIN" ]]; then
  echo "Backend virtual environment not found: $PYTHON_BIN" >&2
  echo "Run: ./scripts/setup_backend_byok_macos.sh" >&2
  exit 1
fi

if backend_health_ok "$BACKEND_BASE_URL/health" && [[ "$YUI_REUSE_EXISTING_BACKEND" == "1" ]]; then
  echo "[Yui services] Reusing existing backend: $BACKEND_BASE_URL"
else
  if http_ok "$BACKEND_BASE_URL/health"; then
    echo "[Yui services] Existing backend is unhealthy or degraded; restarting: $BACKEND_BASE_URL"
  fi
  stop_port_listener "Backend" "$BACKEND_PORT"
  BACKEND_OUT="$LOG_DIR/backend-service-$RUN_ID.out.log"
  BACKEND_ERR="$LOG_DIR/backend-service-$RUN_ID.err.log"
  echo "[Yui services] Starting backend on $BACKEND_BASE_URL"
  (
    cd "$BACKEND_DIR"
    nohup "$PYTHON_BIN" "$SCRIPT_DIR/run_backend.py" --host "$BACKEND_HOST" --port "$BACKEND_PORT" \
      >"$BACKEND_OUT" 2>"$BACKEND_ERR" < /dev/null &
    backend_pid=$!
    echo "$backend_pid" > "$RUNTIME_DIR/backend.pid"
    record_owned_pid "backend" "$backend_pid"
    disown "$backend_pid" 2>/dev/null || true
  )
  wait_http_ok "Backend" "$BACKEND_BASE_URL/health" 90 || true
fi


if [[ "${VOICEVOX_START_LOCAL:-1}" == "0" ]]; then
  echo "[Yui services] VOICEVOX uses an external connection; start that engine separately: $VOICEVOX_BASE_URL"
elif http_ok "$VOICEVOX_BASE_URL/version"; then
  echo "[Yui services] VOICEVOX Engine is already running: $VOICEVOX_BASE_URL"
elif VOICEVOX_ENGINE_PATH="$(resolve_voicevox_engine)"; then
  VOICEVOX_OUT="$LOG_DIR/voicevox-service-$RUN_ID.out.log"
  VOICEVOX_ERR="$LOG_DIR/voicevox-service-$RUN_ID.err.log"
  echo "[Yui services] Starting VOICEVOX Engine on $VOICEVOX_BASE_URL"
  voicevox_args=(
    --host "$VOICEVOX_HOST"
    --port "$VOICEVOX_PORT"
    --cpu_num_threads "$VOICEVOX_CPU_THREADS"
    --output_log_utf8
  )
  if [[ "$VOICEVOX_ENABLE_CANCELLABLE_SYNTHESIS" != "0" ]]; then
    voicevox_args+=(--enable_cancellable_synthesis --init_processes 1)
  fi
  if [[ "$VOICEVOX_LOAD_ALL_MODELS" == "1" ]]; then
    voicevox_args+=(--load_all_models)
  fi
  nohup "$VOICEVOX_ENGINE_PATH" "${voicevox_args[@]}" >"$VOICEVOX_OUT" 2>"$VOICEVOX_ERR" < /dev/null &
  voicevox_pid=$!
  echo "$voicevox_pid" > "$RUNTIME_DIR/voicevox.pid"
  record_owned_pid "voicevox" "$voicevox_pid"
  disown "$voicevox_pid" 2>/dev/null || true
  wait_http_ok "VOICEVOX Engine" "$VOICEVOX_BASE_URL/version" 90 || true
else
  echo "[Yui services] VOICEVOX Engine was not found. Text chat can still work, but speech playback needs VOICEVOX." >&2
fi

if is_aivis_configured; then
  if http_ok "$AIVIS_BASE_URL/version"; then
    echo "[Yui services] AivisSpeech Engine is already running: $AIVIS_BASE_URL"
  elif AIVIS_ENGINE_PATH="$(resolve_aivis_engine)"; then
    AIVIS_OUT="$LOG_DIR/aivis-service-$RUN_ID.out.log"
    AIVIS_ERR="$LOG_DIR/aivis-service-$RUN_ID.err.log"
    echo "[Yui services] Starting AivisSpeech Engine on $AIVIS_BASE_URL"
    prepare_aivis_addon_runtime
    nohup "$AIVIS_ENGINE_PATH" --host "$AIVIS_HOST" --port "$AIVIS_PORT" --output_log_utf8 --disable_sentry >"$AIVIS_OUT" 2>"$AIVIS_ERR" < /dev/null &
    aivis_pid=$!
    echo "$aivis_pid" > "$RUNTIME_DIR/aivis.pid"
    record_owned_pid "aivis" "$aivis_pid"
    disown "$aivis_pid" 2>/dev/null || true
    wait_http_ok "AivisSpeech Engine" "$AIVIS_BASE_URL/version" 90 || true
  else
    echo "[Yui services] AivisSpeech Engine is enabled but no runtime was found." >&2
    echo "[Yui services] Set AIVIS_ENGINE_EXE=/path/to/run or install the local audition pack." >&2
  fi
fi

start_irodori_if_configured


echo
echo "[Yui services] Startup check:"
echo "  VOICEVOX: $VOICEVOX_BASE_URL/version"
if is_aivis_configured; then
  echo "  Aivis   : $AIVIS_BASE_URL/version"
fi
if is_irodori_configured; then
  echo "  Irodori : $(join_url "${IRODORI_BASE_URL:-${HTTP_TTS_BASE_URL:-http://127.0.0.1:41090}}" "${HTTP_TTS_HEALTH_ENDPOINT:-/v1/models}")"
fi
echo "  Backend : $BACKEND_BASE_URL/health"
echo
echo "[Yui services] Services are running in the background."
echo "[Yui services] Stop them with: ./scripts/stop_local_services_macos.sh"

CONSOLE_URL="http://127.0.0.1:$BACKEND_PORT/admin/"
echo "[Yui services] Backend Console: $CONSOLE_URL"
if [[ "${YUI_OPEN_BACKEND_CONSOLE:-0}" == "1" ]]; then
  if http_ok "$CONSOLE_URL"; then
    /usr/bin/open "$CONSOLE_URL"
  else
    echo "[Yui services] Console is not ready. Open the URL after startup." >&2
  fi
fi
