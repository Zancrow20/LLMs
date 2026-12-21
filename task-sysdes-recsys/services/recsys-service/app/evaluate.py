"""Offline evaluation benchmark for PulseFeed RecSys strategies.
Chronological per-user 80/20 split -> Precision@K, Recall@K, NDCG@K, HitRate@K,
Catalog Coverage, Intra-List Diversity (ILD), Category Entropy, Avg Latency.
"""

from __future__ import annotations

import json
import math
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

import numpy as np

from app.models import RecSysEngine


def load_jsonl(path: Path) -> list[dict[str, Any]]:
    rows = []
    with open(path, "r", encoding="utf-8") as fh:
        for line in fh:
            line = line.strip()
            if line:
                rows.append(json.loads(line))
    return rows


def dcg_at_k(relevances: list[int], k: int) -> float:
    return sum(rel / math.log2(idx + 2) for idx, rel in enumerate(relevances[:k]))


def ndcg_at_k(recommended: list[str], relevant: set[str], k: int) -> float:
    if not relevant:
        return 0.0
    rels = [1 if aid in relevant else 0 for aid in recommended[:k]]
    ideal = sorted([1] * min(len(relevant), k), reverse=True)
    idcg = dcg_at_k(ideal, k)
    return dcg_at_k(rels, k) / idcg if idcg > 0 else 0.0


def category_entropy(aids: list[str], articles: dict[str, dict[str, Any]]) -> float:
    if not aids:
        return 0.0
    counts = Counter((articles[a].get("category") or "general") for a in aids if a in articles)
    total = sum(counts.values())
    if total == 0:
        return 0.0
    return -sum((c / total) * math.log2(c / total) for c in counts.values() if c > 0)


def intra_list_diversity(aids: list[str], engine: RecSysEngine) -> float:
    """1 - average pairwise cosine similarity of recommended TF-IDF vectors."""
    if len(aids) < 2 or engine.tfidf_matrix is None:
        return 0.0
    idxs = [engine.article_to_idx[a] for a in aids if a in engine.article_to_idx]
    if len(idxs) < 2:
        return 0.0
    sub = engine.tfidf_matrix[idxs]
    sim = (sub @ sub.T).toarray()
    n = len(idxs)
    upper_sum = (sim.sum() - np.trace(sim)) / (n * (n - 1))
    return float(max(0.0, 1.0 - upper_sum))


def run_evaluation(
    articles_path: Path,
    interactions_path: Path,
    output_path: Path | None = None,
    max_eval_users: int = 400,
) -> dict[str, Any]:
    articles = load_jsonl(articles_path)
    interactions = load_jsonl(interactions_path)

    # Chronological per-user split: first 80% train, last 20% test
    by_user: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for inter in interactions:
        by_user[inter["userId"]].append(inter)

    train_inters: list[dict[str, Any]] = []
    test_targets: dict[str, set[str]] = {}
    for uid, evts in by_user.items():
        evts.sort(key=lambda x: x.get("timestamp", ""))
        if len(evts) < 5:
            train_inters.extend(evts)
            continue
        split_idx = max(3, int(len(evts) * 0.8))
        train_inters.extend(evts[:split_idx])
        test_set = {e["articleId"] for e in evts[split_idx:]}
        if test_set:
            test_targets[uid] = test_set

    engine = RecSysEngine()
    fit_stats = engine.fit(articles, train_inters)

    eval_users = sorted(test_targets.keys())[:max_eval_users]
    strategies = ["popular", "category", "content", "cf", "svd", "hybrid"]
    results: dict[str, Any] = {}

    for strat in strategies:
        p5_list, p10_list = [], []
        r5_list, r10_list = [], []
        ndcg5_list, ndcg10_list = [], []
        hr10_list = []
        ild_list = []
        ent_list = []
        lat_list = []
        recommended_unique: set[str] = set()

        for uid in eval_users:
            rel = test_targets[uid]
            t0 = time.perf_counter()
            out = engine.recommend(uid, strategy=strat, limit=10)
            lat_list.append((time.perf_counter() - t0) * 1000.0)

            recs = [x["articleId"] for x in out["items"]]
            recommended_unique.update(recs)

            hits5 = sum(1 for a in recs[:5] if a in rel)
            hits10 = sum(1 for a in recs[:10] if a in rel)

            p5_list.append(hits5 / 5.0)
            p10_list.append(hits10 / 10.0)
            r5_list.append(hits5 / len(rel))
            r10_list.append(hits10 / len(rel))
            ndcg5_list.append(ndcg_at_k(recs, rel, 5))
            ndcg10_list.append(ndcg_at_k(recs, rel, 10))
            hr10_list.append(1.0 if hits10 > 0 else 0.0)
            ild_list.append(intra_list_diversity(recs, engine))
            ent_list.append(category_entropy(recs, engine.articles))

        results[strat] = {
            "precision_at_5": round(float(np.mean(p5_list)), 4),
            "precision_at_10": round(float(np.mean(p10_list)), 4),
            "recall_at_5": round(float(np.mean(r5_list)), 4),
            "recall_at_10": round(float(np.mean(r10_list)), 4),
            "ndcg_at_5": round(float(np.mean(ndcg5_list)), 4),
            "ndcg_at_10": round(float(np.mean(ndcg10_list)), 4),
            "hit_rate_at_10": round(float(np.mean(hr10_list)), 4),
            "catalog_coverage_at_10": round(len(recommended_unique) / max(len(articles), 1), 4),
            "intra_list_diversity_at_10": round(float(np.mean(ild_list)), 4),
            "category_entropy_at_10": round(float(np.mean(ent_list)), 4),
            "avg_inference_ms": round(float(np.mean(lat_list)), 3),
        }

    report = {
        "split": "chronological_80_20_per_user",
        "evaluated_users": len(eval_users),
        "train_stats": fit_stats,
        "strategies": results,
    }
    if output_path is not None:
        output_path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    return report


if __name__ == "__main__":
    base = Path(__file__).resolve().parents[3] / "data"
    out = base / "offline_metrics.json"
    rep = run_evaluation(base / "articles.jsonl", base / "interactions.jsonl", out)
    print(json.dumps(rep, indent=2, ensure_ascii=False))
