#!/usr/bin/env python3
"""Prepare real English news recommendation dataset for PulseFeed from
Microsoft MIND-small (MSN News English corpus):
  - News metadata (IDs, categories, subcategories, titles, abstracts): linxinyuan/mind (raw MIND news.tsv)
  - Real user click histories & impressions: mteb/mind_small (train.zip)

Outputs:
  - articles.jsonl
  - interactions.jsonl
  - dataset_meta.json
"""

from __future__ import annotations

import csv
import json
import random
import re
import zipfile
from collections import Counter, defaultdict
from datetime import datetime, timedelta, timezone
from pathlib import Path

DATA_DIR = Path(__file__).resolve().parent
RAW_MIND = DATA_DIR / "raw_mind"
OUT_ARTICLES = DATA_DIR / "articles.jsonl"
OUT_INTERACTIONS = DATA_DIR / "interactions.jsonl"
OUT_META = DATA_DIR / "dataset_meta.json"

MIND_CATEGORIES = [
    "foodanddrink", "games", "lifestyle", "weather", "kids", "entertainment",
    "middleeast", "news", "autos", "video", "travel", "music", "northamerica",
    "movies", "finance", "health", "sports", "tv",
]


def load_mind_news_catalog(news_tsv: Path) -> tuple[dict[str, dict], dict[str, str]]:
    """Load English MIND news catalog indexed by articleId and exact normalized title."""
    by_id: dict[str, dict] = {}
    title_to_id: dict[str, str] = {}

    csv.field_size_limit(10_000_000)
    with open(news_tsv, "r", encoding="utf-8", errors="replace") as fh:
        reader = csv.reader(fh, delimiter="\t")
        for row in reader:
            if len(row) < 5:
                continue
            aid = row[0].strip()
            cat_raw = row[1].strip()
            cat = MIND_CATEGORIES[int(cat_raw)] if cat_raw.isdigit() and int(cat_raw) < len(MIND_CATEGORIES) else cat_raw.lower()
            subcat = re.sub(r"^\d+", "", row[2].strip()).lower() or cat
            title = row[3].strip()
            abstract = row[4].strip()
            if not title:
                continue

            # Extract clean entity tags from column 6 if JSON present
            tags = [cat]
            if subcat and subcat != cat:
                tags.append(subcat)
            if len(row) > 6 and row[6].strip().startswith("["):
                try:
                    ents = json.loads(row[6])
                    for ent in ents[:4]:
                        lbl = str(ent.get("Label", "")).strip().lower()
                        if lbl and lbl not in tags:
                            tags.append(lbl)
                except Exception:
                    pass

            rec = {
                "articleId": aid,
                "title": title,
                "abstract": abstract[:420] if abstract else f"Latest {cat} coverage on {title}.",
                "category": cat,
                "subcategory": subcat,
                "author": f"MSN {cat.title()} Desk",
                "tags": tags[:6],
            }
            by_id[aid] = rec
            norm_title = title.strip().lower()
            if norm_title not in title_to_id:
                title_to_id[norm_title] = aid

    return by_id, title_to_id


def iter_mteb_behaviors(zip_path: Path):
    """Yield rows from mteb/mind_small train.zip (JSONL or JSON lines inside zip)."""
    with zipfile.ZipFile(zip_path, "r") as zf:
        names = [n for n in zf.namelist() if not n.endswith("/") and not n.startswith("__MACOSX")]
        print(f"Found files in {zip_path.name}: {names}")
        for name in names:
            with zf.open(name, "r") as fh:
                for raw_line in fh:
                    line = raw_line.decode("utf-8", errors="replace").strip()
                    if not line:
                        continue
                    try:
                        yield json.loads(line)
                    except json.JSONDecodeError:
                        continue


