"""Locust load testing suite for PulseFeed (Task 6.1, 6.2, 6.3).

Simulates:
1. ReaderUser (weight 6): Reads personalized feeds (hybrid/content/cf/popular/category),
   opens articles, queries similar articles, and emits impression/click/read_complete events -> Kafka.
2. PublisherUser (weight 1): Publishes breaking news articles -> PostgreSQL + Kafka articles.published.
3. BurstAbuserUser (weight 2): Uses X-RateLimit-Tier: strict to trigger Valkey Rate Limiter (HTTP 429)
   so Rate Limiter metrics light up clearly on Grafana dashboards.
"""

from __future__ import annotations

import json
import random
from pathlib import Path
from locust import HttpUser, between, task

DATA_DIR = Path(__file__).resolve().parents[1] / "data"

def _load_ids() -> tuple[list[str], list[str], list[str]]:
    users, articles, cats = [], [], []
    art_file = DATA_DIR / "articles.jsonl"
    int_file = DATA_DIR / "interactions.jsonl"
    if art_file.exists():
        for line in art_file.read_text(encoding="utf-8").splitlines()[:500]:
            if line.strip():
                row = json.loads(line)
                articles.append(row["articleId"])
                cats.append(row.get("category", "nyheder"))
    if int_file.exists():
        seen = set()
        for line in int_file.read_text(encoding="utf-8").splitlines()[:2000]:
            if line.strip():
                u = json.loads(line)["userId"]
                if u not in seen:
                    seen.add(u)
                    users.append(u)
    return (
        users or [f"U{i}" for i in range(10000, 10050)],
        articles or ["N45436"],
        list(set(cats)) or ["news", "sports", "finance", "lifestyle"],
    )


USER_IDS, ARTICLE_IDS, CATEGORIES = _load_ids()
STRATEGIES = ["hybrid", "hybrid", "hybrid", "content", "cf", "popular", "category"]


class ReaderUser(HttpUser):
    weight = 6
    wait_time = between(0.2, 0.8)

    def on_start(self) -> None:
        self.user_id = random.choice(USER_IDS)
        self.client_id = f"reader-{self.user_id}-{random.randint(1, 9999)}"

    @task(5)
    def browse_personalized_feed(self) -> None:
        strategy = random.choice(STRATEGIES)
        nocache = "true" if random.random() < 0.4 else "false"
        with self.client.get(
            f"/api/v1/feed/{self.user_id}?strategy={strategy}&limit=10&nocache={nocache}",
            headers={"X-Client-Id": self.client_id},
            name="/api/v1/feed/[userId]",
            catch_response=True,
        ) as resp:
            if resp.status_code == 200:
                resp.success()
                try:
                    data = resp.json()
                    items = data.get("items") or []
                    if items:
                        picked = random.choice(items[:5])
                        # Emit click + optional read_complete event -> Kafka
                        self.client.post(
                            "/api/v1/interactions",
                            json={
                                "userId": self.user_id,
                                "articleId": picked["articleId"],
                                "eventType": random.choice(["click", "click", "read_complete", "like"]),
                                "category": picked.get("category", "nyheder"),
                                "dwellTimeSec": random.randint(10, 120),
                                "recommendationStrategy": data.get("strategyUsed", strategy),
                            },
                            headers={"X-Client-Id": self.client_id},
                            name="/api/v1/interactions",
                        )
                except Exception:
                    pass
            elif resp.status_code == 429:
                resp.success()
            else:
                resp.failure(f"HTTP {resp.status_code}")

    @task(2)
    def read_article_and_similar(self) -> None:
        aid = random.choice(ARTICLE_IDS)
        self.client.get(
            f"/api/v1/articles/{aid}",
            headers={"X-Client-Id": self.client_id},
            name="/api/v1/articles/[id]",
        )
        self.client.get(
            f"/api/v1/articles/{aid}/similar?strategy={random.choice(['content', 'cf', 'category'])}&limit=5",
            headers={"X-Client-Id": self.client_id},
            name="/api/v1/articles/[id]/similar",
        )

    @task(1)
    def view_cold_start_user_feed(self) -> None:
        cold_user = f"U_NEW_{random.randint(100000, 999999)}"
        self.client.get(
            f"/api/v1/feed/{cold_user}?strategy=hybrid&limit=10",
            headers={"X-Client-Id": self.client_id},
            name="/api/v1/feed/[cold_start]",
        )


class PublisherUser(HttpUser):
    weight = 1
    wait_time = between(1.5, 3.0)

    @task
    def publish_breaking_article(self) -> None:
        cat = random.choice(CATEGORIES)
        rid = random.randint(1000000, 9999999)
        self.client.post(
            "/api/v1/articles",
            json={
                "articleId": f"NLIVE{rid}",
                "title": f"Breaking {cat} update #{rid}: real-time stream test",
                "abstract": f"Live published {cat} article testing Kafka EDA propagation into RecSys and MongoDB cold archive.",
                "category": cat,
                "subcategory": cat,
                "author": "live-newsroom",
                "tags": [cat, "breaking", "live"],
            },
            headers={"X-Client-Id": f"publisher-{rid % 10}"},
            name="/api/v1/articles [POST]",
        )


class RateLimitBurstUser(HttpUser):
    weight = 2
    wait_time = between(0.05, 0.15)

    @task
    def burst_strict_tier(self) -> None:
        # Triggers Valkey Rate Limiter (strict tier = 5 req / 10s -> 429 Too Many Requests)
        with self.client.get(
            "/api/v1/articles?limit=5",
            headers={"X-Client-Id": "burst-client-1", "X-RateLimit-Tier": "strict"},
            name="/api/v1/articles [rate-limit-burst]",
            catch_response=True,
        ) as resp:
            if resp.status_code in (200, 429):
                resp.success()
            else:
                resp.failure(f"Unexpected status {resp.status_code}")
