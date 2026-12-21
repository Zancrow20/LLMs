"""PulseFeed RecSysService — FastAPI microservice with Kafka consumer, Valkey cache,
MongoDB snapshot integration, OpenTelemetry tracing, Prometheus ML/business metrics,
and deterministic chaos injection for Istio Circuit Breaker testing.
"""

from __future__ import annotations

import json
import logging
import os
import random
import socket
import threading
import time
from contextlib import asynccontextmanager
from pathlib import Path
from typing import Any

import redis
from confluent_kafka import Consumer
from fastapi import FastAPI, HTTPException, Query, Response
from opentelemetry import trace
from opentelemetry.exporter.otlp.proto.grpc.trace_exporter import OTLPSpanExporter
from opentelemetry.instrumentation.fastapi import FastAPIInstrumentor
from opentelemetry.sdk.resources import Resource
from opentelemetry.sdk.trace import TracerProvider
from opentelemetry.sdk.trace.export import BatchSpanProcessor
from prometheus_client import CONTENT_TYPE_LATEST, Counter, Gauge, Histogram, generate_latest
from pydantic import BaseModel

from app.evaluate import load_jsonl, run_evaluation
from app.models import RecSysEngine

# Structured JSON logging
class JsonFormatter(logging.Formatter):
    def format(self, record: logging.LogRecord) -> str:
        span = trace.get_current_span()
        ctx = span.get_span_context() if span else None
        payload = {
            "timestamp": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(record.created)),
            "level": record.levelname,
            "service": "recsys-service",
            "pod": socket.gethostname(),
            "logger": record.name,
            "message": record.getMessage(),
            "trace_id": f"{ctx.trace_id:032x}" if ctx and ctx.is_valid else "",
            "span_id": f"{ctx.span_id:016x}" if ctx and ctx.is_valid else "",
        }
        return json.dumps(payload, ensure_ascii=False)


handler = logging.StreamHandler()
handler.setFormatter(JsonFormatter())
logging.basicConfig(level=logging.INFO, handlers=[handler], force=True)
logger = logging.getLogger("recsys")

# Prometheus ML & Business Metrics
RECSYS_INFERENCE_SEC = Histogram(
    "recsys_inference_duration_seconds",
    "RecSys model inference latency in seconds",
    ["strategy"],
    buckets=(0.001, 0.003, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1.0, 2.5),
)
RECSYS_SERVED = Counter(
    "recsys_recommendations_served_total",
    "Total recommendation responses served",
    ["strategy", "is_cold_start"],
)
RECSYS_EMPTY = Counter(
    "recsys_empty_recommendations_total",
    "Count of empty recommendation lists returned",
    ["strategy"],
)
RECSYS_ONLINE_INTERACTIONS = Counter(
    "recsys_online_interactions_total",
    "Online user interactions consumed from Kafka by event type and strategy attribution",
    ["event_type", "strategy"],
)
RECSYS_KAFKA_CONSUMED = Counter(
    "pulsefeed_kafka_messages_consumed_total",
    "Kafka messages consumed by recsys-service",
    ["topic", "consumer_group"],
)
RECSYS_CATALOG_SIZE = Gauge("recsys_catalog_size", "Current number of articles indexed in RecSys")
RECSYS_ACTIVE_USERS = Gauge("recsys_active_users", "Current number of users with history in RecSys")
RECSYS_CHAOS_ENABLED = Gauge("recsys_chaos_enabled", "Whether chaos fault injection is active on this pod (0/1)")

# Runtime config
DATA_DIR = Path(os.getenv("RECSYS_DATA_DIR", "/app/data"))
VALKEY_HOST = os.getenv("VALKEY_HOST", "valkey.data.svc.cluster.local")
VALKEY_PORT = int(os.getenv("VALKEY_PORT", "6379"))
KAFKA_BOOTSTRAP = os.getenv("KAFKA_BOOTSTRAP_SERVERS", "kafka.data.svc.cluster.local:9092")
OTLP_ENDPOINT = os.getenv("OTEL_EXPORTER_OTLP_ENDPOINT", "http://otel-collector.observability.svc.cluster.local:4317")

engine = RecSysEngine()
offline_report: dict[str, Any] = {}
valkey_client: redis.Redis | None = None
stop_event = threading.Event()

chaos_state = {
    "enabled": False,
    "error_rate": 1.0,
    "delay_ms": 0,
    "status_code": 503,
}


