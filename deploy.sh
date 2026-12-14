#!/bin/bash
# Builds the image in Cloud Shell and deploys it to Cloud Run (scale to zero, max 1 instance).
set -euo pipefail
PROJECT=${PROJECT:-hawkes-staging}
REGION=${REGION:-us-central1}
REPO=qdrant-viz
TAG=${TAG:-v1}
IMG=$REGION-docker.pkg.dev/$PROJECT/$REPO/api:$TAG

gcloud config set project "$PROJECT" -q
gcloud services enable run.googleapis.com artifactregistry.googleapis.com cloudbuild.googleapis.com -q
gcloud artifacts repositories describe $REPO --location "$REGION" >/dev/null 2>&1 ||
  gcloud artifacts repositories create $REPO --repository-format docker --location "$REGION" \
    --description "qdrant-viz images" -q
gcloud builds submit --tag "$IMG" --region "$REGION" -q .
gcloud run deploy qdrant-viz --image "$IMG" --region "$REGION" --allow-unauthenticated \
  --min-instances 0 --max-instances 1 --cpu 1 --memory 1Gi --concurrency 40 \
  --timeout 60 --port 8080 --cpu-throttling -q
gcloud run services describe qdrant-viz --region "$REGION" --format 'value(status.url)'
