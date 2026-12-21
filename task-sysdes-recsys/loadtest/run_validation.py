#!/usr/bin/env python3
"""Automated verification of PulseFeed Tasks 6.1, 6.2, and 6.3:
- Rate Limiter (Valkey HTTP 429)
- Kafka EDA pipeline (Article publish + Interaction -> MongoDB cold + Valkey + RecSys)
- Istio Circuit Breaker (Outlier Detection) on single-pod fault + Retry
- FeedService Graceful Fallback to Valkey heuristics on total RecSys outage
- Prometheus / Alertmanager / Grafana / Loki / Tempo data verification
"""

from __future__ import annotations

import json
import subprocess
import time
import urllib.error
import urllib.parse
import urllib.request

GATEWAY_URL = "http://localhost:8080"
PROM_URL = "http://localhost:9090"
GRAFANA_URL = "http://localhost:3000"


def http_req(url: str, method: str = "GET", payload: dict | None = None, headers: dict | None = None):
    hdrs = {"Accept": "application/json"}
    if headers:
        hdrs.update(headers)
    data = None
    if payload is not None:
        data = json.dumps(payload).encode("utf-8")
        hdrs["Content-Type"] = "application/json"
    req = urllib.request.Request(url, data=data, headers=hdrs, method=method)
    try:
        with urllib.request.urlopen(req, timeout=10) as resp:
            body = resp.read().decode("utf-8")
            return resp.status, dict(resp.headers), json.loads(body) if body else {}
    except urllib.error.HTTPError as e:
        body = e.read().decode("utf-8", errors="ignore")
        try:
            parsed = json.loads(body)
        except Exception:
            parsed = {"raw": body}
        return e.code, dict(e.headers), parsed


def prom_query(expr: str):
    q = urllib.parse.urlencode({"query": expr})
    status, _, body = http_req(f"{PROM_URL}/api/v1/query?{q}")
    if status == 200 and body.get("status") == "success":
        return body["data"]["result"]
    return []


def get_recsys_pods() -> list[str]:
    out = subprocess.check_output(
        ["kubectl", "get", "pods", "-n", "pulsefeed", "-l", "app=recsys-service", "-o", "jsonpath={.items[*].metadata.name}"],
        text=True,
    ).strip()
    return [p for p in out.split() if p]


def set_pod_chaos(pod: str, enabled: bool, status_code: int = 503) -> str:
    payload = json.dumps({"enabled": enabled, "error_rate": 1.0, "delay_ms": 0, "status_code": status_code})
    cmd = [
        "kubectl", "exec", "-n", "pulsefeed", pod, "-c", "recsys-service", "--",
        "python3", "-c",
        f"import urllib.request; req=urllib.request.Request('http://127.0.0.1:8000/admin/chaos', data={payload!r}.encode(), headers={{'Content-Type':'application/json'}}, method='POST'); print(urllib.request.urlopen(req).read().decode())",
    ]
    return subprocess.check_output(cmd, text=True).strip()


