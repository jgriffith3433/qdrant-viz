#!/bin/bash
# Rebuilds storage/ and export/ from the public Qdrant snapshot (run in Cloud Shell).
set -euo pipefail
cd "$(dirname "$0")"
SNAPSHOT=${SNAPSHOT:-https://snapshots.qdrant.io/qdrant-docs-2026-10-25.snapshot}
COLLECTION=${COLLECTION:-qdrant-docs}
QDRANT_IMAGE=${QDRANT_IMAGE:-qdrant/qdrant:v1.20.3}

mkdir -p storage export
docker rm -f qd >/dev/null 2>&1 || true
docker run -d --name qd -p 6333:6333 -v "$PWD/storage:/qdrant/storage" "$QDRANT_IMAGE"
until curl -sf localhost:6333 >/dev/null; do sleep 1; done
curl -sf -X PUT "localhost:6333/collections/$COLLECTION/snapshots/recover" \
  -H 'Content-Type: application/json' -d "{\"location\":\"$SNAPSHOT\"}"
echo
[ -x ~/.qv/bin/python ] || { python3 -m venv ~/.qv && ~/.qv/bin/pip install -q numpy umap-learn; }
~/.qv/bin/python prep.py "$COLLECTION"
docker stop qd
sudo chown -R "$USER" storage