def parse_mind_english(max_users: int = 1000, max_articles: int = 2500) -> dict:
    news_tsv = RAW_MIND / "news_mind.tsv"
    train_zip = RAW_MIND / "train.zip"
    assert news_tsv.exists(), f"Missing {news_tsv}"
    assert train_zip.exists(), f"Missing {train_zip}"

    catalog_by_id, title_to_id = load_mind_news_catalog(news_tsv)
    print(f"Loaded {len(catalog_by_id)} English MIND news articles from {news_tsv.name}")

    # Collect per-user chronological click sequences (query history + positive clicks)
    user_sequences: list[tuple[str, list[str]]] = []
    art_freq: Counter[str] = Counter()
    seen_histories: set[tuple[str, ...]] = set()

    for idx, row in enumerate(iter_mteb_behaviors(train_zip)):
        query_titles = row.get("query") or []
        pos_titles = row.get("positive") or []
        if isinstance(query_titles, str):
            query_titles = [query_titles]
        if isinstance(pos_titles, str):
            pos_titles = [pos_titles]

        seq: list[str] = []
        seen_in_user: set[str] = set()
        for t in list(query_titles) + list(pos_titles):
            aid = title_to_id.get(str(t).strip().lower())
            if aid and aid not in seen_in_user:
                seen_in_user.add(aid)
                seq.append(aid)

        if len(seq) < 10:
            continue

        # Deduplicate identical user sessions (different impressions for the same user)
        sig = tuple(seq[:6])
        if sig in seen_histories:
            continue
        seen_histories.add(sig)

        uid = f"U{10000 + len(user_sequences)}"
        user_sequences.append((uid, seq[-35:]))
        for aid in seq[-35:]:
            art_freq[aid] += 1

        if len(user_sequences) >= max_users * 3:
            break

    # Pick top active users and top articles for a dense collaborative graph
    user_sequences.sort(key=lambda x: len(x[1]), reverse=True)
    selected_users = user_sequences[:max_users]

    selected_art_freq: Counter[str] = Counter()
    for _, seq in selected_users:
        for aid in seq:
            selected_art_freq[aid] += 1

    # Ensure every major category has plenty of articles + top interacted articles
    top_aids = {aid for aid, _ in selected_art_freq.most_common(max_articles)}

    # Guarantee coverage across the 8 main reader categories
    main_cats = ["news", "sports", "finance", "lifestyle", "entertainment", "health", "travel", "autos"]
    per_cat = Counter(catalog_by_id[aid]["category"] for aid in top_aids)
    for cat in main_cats:
        if per_cat[cat] < 80:
            for aid, rec in catalog_by_id.items():
                if rec["category"] == cat and aid not in top_aids:
                    top_aids.add(aid)
                    per_cat[cat] += 1
                    if per_cat[cat] >= 80:
                        break

    rng = random.Random(42)
    now = datetime.now(timezone.utc)
    articles_out = []
    for aid in sorted(top_aids):
        rec = dict(catalog_by_id[aid])
        age_hours = rng.uniform(1.0, 24.0 * 14.0)
        rec["publishedAt"] = (now - timedelta(hours=age_hours)).isoformat().replace("+00:00", "Z")
        articles_out.append(rec)

    interactions_out = []
    cat_counts: Counter[str] = Counter()
    for uid, seq in selected_users:
        filtered = [aid for aid in seq if aid in top_aids]
        if len(filtered) < 6:
            continue
        base_time = now - timedelta(days=10)
        for step, aid in enumerate(filtered):
            cat = catalog_by_id[aid]["category"]
            cat_counts[cat] += 1
            etype = "read_complete" if step % 3 == 0 else "click"
            interactions_out.append({
                "userId": uid,
                "articleId": aid,
                "eventType": etype,
                "category": cat,
                "dwellTimeSec": rng.randint(35, 110) if etype == "read_complete" else rng.randint(8, 28),
                "timestamp": (base_time + timedelta(hours=step * 4 + rng.uniform(0, 2))).isoformat().replace("+00:00", "Z"),
            })

    with open(OUT_ARTICLES, "w", encoding="utf-8") as fh:
        for art in articles_out:
            fh.write(json.dumps(art, ensure_ascii=False) + "\n")

    with open(OUT_INTERACTIONS, "w", encoding="utf-8") as fh:
        for inter in interactions_out:
            fh.write(json.dumps(inter, ensure_ascii=False) + "\n")

    meta = {
        "source": "Microsoft MIND-small (English MSN News: mteb/mind_small + linxinyuan/mind)",
        "raw_articles_total": len(catalog_by_id),
        "articles_count": len(articles_out),
        "users_count": len({x["userId"] for x in interactions_out}),
        "interactions_count": len(interactions_out),
        "categories": dict(cat_counts.most_common()),
        "generated_at": now.isoformat().replace("+00:00", "Z"),
    }
    OUT_META.write_text(json.dumps(meta, indent=2, ensure_ascii=False), encoding="utf-8")
    return meta


if __name__ == "__main__":
    print(json.dumps(parse_mind_english(), indent=2, ensure_ascii=False))
