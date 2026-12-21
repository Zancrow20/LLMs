"""Core recommendation models for PulseFeed:
- Classic 1: Content-Based Filtering (TF-IDF + cosine similarity)
- Classic 2: Item-Based Collaborative Filtering (sparse cosine co-occurrence)
- Classic 3: Matrix Factorization via TruncatedSVD
- Classic 4: Hybrid (weighted fusion + freshness decay + MMR diversity reranking)
- Heuristic 1: Popular / Trending (time-decayed click counts)
- Heuristic 2: Same-Category / Recently-Viewed baseline
"""

from __future__ import annotations

import math
import threading
import time
from collections import Counter, defaultdict
from datetime import datetime, timezone
from typing import Any

import numpy as np
from scipy import sparse
from sklearn.decomposition import TruncatedSVD
from sklearn.feature_extraction.text import TfidfVectorizer
from sklearn.preprocessing import normalize


def _parse_iso(ts: str | None) -> datetime:
    if not ts:
        return datetime.now(timezone.utc)
    try:
        return datetime.fromisoformat(ts.replace("Z", "+00:00"))
    except ValueError:
        return datetime.now(timezone.utc)


class RecSysEngine:
    def __init__(self) -> None:
        self._lock = threading.RLock()
        self.articles: dict[str, dict[str, Any]] = {}
        self.article_ids: list[str] = []
        self.article_to_idx: dict[str, int] = {}

        self.user_history: dict[str, list[str]] = defaultdict(list)
        self.user_to_idx: dict[str, int] = {}
        self.popularity: Counter[str] = Counter()
        self.category_articles: dict[str, list[str]] = defaultdict(list)

        # Fitted artifacts
        self.vectorizer: TfidfVectorizer | None = None
        self.tfidf_matrix: sparse.csr_matrix | None = None
        self.item_cf_sim: sparse.csr_matrix | None = None
        self.svd_user_factors: np.ndarray | None = None
        self.svd_item_factors: np.ndarray | None = None
        self.freshness_scores: np.ndarray | None = None
        self.pop_norm_scores: np.ndarray | None = None

        self.last_trained_at: str | None = None
        self.training_duration_sec: float = 0.0

    def fit(self, articles: list[dict[str, Any]], interactions: list[dict[str, Any]]) -> dict[str, Any]:
        t0 = time.perf_counter()
        with self._lock:
            self.articles = {a["articleId"]: dict(a) for a in articles}
            self.article_ids = sorted(self.articles.keys())
            self.article_to_idx = {aid: idx for idx, aid in enumerate(self.article_ids)}
            n_items = len(self.article_ids)

            self.user_history = defaultdict(list)
            self.popularity = Counter()
            self.category_articles = defaultdict(list)

            for aid in self.article_ids:
                cat = (self.articles[aid].get("category") or "general").lower()
                self.category_articles[cat].append(aid)

            # Weight interaction types
            type_weights = {
                "read_complete": 3.0,
                "bookmark": 2.5,
                "like": 2.0,
                "click": 1.0,
                "impression": 0.15,
            }

            user_item_weights: dict[tuple[str, str], float] = defaultdict(float)
            for inter in interactions:
                uid = inter["userId"]
                aid = inter["articleId"]
                if aid not in self.article_to_idx:
                    continue
                etype = (inter.get("eventType") or "click").lower()
                w = type_weights.get(etype, 1.0)
                user_item_weights[(uid, aid)] += w
                if etype != "impression":
                    self.user_history[uid].append(aid)
                    self.popularity[aid] += w

            # Deduplicate preserving chronological recency order
            for uid, hist in list(self.user_history.items()):
                seen: set[str] = set()
                dedup: list[str] = []
                for aid in hist:
                    if aid not in seen:
                        seen.add(aid)
                        dedup.append(aid)
                self.user_history[uid] = dedup

            # 1. Content-Based TF-IDF matrix
            corpus = []
            now = datetime.now(timezone.utc)
            fresh = np.zeros(n_items, dtype=np.float32)
            pop_arr = np.zeros(n_items, dtype=np.float32)

            for idx, aid in enumerate(self.article_ids):
                a = self.articles[aid]
                tags = " ".join(a.get("tags") or [])
                text = f"{a.get('title', '')} {a.get('title', '')} {a.get('abstract', '')} {a.get('category', '')} {a.get('subcategory', '')} {tags}"
                corpus.append(text)
                age_hours = max(0.0, (now - _parse_iso(a.get("publishedAt"))).total_seconds() / 3600.0)
                # Exponential decay with ~72h half-life
                fresh[idx] = math.exp(-0.0096 * min(age_hours, 720.0))
                pop_arr[idx] = math.log1p(self.popularity.get(aid, 0.0))

            self.vectorizer = TfidfVectorizer(
                max_features=10000,
                ngram_range=(1, 2),
                stop_words="english",
                sublinear_tf=True,
                min_df=2,
            )
            self.tfidf_matrix = normalize(self.vectorizer.fit_transform(corpus), norm="l2", axis=1).tocsr()
            self.freshness_scores = fresh
            max_pop = float(pop_arr.max()) if n_items > 0 and pop_arr.max() > 0 else 1.0
            self.pop_norm_scores = pop_arr / max_pop

            # Sort category lists by popularity + freshness for fast heuristic serving
            for cat, aids in self.category_articles.items():
                aids.sort(
                    key=lambda aid: (
                        self.pop_norm_scores[self.article_to_idx[aid]] * 0.7
                        + self.freshness_scores[self.article_to_idx[aid]] * 0.3
                    ),
                    reverse=True,
                )

            # 2. Item-Based Collaborative Filtering (sparse user-item matrix)
            users = sorted({uid for uid, _ in user_item_weights.keys()})
            self.user_to_idx = {uid: idx for idx, uid in enumerate(users)}
            n_users = len(users)

            if n_users > 1 and n_items > 1 and len(user_item_weights) > 0:
                rows = [self.user_to_idx[uid] for uid, _ in user_item_weights.keys()]
                cols = [self.article_to_idx[aid] for _, aid in user_item_weights.keys()]
                vals = [math.log1p(v) for v in user_item_weights.values()]
                ui_mat = sparse.csr_matrix((vals, (rows, cols)), shape=(n_users, n_items), dtype=np.float32)

                # Penalize very active users (IUF-like row normalization) then L2-normalize columns
                ui_user_norm = normalize(ui_mat, norm="l2", axis=1)
                ui_item_norm = normalize(ui_user_norm.tocsc(), norm="l2", axis=0)
                item_sim = (ui_item_norm.T @ ui_item_norm).tocsr()
                item_sim.setdiag(0.0)
                item_sim.eliminate_zeros()
                self.item_cf_sim = item_sim

                # 3. Matrix Factorization (TruncatedSVD)
                n_comp = min(48, min(n_users, n_items) - 1)
                if n_comp >= 4:
                    svd = TruncatedSVD(n_components=n_comp, random_state=42)
                    self.svd_user_factors = svd.fit_transform(ui_user_norm).astype(np.float32)
                    self.svd_item_factors = svd.components_.T.astype(np.float32)
                else:
                    self.svd_user_factors = None
                    self.svd_item_factors = None
            else:
                self.item_cf_sim = None
                self.svd_user_factors = None
                self.svd_item_factors = None

            self.training_duration_sec = round(time.perf_counter() - t0, 3)
            self.last_trained_at = datetime.now(timezone.utc).isoformat().replace("+00:00", "Z")
            return {
                "articles": n_items,
                "users": n_users,
                "interactions": len(interactions),
                "training_duration_sec": self.training_duration_sec,
                "last_trained_at": self.last_trained_at,
            }

    def record_online_interaction(self, user_id: str, article_id: str, event_type: str = "click") -> None:
        with self._lock:
            if article_id not in self.article_to_idx:
                return
            w = {"read_complete": 3.0, "bookmark": 2.5, "like": 2.0, "click": 1.0}.get(event_type, 0.2)
            self.popularity[article_id] += w
            if event_type != "impression":
                hist = self.user_history[user_id]
                if article_id in hist:
                    hist.remove(article_id)
                hist.append(article_id)
                if len(hist) > 60:
                    del hist[:-60]
            if self.pop_norm_scores is not None:
                idx = self.article_to_idx[article_id]
                self.pop_norm_scores[idx] = min(1.0, math.log1p(self.popularity[article_id]) / 6.0)

    def register_online_article(self, article: dict[str, Any]) -> None:
        """Incrementally adds newly published article to catalog and TF-IDF space (mitigates item cold start)."""
        with self._lock:
            aid = article["articleId"]
            if aid in self.article_to_idx:
                self.articles[aid] = dict(article)
                return
            self.articles[aid] = dict(article)
            idx = len(self.article_ids)
            self.article_ids.append(aid)
            self.article_to_idx[aid] = idx
            cat = (article.get("category") or "general").lower()
            self.category_articles[cat].insert(0, aid)

            if self.vectorizer is not None and self.tfidf_matrix is not None:
                tags = " ".join(article.get("tags") or [])
                text = f"{article.get('title', '')} {article.get('title', '')} {article.get('abstract', '')} {cat} {article.get('subcategory', '')} {tags}"
                vec = normalize(self.vectorizer.transform([text]), norm="l2", axis=1).tocsr()
                self.tfidf_matrix = sparse.vstack([self.tfidf_matrix, vec], format="csr")
            if self.freshness_scores is not None:
                self.freshness_scores = np.append(self.freshness_scores, np.float32(1.0))
            if self.pop_norm_scores is not None:
                self.pop_norm_scores = np.append(self.pop_norm_scores, np.float32(0.05))
            # Pad CF / SVD matrices with zero row/col for new cold-start item
            if self.item_cf_sim is not None:
                n = self.item_cf_sim.shape[0]
                zero_col = sparse.csr_matrix((n, 1), dtype=np.float32)
                zero_row = sparse.csr_matrix((1, n + 1), dtype=np.float32)
                self.item_cf_sim = sparse.vstack([sparse.hstack([self.item_cf_sim, zero_col]), zero_row], format="csr")
            if self.svd_item_factors is not None:
                self.svd_item_factors = np.vstack(
                    [self.svd_item_factors, np.zeros((1, self.svd_item_factors.shape[1]), dtype=np.float32)]
                )

    def _content_scores(self, hist_indices: list[int]) -> np.ndarray:
        n_items = len(self.article_ids)
        if not hist_indices or self.tfidf_matrix is None:
            return np.zeros(n_items, dtype=np.float32)
        # Recent interactions carry higher weight
        weights = np.linspace(0.5, 1.5, num=len(hist_indices), dtype=np.float32)
        profile = self.tfidf_matrix[hist_indices].T.dot(weights)
        norm = np.linalg.norm(profile)
        if norm > 0:
            profile = profile / norm
        scores = np.asarray(self.tfidf_matrix.dot(profile)).ravel().astype(np.float32)
        return np.clip(scores, 0.0, 1.0)

    def _item_cf_scores(self, hist_indices: list[int]) -> np.ndarray:
        n_items = len(self.article_ids)
        if not hist_indices or self.item_cf_sim is None:
            return np.zeros(n_items, dtype=np.float32)
        weights = np.linspace(0.6, 1.4, num=len(hist_indices), dtype=np.float32)
        raw = np.zeros(n_items, dtype=np.float32)
        for idx, w in zip(hist_indices, weights):
            if idx < self.item_cf_sim.shape[0]:
                row = self.item_cf_sim.getrow(idx)
                raw[row.indices] += row.data * w
        max_val = float(raw.max())
        if max_val > 0:
            raw /= max_val
        return raw

    def _svd_scores(self, user_id: str) -> np.ndarray:
        n_items = len(self.article_ids)
        if self.svd_user_factors is None or self.svd_item_factors is None:
            return np.zeros(n_items, dtype=np.float32)
        uidx = self.user_to_idx.get(user_id)
        if uidx is None:
            return np.zeros(n_items, dtype=np.float32)
        raw = self.svd_item_factors @ self.svd_user_factors[uidx]
        min_v, max_v = float(raw.min()), float(raw.max())
        if max_v > min_v:
            return ((raw - min_v) / (max_v - min_v)).astype(np.float32)
        return np.zeros(n_items, dtype=np.float32)

    def _popular_scores(self) -> np.ndarray:
        if self.pop_norm_scores is None or self.freshness_scores is None:
            return np.zeros(len(self.article_ids), dtype=np.float32)
        return (0.75 * self.pop_norm_scores + 0.25 * self.freshness_scores).astype(np.float32)

    def _diversify_rerank(
        self,
        candidate_indices: list[int],
        scores: np.ndarray,
        limit: int,
        max_per_category: int = 3,
    ) -> list[int]:
        """Greedy category-capped reranking to prevent filter bubbles / single-topic dominance."""
        selected: list[int] = []
        cat_counts: Counter[str] = Counter()
        overflow: list[int] = []

        for idx in candidate_indices:
            cat = (self.articles[self.article_ids[idx]].get("category") or "general").lower()
            if cat_counts[cat] < max_per_category:
                selected.append(idx)
                cat_counts[cat] += 1
                if len(selected) >= limit:
                    return selected
            else:
                overflow.append(idx)

        for idx in overflow:
            selected.append(idx)
            if len(selected) >= limit:
                break
        return selected

    def recommend(
        self,
        user_id: str,
        strategy: str = "hybrid",
        limit: int = 10,
        exclude_ids: set[str] | None = None,
    ) -> dict[str, Any]:
        t0 = time.perf_counter()
        strat = (strategy or "hybrid").lower()
        with self._lock:
            n_items = len(self.article_ids)
            if n_items == 0:
                return {
                    "userId": user_id,
                    "strategyRequested": strat,
                    "strategyUsed": "empty",
                    "isColdStart": True,
                    "inferenceMs": 0.0,
                    "items": [],
                }

            hist_aids = list(self.user_history.get(user_id, []))
            hist_indices = [self.article_to_idx[a] for a in hist_aids if a in self.article_to_idx]
            seen_set = set(hist_indices)
            if exclude_ids:
                for aid in exclude_ids:
                    if aid in self.article_to_idx:
                        seen_set.add(self.article_to_idx[aid])

            is_cold_start = len(hist_indices) == 0
            strategy_used = strat

            if strat == "popular":
                scores = self._popular_scores()
                reason = "heuristic:popular_trending"
            elif strat == "category":
                if hist_aids:
                    last_cat = (self.articles[hist_aids[-1]].get("category") or "general").lower()
                    scores = np.zeros(n_items, dtype=np.float32)
                    pop = self._popular_scores()
                    for aid in self.category_articles.get(last_cat, []):
                        idx = self.article_to_idx[aid]
                        scores[idx] = 0.5 + 0.5 * pop[idx]
                    reason = f"heuristic:same_category({last_cat})"
                else:
                    strategy_used = "popular_cold_start"
                    scores = self._popular_scores()
                    reason = "heuristic:cold_start_popular"
            elif is_cold_start and strat in {"content", "cf", "svd", "hybrid"}:
                # Cold-start user graceful handling -> Popular + Freshness baseline
                strategy_used = f"{strat}_cold_start_popular"
                scores = self._popular_scores()
                reason = "fallback:cold_start_popular_fresh"
            elif strat == "content":
                scores = self._content_scores(hist_indices)
                reason = "ml:content_tfidf_cosine"
            elif strat == "cf":
                scores = self._item_cf_scores(hist_indices)
                if float(scores.max()) <= 0.0:
                    scores = self._popular_scores()
                    strategy_used = "cf_sparse_fallback_popular"
                    reason = "fallback:cf_sparse_popular"
                else:
                    reason = "ml:item_based_cf"
            elif strat == "svd":
                scores = self._svd_scores(user_id)
                if float(scores.max()) <= 0.0:
                    scores = self._content_scores(hist_indices)
                    strategy_used = "svd_cold_fallback_content"
                    reason = "fallback:svd_to_content"
                else:
                    reason = "ml:svd_matrix_factorization"
            else:
                # Default: Hybrid (Content + Item-CF + SVD + Freshness/Popularity + Diversity)
                strategy_used = "hybrid"
                c_sc = self._content_scores(hist_indices)
                cf_sc = self._item_cf_scores(hist_indices)
                svd_sc = self._svd_scores(user_id)
                pop_sc = self._popular_scores()
                scores = 0.65 * c_sc + 0.20 * cf_sc + 0.05 * svd_sc + 0.10 * pop_sc
                reason = "ml:hybrid_content_cf_svd_fresh"

            # Mask already seen articles
            masked = scores.copy()
            for idx in seen_set:
                masked[idx] = -1.0

            pool_size = min(max(limit * 4, 40), n_items)
            top_k = np.argpartition(masked, -pool_size)[-pool_size:]
            top_k = top_k[np.argsort(masked[top_k])[::-1]]
            ranked = [int(i) for i in top_k if masked[i] >= 0.0]

            if strategy_used == "hybrid":
                chosen = self._diversify_rerank(ranked, masked, limit=limit, max_per_category=3)
            else:
                chosen = ranked[:limit]

            items = [
                {
                    "articleId": self.article_ids[idx],
                    "score": round(float(masked[idx]), 4),
                    "reason": reason,
                }
                for idx in chosen
            ]

            elapsed_ms = round((time.perf_counter() - t0) * 1000.0, 3)
            return {
                "userId": user_id,
                "strategyRequested": strat,
                "strategyUsed": strategy_used,
                "isColdStart": is_cold_start,
                "inferenceMs": elapsed_ms,
                "items": items,
            }

    def similar_articles(self, article_id: str, strategy: str = "content", limit: int = 5) -> dict[str, Any]:
        t0 = time.perf_counter()
        strat = (strategy or "content").lower()
        with self._lock:
            if article_id not in self.article_to_idx:
                return self.recommend(user_id="anonymous", strategy="popular", limit=limit)

            idx = self.article_to_idx[article_id]
            n_items = len(self.article_ids)
            used = strat

            if strat == "category":
                cat = (self.articles[article_id].get("category") or "general").lower()
                pop = self._popular_scores()
                scores = np.zeros(n_items, dtype=np.float32)
                for aid in self.category_articles.get(cat, []):
                    i = self.article_to_idx[aid]
                    scores[i] = 0.5 + 0.5 * pop[i]
                reason = f"heuristic:same_category({cat})"
            elif strat == "cf" and self.item_cf_sim is not None and idx < self.item_cf_sim.shape[0]:
                row = self.item_cf_sim.getrow(idx)
                scores = np.zeros(n_items, dtype=np.float32)
                scores[row.indices] = row.data
                if float(scores.max()) <= 0.0 and self.tfidf_matrix is not None:
                    scores = np.asarray(self.tfidf_matrix.dot(self.tfidf_matrix[idx].T).toarray()).ravel()
                    used = "cf_fallback_content"
                    reason = "fallback:content_tfidf_similar"
                else:
                    reason = "ml:item_cf_also_read"
            else:
                used = "content"
                scores = (
                    np.asarray(self.tfidf_matrix.dot(self.tfidf_matrix[idx].T).toarray()).ravel().astype(np.float32)
                    if self.tfidf_matrix is not None
                    else self._popular_scores()
                )
                reason = "ml:content_tfidf_similar"

            scores[idx] = -1.0
            top_k = np.argsort(scores)[::-1][:limit]
            items = [
                {
                    "articleId": self.article_ids[int(i)],
                    "score": round(float(scores[int(i)]), 4),
                    "reason": reason,
                }
                for i in top_k
                if scores[int(i)] > 0
            ]
            elapsed_ms = round((time.perf_counter() - t0) * 1000.0, 3)
            return {
                "userId": f"item:{article_id}",
                "strategyRequested": strat,
                "strategyUsed": used,
                "isColdStart": False,
                "inferenceMs": elapsed_ms,
                "items": items,
            }