class ChaosRequest(BaseModel):
    enabled: bool = True
    error_rate: float = 1.0
    delay_ms: int = 0
    status_code: int = 503


def _init_tracing() -> None:
    provider = TracerProvider(resource=Resource.create({"service.name": "recsys-service"}))
    exporter = OTLPSpanExporter(endpoint=OTLP_ENDPOINT, insecure=True)
    provider.add_span_processor(BatchSpanProcessor(exporter))
    trace.set_tracer_provider(provider)


def _load_initial_models() -> None:
    global offline_report
    articles_file = DATA_DIR / "articles.jsonl"
    interactions_file = DATA_DIR / "interactions.jsonl"
    offline_file = DATA_DIR / "offline_metrics.json"

    if articles_file.exists() and interactions_file.exists():
        articles = load_jsonl(articles_file)
        interactions = load_jsonl(interactions_file)
        stats = engine.fit(articles, interactions)
        RECSYS_CATALOG_SIZE.set(stats["articles"])
        RECSYS_ACTIVE_USERS.set(stats["users"])
        logger.info("RecSysEngine fitted: %s", json.dumps(stats))

        if offline_file.exists():
            offline_report = json.loads(offline_file.read_text(encoding="utf-8"))
        else:
            offline_report = run_evaluation(articles_file, interactions_file, None, max_eval_users=200)
    else:
        logger.warning("Dataset files not found in %s; starting with empty engine", DATA_DIR)


def _kafka_consumer_loop() -> None:
    conf = {
        "bootstrap.servers": KAFKA_BOOTSTRAP,
        "group.id": f"recsys-online-updater-{socket.gethostname()}",
        "auto.offset.reset": "latest",
        "enable.auto.commit": True,
    }
    while not stop_event.is_set():
        consumer = None
        try:
            consumer = Consumer(conf)
            consumer.subscribe(["user.interactions", "articles.published"])
            logger.info("RecSys Kafka consumer connected to %s", KAFKA_BOOTSTRAP)
            while not stop_event.is_set():
                msg = consumer.poll(0.5)
                if msg is None or msg.error():
                    continue
                topic = msg.topic()
                RECSYS_KAFKA_CONSUMED.labels(topic=topic, consumer_group="recsys-online-updater").inc()
                payload = json.loads(msg.value().decode("utf-8"))
                if topic == "user.interactions":
                    uid = payload.get("userId", "")
                    aid = payload.get("articleId", "")
                    etype = (payload.get("eventType") or "click").lower()
                    strat = (payload.get("recommendationStrategy") or "organic").lower()
                    if uid and aid:
                        engine.record_online_interaction(uid, aid, etype)
                        RECSYS_ONLINE_INTERACTIONS.labels(event_type=etype, strategy=strat).inc()
                        RECSYS_ACTIVE_USERS.set(len(engine.user_history))
                elif topic == "articles.published":
                    if payload.get("articleId"):
                        engine.register_online_article(payload)
                        RECSYS_CATALOG_SIZE.set(len(engine.article_ids))
        except Exception as exc:
            logger.warning("RecSys Kafka consumer loop error (retrying in 5s): %s", exc)
            time.sleep(5)
        finally:
            if consumer is not None:
                try:
                    consumer.close()
                except Exception:
                    pass


@asynccontextmanager
async def lifespan(_app: FastAPI):
    global valkey_client
    _init_tracing()
    _load_initial_models()
    try:
        valkey_client = redis.Redis(host=VALKEY_HOST, port=VALKEY_PORT, decode_responses=True, socket_timeout=1.0)
    except Exception:
        valkey_client = None

    t = threading.Thread(target=_kafka_consumer_loop, daemon=True)
    t.start()
    yield
    stop_event.set()


app = FastAPI(
    title="PulseFeed RecSysService",
    description="News Recommendation Microservice: Content-Based (TF-IDF), Item-Based CF, TruncatedSVD, Hybrid + Diversity Reranking, Popular & Same-Category Heuristics.",
    version="1.0.0",
    servers=[
        {"url": "/api/v1/recsys", "description": "Via PulseFeed API Gateway"},
        {"url": "/", "description": "Direct pod access"},
    ],
    lifespan=lifespan,
)
FastAPIInstrumentor.instrument_app(app, excluded_urls="/metrics,/health")


