#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VENV_DIR="${YUI_LITERT_LM_VENV:-$HOME/.cache/yui-vrm-ai-studio/litert-lm-venv}"
HF_HOME="${YUI_LITERT_HF_HOME:-$HOME/.cache/yui-vrm-ai-studio/huggingface}"
MODEL_REPO="${YUI_LITERT_LM_REPO:-litert-community/gemma-4-E2B-it-litert-lm}"
MODEL_FILE="${YUI_LITERT_LM_FILE:-gemma-4-E2B-it.litertlm}"
OUTPUT_DIR="$ROOT_DIR/unity/Assets/StreamingAssets/YuiLocalAI/Models"
PYTHON_BIN="${PYTHON_BIN:-python3}"

mkdir -p "$VENV_DIR" "$HF_HOME" "$OUTPUT_DIR"
if [ ! -x "$VENV_DIR/bin/python" ]; then
  "$PYTHON_BIN" -m venv "$VENV_DIR"
fi
if ! "$VENV_DIR/bin/python" -c 'import huggingface_hub' 2>/dev/null; then
  "$VENV_DIR/bin/python" -m pip install huggingface_hub
fi

export HF_HOME
"$VENV_DIR/bin/python" - "$OUTPUT_DIR" "$MODEL_REPO" "$MODEL_FILE" <<'PYTHON'
from pathlib import Path
from urllib.parse import urlparse
import hashlib, json, os, re, shutil, sys, tempfile
from huggingface_hub import hf_hub_download

directory, repo, name = sys.argv[1:]
target = Path(directory) / name
if Path(name).name != name or not name.endswith(".litertlm"):
    raise SystemExit("Expected a single .litertlm file name.")
catalog = json.loads((target.parent.parent / "local_ai_model_packs.json").read_text())
registered = [p for p in catalog["packs"] if p.get("runtime_model_ref") == name]
entry = next((p for p in registered if p.get("sha256")), None)
if not entry and (registered or name in ("gemma-4-E2B-it.litertlm", "gemma-4-E4B-it.litertlm")):
    raise SystemExit("The registered model needs a catalog entry with a checksum.")
revision = None
if entry:
    if not re.fullmatch(r"[a-f0-9]{64}", entry["sha256"]) or (entry.get("file_bytes") or 0) <= 0:
        raise SystemExit("The registered model needs a valid size and checksum.")
    url = urlparse(entry.get("download_url", ""))
    if url.scheme != "https" or url.netloc != "huggingface.co" or url.params or url.query or url.fragment:
        raise SystemExit("The configured repository does not match this registered file.")
    match = re.fullmatch("/" + re.escape(repo) + "/resolve/([a-f0-9]{40})/" + re.escape(name), url.path)
    if not match:
        raise SystemExit("The registered file needs a pinned Hugging Face revision.")
    revision = match.group(1)

def matches(path):
    if path.stat().st_size != entry["file_bytes"]:
        return False
    h = hashlib.sha256()
    with path.open("rb") as src:
        for chunk in iter(lambda: src.read(4 * 1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest() == entry["sha256"]

if entry and target.is_file() and matches(target):
    print("Reviewed model already present, skipping download.")
else:
    source = hf_hub_download(repo_id=repo, filename=name, revision=revision)
    with tempfile.TemporaryDirectory(dir=directory) as work:
        staged = Path(work) / name
        shutil.copyfile(source, staged)
        if entry and not matches(staged):
            raise SystemExit("Downloaded model did not match the registered size and checksum.")
        os.replace(staged, target)
PYTHON
find "$OUTPUT_DIR" -name '*_mldrift_*_cache.bin' -delete
find "$OUTPUT_DIR" -name '*_mldrift_*_cache.bin.meta' -delete
du -h "$OUTPUT_DIR/$MODEL_FILE"
echo "Prepared mobile local AI model asset: $OUTPUT_DIR/$MODEL_FILE"
