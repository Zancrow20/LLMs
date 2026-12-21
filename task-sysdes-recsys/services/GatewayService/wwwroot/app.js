(() => {
  const state = {
    userId: "U10197",
    strategy: "hybrid",
    strategyUsed: "hybrid",
    similarArticleId: null,
    similarStrategy: "content",
  };

  const clientId = `ui-session-${Math.floor(Math.random() * 100000)}`;

  function esc(str) {
    return String(str ?? "")
      .replaceAll("&", "&amp;")
      .replaceAll("<", "&lt;")
      .replaceAll(">", "&gt;")
      .replaceAll('"', "&quot;");
  }

  function toast(message) {
    const c = document.getElementById("toast-container");
    const el = document.createElement("div");
    el.className = "toast";
    el.textContent = message;
    c.appendChild(el);
    setTimeout(() => el.remove(), 3200);
  }

  async function apiFetch(url, options = {}) {
    const headers = { "X-Client-Id": clientId, ...(options.headers || {}) };
    const t0 = performance.now();
    const res = await fetch(url, { ...options, headers });
    const ms = Math.round(performance.now() - t0);

    const limit = res.headers.get("X-RateLimit-Limit");
    const rem = res.headers.get("X-RateLimit-Remaining");
    if (limit && rem !== null) {
      const rlEl = document.getElementById("rl-status");
      rlEl.textContent = `RL: ${rem}/${limit}`;
      rlEl.className = `pill pill-mono ${Number(rem) < 10 ? "pill-warn" : "pill-ok"}`;
    }

    const data = await res.json().catch(() => ({}));
    return { ok: res.ok, status: res.status, data, ms };
  }

  function currentUserId() {
    const custom = document.getElementById("custom-user").value.trim();
    return custom || document.getElementById("user-select").value;
  }

  async function loadGatewayHealth() {
    const el = document.getElementById("gw-status");
    try {
      const { ok, data } = await apiFetch("/health");
      if (ok) {
        el.textContent = `Gateway: ${data.pod || "healthy"}`;
        el.className = "pill pill-ok";
      } else {
        el.textContent = "Gateway: error";
        el.className = "pill pill-err";
      }
    } catch {
      el.textContent = "Gateway: offline";
      el.className = "pill pill-err";
    }
  }

  async function loadFeed() {
    state.userId = currentUserId();
    const nocache = document.getElementById("nocache-toggle").checked;
    const listEl = document.getElementById("feed-list");
    listEl.innerHTML = `<div class="empty-state">Загрузка персонализированной ленты (${esc(state.strategy)})...</div>`;

    const url = `/api/v1/feed/${encodeURIComponent(state.userId)}?strategy=${encodeURIComponent(state.strategy)}&limit=10&nocache=${nocache}`;
    const { ok, status, data, ms } = await apiFetch(url);

    if (!ok) {
      listEl.innerHTML = `<div class="empty-state">Ошибка HTTP ${status}: ${esc(JSON.stringify(data))}</div>`;
      return;
    }

    state.strategyUsed = data.strategyUsed || state.strategy;
    document.getElementById("tel-strategy").textContent = state.strategyUsed;
    document.getElementById("tel-cache").textContent = data.cacheHit ? "HIT (Valkey)" : "MISS";
    const fbEl = document.getElementById("tel-fallback");
    fbEl.textContent = data.fallbackUsed ? `YES (${data.fallbackReason || "valkey"})` : "No";
    fbEl.style.color = data.fallbackUsed ? "var(--amber)" : "var(--green)";
    document.getElementById("tel-latency").textContent = `${ms} ms`;
    document.getElementById("tel-count").textContent = String((data.items || []).length);

    if (!data.items || data.items.length === 0) {
      listEl.innerHTML = `<div class="empty-state">Нет статей для отображения.</div>`;
      return;
    }

    listEl.innerHTML = data.items.map((item) => {
      const dt = item.publishedAt ? new Date(item.publishedAt).toLocaleDateString("ru-RU", { day: "2-digit", month: "short", hour: "2-digit", minute: "2-digit" }) : "";
      return `
        <article class="article-card">
          <div class="article-meta">
            <div class="meta-left">
              <span class="cat-badge">${esc(item.category)}</span>
              ${item.subcategory && item.subcategory !== item.category ? `<span class="subcat-badge">${esc(item.subcategory)}</span>` : ""}
              <span class="reason-badge">${esc(dt)}</span>
            </div>
            <div class="meta-right">
              <span class="score-badge">score ${Number(item.score || 0).toFixed(4)}</span>
              <span class="reason-badge">${esc(item.reason)}</span>
            </div>
          </div>
          <h3 class="article-title">${esc(item.title)}</h3>
          <p class="article-abstract">${esc(item.abstract || "Без описания")}</p>
          <div class="article-actions">
            <button class="btn btn-secondary btn-sm" data-act="click" data-id="${esc(item.articleId)}" data-cat="${esc(item.category)}">Клик</button>
            <button class="btn btn-secondary btn-sm" data-act="read_complete" data-id="${esc(item.articleId)}" data-cat="${esc(item.category)}">Дочитал (65s)</button>
            <button class="btn btn-secondary btn-sm" data-act="like" data-id="${esc(item.articleId)}" data-cat="${esc(item.category)}">Лайк</button>
            <button class="btn btn-primary btn-sm" data-similar="${esc(item.articleId)}" data-title="${esc(item.title)}">Похожие статьи</button>
            <span class="article-id">${esc(item.articleId)}</span>
          </div>
        </article>
      `;
    }).join("");

    loadHistory();
  }

  async function sendInteraction(articleId, category, eventType) {
    const payload = {
      userId: currentUserId(),
      articleId,
      eventType,
      category,
      dwellTimeSec: eventType === "read_complete" ? 65 : 12,
      recommendationStrategy: state.strategyUsed,
    };
    const { ok, status } = await apiFetch("/api/v1/interactions", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload),
    });
    if (ok) {
      toast(`Kafka ← ${eventType} (${articleId}) | кэш ленты будет инвалидирован`);
      setTimeout(() => {
        loadHistory();
      }, 900);
    } else {
      toast(`Ошибка отправки события (HTTP ${status})`);
    }
  }

  async function loadHistory() {
    const uid = currentUserId();
    const { ok, data } = await apiFetch(`/api/v1/users/${encodeURIComponent(uid)}/history?limit=15`);
    const srcEl = document.getElementById("history-source");
    const listEl = document.getElementById("history-list");
    if (!ok) {
      srcEl.textContent = "err";
      return;
    }
    srcEl.textContent = data.source || "—";
    const ids = data.articleIds || [];
    if (ids.length === 0) {
      listEl.innerHTML = `<span class="muted">История пуста (Cold Start пользователь)</span>`;
    } else {
      listEl.innerHTML = ids.map((id) => `<span class="chip">${esc(id)}</span>`).join("");
    }
  }

  async function openSimilarModal(articleId, title) {
    state.similarArticleId = articleId;
    document.getElementById("similar-source-title").textContent = `${articleId} — ${title}`;
    document.getElementById("similar-modal").classList.remove("hidden");
    await loadSimilar();
  }

  async function loadSimilar() {
    const listEl = document.getElementById("similar-list");
    listEl.innerHTML = `<div class="empty-state">Поиск похожих статей (${esc(state.similarStrategy)})...</div>`;
    const url = `/api/v1/articles/${encodeURIComponent(state.similarArticleId)}/similar?strategy=${encodeURIComponent(state.similarStrategy)}&limit=5`;
    const { ok, data } = await apiFetch(url);
    if (!ok || !data.items) {
      listEl.innerHTML = `<div class="empty-state">Не удалось загрузить похожие статьи.</div>`;
      return;
    }
    listEl.innerHTML = data.items.map((item) => `
      <div class="article-card">
        <div class="article-meta">
          <div class="meta-left">
            <span class="cat-badge">${esc(item.category)}</span>
            <span class="reason-badge">${esc(item.articleId)}</span>
          </div>
          <div class="meta-right">
            <span class="score-badge">sim ${Number(item.score || 0).toFixed(4)}</span>
            <span class="reason-badge">${esc(item.reason)}</span>
          </div>
        </div>
        <h4 class="article-title">${esc(item.title)}</h4>
        <p class="article-abstract">${esc(item.abstract || "")}</p>
      </div>
    `).join("");
  }

  async function loadOfflineMetrics() {
    const { ok, data } = await apiFetch("/api/v1/recsys/metrics/offline");
    if (!ok || !data.strategies) return;

    const stats = data.train_stats || {};
    document.getElementById("metrics-subtitle").textContent =
      `Сплит: ${data.split} · Оценено пользователей: ${data.evaluated_users} · Статей: ${stats.articles} · Обучение: ${stats.training_duration_sec}s`;

    const entries = Object.entries(data.strategies);
    const higherBest = [
      "precision_at_5", "precision_at_10", "recall_at_5", "recall_at_10",
      "ndcg_at_5", "ndcg_at_10", "hit_rate_at_10", "catalog_coverage_at_10",
      "intra_list_diversity_at_10", "category_entropy_at_10"
    ];
    const maxMap = {};
    for (const k of higherBest) {
      maxMap[k] = Math.max(...entries.map(([, v]) => v[k] || 0));
    }
    const minLat = Math.min(...entries.map(([, v]) => v.avg_inference_ms || 999));

    const tbody = document.getElementById("metrics-tbody");
    tbody.innerHTML = entries.map(([name, m]) => `
      <tr>
        <td>${esc(name)}</td>
        ${higherBest.map((k) => {
          const isBest = m[k] === maxMap[k] && m[k] > 0;
          return `<td class="${isBest ? "best-cell" : ""}">${Number(m[k]).toFixed(4)}</td>`;
        }).join("")}
        <td class="${m.avg_inference_ms === minLat ? "best-cell" : ""}">${Number(m.avg_inference_ms).toFixed(3)}</td>
      </tr>
    `).join("");

    const maxNdcg = maxMap.ndcg_at_10 || 0.01;
    const maxCov = maxMap.catalog_coverage_at_10 || 0.1;
    document.getElementById("metrics-bars").innerHTML = `
      <div>
        <h4>NDCG@10 (качество ранжирования)</h4>
        <div class="bar-list">
          ${entries.map(([name, m]) => `
            <div class="bar-item">
              <div class="bar-label-row"><span>${esc(name)}</span><span>${m.ndcg_at_10.toFixed(4)}</span></div>
              <div class="bar-track"><div class="bar-fill" style="width:${Math.round((m.ndcg_at_10 / maxNdcg) * 100)}%"></div></div>
            </div>
          `).join("")}
        </div>
      </div>
      <div>
        <h4>Catalog Coverage@10 (защита от Popularity Bias)</h4>
        <div class="bar-list">
          ${entries.map(([name, m]) => `
            <div class="bar-item">
              <div class="bar-label-row"><span>${esc(name)}</span><span>${(m.catalog_coverage_at_10 * 100).toFixed(1)}%</span></div>
              <div class="bar-track"><div class="bar-fill" style="width:${Math.round((m.catalog_coverage_at_10 / maxCov) * 100)}%"></div></div>
            </div>
          `).join("")}
        </div>
      </div>
    `;
  }

  async function loadColdAnalytics() {
    const { ok, data } = await apiFetch("/api/v1/analytics/cold-stats");
    if (!ok) return;

    document.getElementById("cold-interactions").textContent = (data.totalInteractions ?? 0).toLocaleString("ru-RU");
    document.getElementById("cold-articles").textContent = (data.totalArchivedArticles ?? 0).toLocaleString("ru-RU");

    const evts = data.byEventType || [];
    const maxEvt = Math.max(1, ...evts.map((x) => x.count));
    document.getElementById("cold-events-bars").innerHTML = evts.map((x) => `
      <div class="bar-item">
        <div class="bar-label-row"><span>${esc(x.eventType)}</span><span>${x.count}</span></div>
        <div class="bar-track"><div class="bar-fill" style="width:${Math.round((x.count / maxEvt) * 100)}%"></div></div>
      </div>
    `).join("");

    const cats = (data.topCategories || []).slice(0, 8);
    const maxCat = Math.max(1, ...cats.map((x) => x.count));
    document.getElementById("cold-cats-bars").innerHTML = cats.map((x) => `
      <div class="bar-item">
        <div class="bar-label-row"><span>${esc(x.category)}</span><span>${x.count}</span></div>
        <div class="bar-track"><div class="bar-fill" style="width:${Math.round((x.count / maxCat) * 100)}%"></div></div>
      </div>
    `).join("");
  }

  async function runRateLimitBurst() {
    const out = document.getElementById("rl-results");
    out.innerHTML = `<span class="muted">Отправка 10 запросов...</span>`;
    const burstClient = `ui-burst-${Math.floor(Date.now() / 15000)}`;
    const chips = [];
    for (let i = 1; i <= 10; i++) {
      const res = await fetch("/api/v1/articles?limit=1", {
        headers: { "X-Client-Id": burstClient, "X-RateLimit-Tier": "strict" },
      });
      chips.push(`<span class="rl-chip ${res.status === 429 ? "rl-429" : "rl-200"}">#${i}: HTTP ${res.status}</span>`);
    }
    out.innerHTML = chips.join("");
    toast("Rate Limiter burst завершён — метрика 429 обновится в Grafana");
  }

  // Event bindings
  document.querySelectorAll(".tab-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      document.querySelectorAll(".tab-btn").forEach((b) => b.classList.remove("active"));
      document.querySelectorAll(".tab-panel").forEach((p) => p.classList.remove("active"));
      btn.classList.add("active");
      document.getElementById(`tab-${btn.dataset.tab}`).classList.add("active");
      if (btn.dataset.tab === "metrics") loadOfflineMetrics();
      if (btn.dataset.tab === "analytics") loadColdAnalytics();
    });
  });

  document.querySelectorAll(".strat-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      document.querySelectorAll(".strat-btn").forEach((b) => b.classList.remove("active"));
      btn.classList.add("active");
      state.strategy = btn.dataset.strategy;
      loadFeed();
    });
  });

  document.getElementById("user-select").addEventListener("change", () => {
    document.getElementById("custom-user").value = "";
    loadFeed();
  });

  document.getElementById("btn-refresh-feed").addEventListener("click", loadFeed);

  document.getElementById("btn-cold-user").addEventListener("click", () => {
    const uid = `U_COLD_${Math.floor(1000 + Math.random() * 9000)}`;
    document.getElementById("custom-user").value = uid;
    toast(`Создан Cold-Start читатель ${uid}`);
    loadFeed();
  });

  document.getElementById("feed-list").addEventListener("click", (e) => {
    const actBtn = e.target.closest("[data-act]");
    if (actBtn) {
      sendInteraction(actBtn.dataset.id, actBtn.dataset.cat, actBtn.dataset.act);
      return;
    }
    const simBtn = e.target.closest("[data-similar]");
    if (simBtn) {
      openSimilarModal(simBtn.dataset.similar, simBtn.dataset.title);
    }
  });

  document.querySelectorAll(".sim-strat-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      document.querySelectorAll(".sim-strat-btn").forEach((b) => b.classList.remove("active"));
      btn.classList.add("active");
      state.similarStrategy = btn.dataset.simStrategy;
      loadSimilar();
    });
  });

  document.getElementById("btn-close-modal").addEventListener("click", () => {
    document.getElementById("similar-modal").classList.add("hidden");
  });
  document.getElementById("similar-backdrop").addEventListener("click", () => {
    document.getElementById("similar-modal").classList.add("hidden");
  });

  document.getElementById("publish-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    const title = document.getElementById("pub-title").value.trim();
    const abstract = document.getElementById("pub-abstract").value.trim();
    const category = document.getElementById("pub-category").value;
    const tags = document.getElementById("pub-tags").value.split(",").map((s) => s.trim()).filter(Boolean);

    const { ok, data, status } = await apiFetch("/api/v1/articles", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ title, abstract, category, subcategory: category, author: "ui-editor", tags }),
    });
    if (ok) {
      toast(`Опубликована статья ${data.articleId} → PostgreSQL + Kafka + RecSys!`);
      document.getElementById("pub-title").value = "";
      document.getElementById("pub-abstract").value = "";
    } else {
      toast(`Ошибка публикации (HTTP ${status})`);
    }
  });

  document.getElementById("btn-reload-metrics").addEventListener("click", loadOfflineMetrics);
  document.getElementById("btn-reload-analytics").addEventListener("click", loadColdAnalytics);
  document.getElementById("btn-test-rl").addEventListener("click", runRateLimitBurst);

  // Initial load
  loadGatewayHealth();
  loadFeed();
})();
