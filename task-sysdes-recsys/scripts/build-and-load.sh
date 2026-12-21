#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "$0")/.." && pwd)"
CLUSTER_NAME="${CLUSTER_NAME:-pulsefeed}"

echo "==> Building C# microservices Docker images..."
docker build -t pulsefeed/gateway-service:latest -f "$ROOT_DIR/services/GatewayService/Dockerfile" "$ROOT_DIR/services"
docker build -t pulsefeed/article-service:latest -f "$ROOT_DIR/services/ArticleService/Dockerfile" "$ROOT_DIR/services"
docker build -t pulsefeed/interaction-service:latest -f "$ROOT_DIR/services/InteractionService/Dockerfile" "$ROOT_DIR/services"
docker build -t pulsefeed/feed-service:latest -f "$ROOT_DIR/services/FeedService/Dockerfile" "$ROOT_DIR/services"
docker build -t pulsefeed/user-service:latest -f "$ROOT_DIR/services/UserService/Dockerfile" "$ROOT_DIR/services"

echo "==> Building Python RecSysService Docker image..."
docker build -t pulsefeed/recsys-service:latest -f "$ROOT_DIR/services/recsys-service/Dockerfile" "$ROOT_DIR"

echo "==> Loading all 6 images into kind cluster '$CLUSTER_NAME'..."
NODES=$(kind get nodes --name "$CLUSTER_NAME")
for img in \
  pulsefeed/gateway-service:latest \
  pulsefeed/article-service:latest \
  pulsefeed/interaction-service:latest \
  pulsefeed/feed-service:latest \
  pulsefeed/user-service:latest \
  pulsefeed/recsys-service:latest; do
  tarfile="/tmp/$(echo "$img" | tr '/:' '__').tar"
  docker save --platform linux/arm64 "$img" -o "$tarfile"
  for n in $NODES; do
    docker exec -i "$n" ctr -n k8s.io images import - < "$tarfile"
  done
  rm -f "$tarfile"
done

echo "==> All images built and loaded into kind!"
