#!/usr/bin/env python3
"""Seed Microsoft MIND-small news articles, reader profiles & initial interactions into live PulseFeed Gateway."""

from __future__ import annotations

import json
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

BASE_URL = sys.argv[1] if len(sys.argv) > 1 else "http://localhost:8080"
DATA_DIR = Path(__file__).resolve().parents[1] / "data"


def post_json(path: str, payload: dict, client_id: str = "seeder") -> dict:
    data = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(
        f"{BASE_URL}{path}",
        data=data,
        headers={"Content-Type": "application/json", "X-Client-Id": client_id},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode("utf-8"))


def main() -> None:
    articles = [json.loads(line) for line in (DATA_DIR / "articles.jsonl").read_text(encoding="utf-8").splitlines() if line.strip()]
    interactions = [json.loads(line) for line in (DATA_DIR / "interactions.jsonl").read_text(encoding="utf-8").splitlines() if line.strip()]

    print(f"Seeding {len(articles)} articles into {BASE_URL}/api/v1/articles/batch ...")
    batch_size = 40
    total = 0
    for i in range(0, len(articles), batch_size):
        chunk = articles[i : i + batch_size]
        # Rotate client_id per chunk so seeding stays under per-client rate limits
        res = post_json("/api/v1/articles/batch", {"articles": chunk}, client_id=f"seeder-art-{i}")
        total += res.get("imported", 0)
    print(f"Imported {total} articles into PostgreSQL + Valkey + Kafka.")

    # Seed reader profiles into PostgreSQL (UserService)
    user_cats: dict[str, set[str]] = {}
    for inter in interactions:
        user_cats.setdefault(inter["userId"], set()).add(inter.get("category", "news"))
    users_payload = [
        {
            "userId": uid,
            "displayName": "User" if uid == "U10197" else f"Reader {uid}",
            "email": f"{uid.lower()}@pulsefeed.local",
            "preferredCategories": sorted(cats)[:5],
        }
        for uid, cats in sorted(user_cats.items())
    ]
    print(f"Seeding {len(users_payload)} reader profiles into {BASE_URL}/api/v1/users/batch ...")
    imported_users = 0
    for i in range(0, len(users_payload), 100):
        res = post_json("/api/v1/users/batch", {"users": users_payload[i : i + 100]}, client_id=f"seeder-usr-{i}")
        imported_users += res.get("imported", 0)
    print(f"Imported {imported_users} reader profiles into PostgreSQL users table.")

    print("Sending 120 sample user interactions through Kafka EDA pipeline...")
    sent = 0
    for idx, inter in enumerate(interactions[:120]):
        try:
            post_json(
                "/api/v1/interactions",
                {
                    "userId": inter["userId"],
                    "articleId": inter["articleId"],
                    "eventType": inter.get("eventType", "click"),
                    "category": inter.get("category", "news"),
                    "dwellTimeSec": inter.get("dwellTimeSec", 25),
                    "recommendationStrategy": "hybrid",
                },
                client_id=f"seeder-int-{idx // 40}",
            )
            sent += 1
        except urllib.error.HTTPError as e:
            if e.code == 429:
                time.sleep(1.5)
    print(f"Published {sent} interactions to Kafka user.interactions.")


if __name__ == "__main__":
    main()