def _maybe_inject_chaos() -> None:
    if not chaos_state["enabled"]:
        return
    if chaos_state["delay_ms"] > 0:
        time.sleep(chaos_state["delay_ms"] / 1000.0)
    if random.random() <= chaos_state["error_rate"]:
        logger.error("Chaos fault injected on pod %s (HTTP %s)", socket.gethostname(), chaos_state["status_code"])
        raise HTTPException(
            status_code=chaos_state["status_code"],
            detail={"error": "chaos_fault_injected", "pod": socket.gethostname()},
        )


@app.get("/health")
def health() -> dict[str, Any]:
    return {
        "status": "degraded" if chaos_state["enabled"] else "healthy",
        "service": "recsys-service",
        "pod": socket.gethostname(),
        "articles": len(engine.article_ids),
        "users": len(engine.user_history),
        "chaos": chaos_state,
    }


@app.get("/metrics")
def metrics() -> Response:
    return Response(content=generate_latest(), media_type=CONTENT_TYPE_LATEST)


@app.get("/recommend/{user_id}")
def recommend(
    user_id: str,
    strategy: str = Query(default="hybrid", pattern="^(hybrid|content|cf|svd|popular|category)$"),
    limit: int = Query(default=10, ge=1, le=50),
) -> dict[str, Any]:
    _maybe_inject_chaos()
    t0 = time.perf_counter()

    # Enrich with live recent history from Valkey if available
    if valkey_client is not None:
        try:
            recent = valkey_client.lrange(f"user:{user_id}:recent", 0, 15)
            for aid in reversed(recent or []):
                engine.record_online_interaction(user_id, aid, "click")
        except Exception:
            pass

    res = engine.recommend(user_id=user_id, strategy=strategy, limit=limit)
    dur = time.perf_counter() - t0
    RECSYS_INFERENCE_SEC.labels(strategy=res["strategyUsed"]).observe(dur)
    RECSYS_SERVED.labels(strategy=res["strategyUsed"], is_cold_start=str(res["isColdStart"]).lower()).inc()
    if not res["items"]:
        RECSYS_EMPTY.labels(strategy=res["strategyUsed"]).inc()

    res["pod"] = socket.gethostname()
    return res


@app.get("/similar/{article_id}")
def similar(
    article_id: str,
    strategy: str = Query(default="content", pattern="^(content|cf|category)$"),
    limit: int = Query(default=5, ge=1, le=20),
) -> dict[str, Any]:
    _maybe_inject_chaos()
    t0 = time.perf_counter()
    res = engine.similar_articles(article_id=article_id, strategy=strategy, limit=limit)
    RECSYS_INFERENCE_SEC.labels(strategy=f"similar_{res['strategyUsed']}").observe(time.perf_counter() - t0)
    res["pod"] = socket.gethostname()
    return res


@app.get("/metrics/offline")
def get_offline_metrics() -> dict[str, Any]:
    return offline_report


@app.post("/admin/chaos")
def set_chaos(req: ChaosRequest) -> dict[str, Any]:
    chaos_state["enabled"] = req.enabled
    chaos_state["error_rate"] = max(0.0, min(1.0, req.error_rate))
    chaos_state["delay_ms"] = max(0, req.delay_ms)
    chaos_state["status_code"] = req.status_code
    RECSYS_CHAOS_ENABLED.set(1.0 if req.enabled else 0.0)
    logger.warning("Chaos state updated on pod %s: %s", socket.gethostname(), json.dumps(chaos_state))
    return {"pod": socket.gethostname(), "chaos": chaos_state}


@app.get("/admin/chaos")
def get_chaos() -> dict[str, Any]:
    return {"pod": socket.gethostname(), "chaos": chaos_state}


@app.post("/admin/retrain")
def retrain() -> dict[str, Any]:
    articles_file = DATA_DIR / "articles.jsonl"
    interactions_file = DATA_DIR / "interactions.jsonl"
    if not (articles_file.exists() and interactions_file.exists()):
        raise HTTPException(status_code=404, detail="Dataset files missing")
    stats = engine.fit(load_jsonl(articles_file), load_jsonl(interactions_file))
    RECSYS_CATALOG_SIZE.set(stats["articles"])
    RECSYS_ACTIVE_USERS.set(stats["users"])
    return {"pod": socket.gethostname(), "retrained": stats}