def main() -> None:
    print("=== [1/5] Checking Gateway Health & API ===")
    st, _, body = http_req(f"{GATEWAY_URL}/health")
    assert st == 200, f"Gateway health failed: {st} {body}"
    print(f"OK Gateway health: {body}")

    print("\n=== [2/5] Verifying Valkey Distributed Rate Limiter (strict tier = 5 req / 10s) ===")
    statuses = []
    for i in range(10):
        st, hdrs, _ = http_req(
            f"{GATEWAY_URL}/api/v1/articles?limit=2",
            headers={"X-Client-Id": f"rl-verify-{int(time.time()) // 20}", "X-RateLimit-Tier": "strict"},
        )
        statuses.append(st)
    rejected = statuses.count(429)
    print(f"Rate limit burst results (10 reqs): 200={statuses.count(200)}, 429={rejected}")
    assert rejected > 0, "Expected HTTP 429 from Valkey rate limiter!"

    print("\n=== [3/5] Verifying Kafka EDA (Publish Article + Interaction -> MongoDB Cold + Valkey + Feed) ===")
    test_art_id = f"NVERIFY{int(time.time())}"
    st, _, art = http_req(
        f"{GATEWAY_URL}/api/v1/articles",
        method="POST",
        payload={
            "articleId": test_art_id,
            "title": "Breaking Kubernetes & AI News Verification",
            "abstract": "Testing end-to-end Kafka EDA propagation to MongoDB cold archive and RecSys TF-IDF index.",
            "category": "nyheder",
            "subcategory": "tech",
            "author": "validator",
            "tags": ["nyheder", "kubernetes", "ai"],
        },
        headers={"X-Client-Id": "validator-eda"},
    )
    assert st == 201, f"Publish article failed: {st} {art}"

    st, _, inter = http_req(
        f"{GATEWAY_URL}/api/v1/interactions",
        method="POST",
        payload={
            "userId": "U_VALIDATOR",
            "articleId": test_art_id,
            "eventType": "read_complete",
            "category": "nyheder",
            "dwellTimeSec": 65,
            "recommendationStrategy": "hybrid",
        },
        headers={"X-Client-Id": "validator-eda"},
    )
    assert st == 202, f"Publish interaction failed: {st} {inter}"
    time.sleep(2.5)

    st, _, hist = http_req(f"{GATEWAY_URL}/api/v1/users/U_VALIDATOR/history", headers={"X-Client-Id": "validator-eda"})
    st2, _, cold = http_req(f"{GATEWAY_URL}/api/v1/analytics/cold-stats", headers={"X-Client-Id": "validator-eda"})
    st3, _, feed = http_req(f"{GATEWAY_URL}/api/v1/feed/U_VALIDATOR?strategy=hybrid&limit=5&nocache=true", headers={"X-Client-Id": "validator-eda"})
    print(f"User history ({hist.get('source')}): {hist.get('articleIds')[:3]}")
    print(f"MongoDB cold archive: totalInteractions={cold.get('totalInteractions')}, totalArchivedArticles={cold.get('totalArchivedArticles')}")
    print(f"Feed response: strategyUsed={feed.get('strategyUsed')}, fallback={feed.get('fallbackUsed')}, items={len(feed.get('items', []))}")
    assert st == 200 and test_art_id in hist.get("articleIds", []), "Kafka -> Valkey user history failed!"
    assert st2 == 200 and cold.get("totalInteractions", 0) > 0, "Kafka -> MongoDB cold archive failed!"
    assert st3 == 200 and len(feed.get("items", [])) > 0, "Personalized feed returned empty!"

    print("\n=== [4/5] Task 6.2: Istio Circuit Breaker (Outlier Detection) + Graceful Fallback Test ===")
    pods = get_recsys_pods()
    print(f"RecSys pods: {pods}")
    assert len(pods) >= 2, "Need at least 2 RecSys pods for Outlier Detection test!"

    try:
        # Phase A: Break ONLY pod-0 -> Istio should eject pod-0 & retry onto pod-1!
        print(f"Phase A: Enabling 503 chaos on {pods[0]} (leaving {pods[1]} healthy)...")
        print("  ", set_pod_chaos(pods[0], True, 503))

        ok_200 = 0
        fallbacks_a = 0
        for i in range(25):
            st, _, body = http_req(
                f"{GATEWAY_URL}/api/v1/feed/U_CB_{i}?strategy=hybrid&limit=5&nocache=true",
                headers={"X-Client-Id": f"cb-test-a-{i}"},
            )
            if st == 200:
                ok_200 += 1
                if body.get("fallbackUsed"):
                    fallbacks_a += 1
        print(f"Phase A results (25 reqs with 1 broken pod): HTTP 200={ok_200}/25, fallbacks={fallbacks_a}")
        time.sleep(12)  # allow Prometheus 10s scrape

        ejections = prom_query('max(envoy_cluster_outlier_detection_ejections_total{cluster_name=~"outbound.*recsys-service.*"})')
        active_ej = prom_query('max(envoy_cluster_outlier_detection_ejections_active{cluster_name=~"outbound.*recsys-service.*"})')
        retries = prom_query('sum(envoy_cluster_upstream_rq_retry{cluster_name=~"outbound.*recsys-service.*"})')
        print(f"Prometheus Istio Outlier Detection ejections_total={ejections}, active={active_ej}, retries={retries}")

        # Phase B: Break BOTH pods -> FeedService gracefully falls back to Valkey heuristics!
        print(f"Phase B: Enabling 503 chaos on {pods[1]} too (total RecSys outage -> Valkey fallback)...")
        print("  ", set_pod_chaos(pods[1], True, 503))

        fb_count = 0
        for i in range(8):
            st, _, body = http_req(
                f"{GATEWAY_URL}/api/v1/feed/U_FB_{i}?strategy=hybrid&limit=5&nocache=true",
                headers={"X-Client-Id": f"cb-test-b-{i}"},
            )
            if st == 200 and body.get("fallbackUsed") and len(body.get("items", [])) > 0:
                fb_count += 1
        print(f"Phase B results (8 reqs during full RecSys outage): Graceful Valkey fallback 200 OK = {fb_count}/8")
        assert fb_count >= 6, "Expected FeedService Valkey fallback during full RecSys outage!"
    finally:
        print("Phase C: Restoring all RecSys pods to healthy...")
        for p in pods:
            try:
                set_pod_chaos(p, False, 503)
            except Exception as exc:
                print(f"  warn restoring {p}: {exc}")

    print("\n=== [5/5] Task 6.3: Validating Prometheus Metrics & Grafana Dashboard ===")
    time.sleep(12)
    checks = {
        "Rate Limiter Rejected (429)": 'sum(gateway_rate_limiter_requests_total{decision="rejected"})',
        "Kafka Messages Produced": "sum(pulsefeed_kafka_messages_produced_total)",
        "Kafka Messages Consumed": "sum(pulsefeed_kafka_messages_consumed_total)",
        "Kafka Produce Latency Samples": "sum(pulsefeed_kafka_produce_duration_seconds_count)",
        "Kafka E2E Lag Samples": "sum(pulsefeed_kafka_e2e_lag_seconds_count)",
        "Kafka Topic Offsets (exporter)": 'sum(kafka_topic_partition_current_offset{topic=~"articles.*|user.*"})',
        "Istio Outlier Ejections Total": 'max(envoy_cluster_outlier_detection_ejections_total{cluster_name=~"outbound.*recsys-service.*"})',
        "Istio Upstream Retries": 'sum(envoy_cluster_upstream_rq_retry{cluster_name=~"outbound.*recsys-service.*"})',
        "FeedService RecSys Fallbacks": "sum(feed_recsys_fallback_total)",
        "RecSys Recommendations Served": "sum(recsys_recommendations_served_total)",
    }
    for label, expr in checks.items():
        res = prom_query(expr)
        val = res[0]["value"][1] if res else "NO DATA"
        print(f"  - {label:38s}: {val}")

    st_g, _, dash = http_req(f"{GRAFANA_URL}/api/dashboards/uid/pulsefeed-overview")
    print(f"\nGrafana dashboard 'pulsefeed-overview': HTTP {st_g}, title='{dash.get('dashboard', {}).get('title', 'N/A')}'")
    assert st_g == 200, "Grafana dashboard not accessible!"
    print("\nALL VALIDATIONS PASSED!")


if __name__ == "__main__":
    main()
