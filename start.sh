#!/bin/sh
cd /qdrant && ./qdrant &
exec python3 /app/api.py
