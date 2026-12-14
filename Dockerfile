FROM qdrant/qdrant:v1.20.3
RUN apt-get update && apt-get install -y --no-install-recommends python3 \
    && rm -rf /var/lib/apt/lists/*
COPY storage /qdrant/storage
COPY export /app/export
COPY api.py start.sh /app/
RUN chmod +x /app/start.sh
ENV QDRANT__SERVICE__HOST=127.0.0.1 \
    QDRANT__TELEMETRY_DISABLED=true \
    QDRANT__LOG_LEVEL=WARN
ENTRYPOINT []
CMD ["/app/start.sh"]
