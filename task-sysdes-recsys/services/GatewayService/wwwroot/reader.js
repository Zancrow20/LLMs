(() => {
  const CAT_LABELS = {
    news: "Главное",
    sports: "Спорт",
    finance: "Экономика",
    lifestyle: "Стиль жизни",
    entertainment: "Шоу и кино",
    health: "Здоровье",
    travel: "Путешествия",
    autos: "Авто",
    foodanddrink: "Еда",
    movies: "Кино",
    tv: "ТВ",
    music: "Музыка",
    weather: "Погода",
    video: "Видео",
  };

  const READER_ID = "U10197";

  const state = {
    userId: READER_ID,
    section: "for-you",
    strategyUsed: "hybrid",
    articlesById: new Map(),
    likedIds: [],
    bookmarkIds: [],
    readIds: [],
    activeArticle: null,
    readTimer: null,
  };

  const clientId = `reader-portal-${Math.floor(Math.random() * 100000)}`;

  function esc(str) {
    return String(str ?? "")
      .replaceAll("&", "&amp;")
      .replaceAll("<", "&lt;")
      .replaceAll(">", "&gt;")
      .replaceAll('"', "&quot;");
  }

  function catLabel(cat) {
    const key = (cat || "news").toLowerCase();
    return CAT_LABELS[key] || key;
  }

  function formatDate(iso) {
    if (!iso) return "";
    return new Date(iso).toLocaleDateString("ru-RU", {
      day: "numeric",
      month: "long",
      hour: "2-digit",
      minute: "2-digit",
    });
  }

  function showToast(msg) {
    const box = document.getElementById("reader-toast");
    box.innerHTML = `<div class="reader-toast-msg">${esc(msg)}</div>`;
    setTimeout(() => { box.innerHTML = ""; }, 2600);
  }

  async function api(url, opts = {}) {
    const res = await fetch(url, {
      ...opts,
      headers: { "X-Client-Id": clientId, ...(opts.headers || {}) },
    });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    return res.json();
  }

  function storageKey(kind) {
    return `pf_mind_${kind}_${state.userId}`;
  }

  function loadLocalLists() {
    state.likedIds = JSON.parse(localStorage.getItem(storageKey("liked")) || "[]");
    state.bookmarkIds = JSON.parse(localStorage.getItem(storageKey("bookmarks")) || "[]");
    state.readIds = JSON.parse(localStorage.getItem(storageKey("read")) || "[]");
    updateNavCounts();
  }

  function saveLocalLists() {
    localStorage.setItem(storageKey("liked"), JSON.stringify(state.likedIds));
    localStorage.setItem(storageKey("bookmarks"), JSON.stringify(state.bookmarkIds));
    localStorage.setItem(storageKey("read"), JSON.stringify(state.readIds));
    updateNavCounts();
  }

  function updateNavCounts() {
    document.getElementById("cnt-like").textContent = state.likedIds.length ? String(state.likedIds.length) : "";
    document.getElementById("cnt-bookmark").textContent = state.bookmarkIds.length ? String(state.bookmarkIds.length) : "";
    document.getElementById("cnt-read").textContent = state.readIds.length ? String(state.readIds.length) : "";
  }

  function mergeUnique(primary, secondary) {
    const out = [];
    const seen = new Set();
    for (const id of [...primary, ...secondary]) {
      if (id && !seen.has(id)) {
        seen.add(id);
        out.push(id);
      }
    }
    return out;
  }

  async function hydrateIds(ids) {
    if (!ids || ids.length === 0) return [];
    const articles = await api("/api/v1/articles/lookup", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(ids),
    });
    (articles || []).forEach((a) => state.articlesById.set(a.articleId, a));
    return articles || [];
  }

  async function syncPersonalListsFromBackend() {
    loadLocalLists();
    try {
      const [likesRes, bookmarksRes, readsRes] = await Promise.all([
        api(`/api/v1/users/${encodeURIComponent(state.userId)}/history?eventType=like&limit=30`),
        api(`/api/v1/users/${encodeURIComponent(state.userId)}/history?eventType=bookmark&limit=30`),
        api(`/api/v1/users/${encodeURIComponent(state.userId)}/history?limit=30`),
      ]);
      state.likedIds = mergeUnique(state.likedIds, likesRes.articleIds || []);
      state.bookmarkIds = mergeUnique(state.bookmarkIds, bookmarksRes.articleIds || []);
      state.readIds = mergeUnique(state.readIds, readsRes.articleIds || []);
      saveLocalLists();
    } catch { /* keep local state */ }
    await Promise.all([renderBookmarksRail(), loadRecentRail()]);
  }

  async function trackInteraction(article, eventType, dwellTimeSec = 10) {
    try {
      await api("/api/v1/interactions", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          userId: state.userId,
          articleId: article.articleId,
          eventType,
          category: article.category || "news",
          dwellTimeSec,
          recommendationStrategy: state.strategyUsed,
        }),
      });
    } catch { /* silent background telemetry */ }
  }

  function isBookmarked(id) {
    return state.bookmarkIds.includes(id);
  }

  function isLiked(id) {
    return state.likedIds.includes(id);
  }

  async function toggleBookmark(article) {
    if (isBookmarked(article.articleId)) {
      state.bookmarkIds = state.bookmarkIds.filter((id) => id !== article.articleId);
      saveLocalLists();
      try {
        await api(`/api/v1/users/${encodeURIComponent(state.userId)}/reactions/bookmark/${encodeURIComponent(article.articleId)}`, { method: "DELETE" });
      } catch { /* best effort */ }
      showToast("Удалено из избранного");
    } else {
      state.bookmarkIds = mergeUnique([article.articleId], state.bookmarkIds);
      saveLocalLists();
      await trackInteraction(article, "bookmark", 20);
      showToast("Добавлено в «Избранное»");
    }
    await renderBookmarksRail();
    if (state.section === "my:bookmark") {
      const items = await hydrateIds(state.bookmarkIds);
      renderStories(items, "В избранном пока пусто. Нажмите ☆ на карточке, чтобы сохранить статью.");
    }
  }

  async function toggleLike(article) {
    if (isLiked(article.articleId)) {
      state.likedIds = state.likedIds.filter((id) => id !== article.articleId);
      saveLocalLists();
      try {
        await api(`/api/v1/users/${encodeURIComponent(state.userId)}/reactions/like/${encodeURIComponent(article.articleId)}`, { method: "DELETE" });
      } catch { /* best effort */ }
      showToast("Убрано из «Любимого»");
    } else {
      state.likedIds = mergeUnique([article.articleId], state.likedIds);
      saveLocalLists();
      await trackInteraction(article, "like", 25);
      showToast("Добавлено в «Любимое» — учтём в рекомендациях");
    }
    if (state.section === "my:like") {
      const items = await hydrateIds(state.likedIds);
      renderStories(items, "Вы ещё не ставили лайки. Нажмите ♡ на любой понравившейся статье.");
    }
  }

  async function renderBookmarksRail() {
    const el = document.getElementById("bookmarks-rail");
    if (state.bookmarkIds.length === 0) {
      el.innerHTML = `<div class="muted">Нажмите ☆ на статье, чтобы сохранить её в избранное</div>`;
      return;
    }
    try {
      const articles = await hydrateIds(state.bookmarkIds.slice(0, 5));
      el.innerHTML = articles.map((a) => `
        <div class="rail-item" data-open="${esc(a.articleId)}">
          <div class="rail-item-cat">${esc(catLabel(a.category))}</div>
          <div class="rail-item-title">${esc(a.title)}</div>
        </div>
      `).join("");
    } catch {
      el.innerHTML = `<div class="muted">Закладки временно недоступны</div>`;
    }
  }

  async function loadTrendingRail() {
    const el = document.getElementById("trending-rail");
    try {
      const data = await api(`/api/v1/feed/${encodeURIComponent(state.userId)}?strategy=popular&limit=5`);
      const items = data.items || [];
      el.innerHTML = items.map((a) => {
        state.articlesById.set(a.articleId, a);
        return `
          <div class="rail-item" data-open="${esc(a.articleId)}">
            <div class="rail-item-cat">${esc(catLabel(a.category))}</div>
            <div class="rail-item-title">${esc(a.title)}</div>
          </div>
        `;
      }).join("");
    } catch {
      el.innerHTML = `<div class="muted">Не удалось загрузить популярное</div>`;
    }
  }

  async function loadRecentRail() {
    const el = document.getElementById("recent-rail");
    try {
      const hist = await api(`/api/v1/users/${encodeURIComponent(state.userId)}/history?limit=10`);
      const merged = mergeUnique(state.readIds, hist.articleIds || []);
      state.readIds = merged;
      saveLocalLists();

      if (merged.length === 0) {
        el.innerHTML = `<div class="muted">Откройте любую статью, и она появится здесь</div>`;
        return;
      }
      const articles = await hydrateIds(merged.slice(0, 5));
      el.innerHTML = articles.map((a) => `
        <div class="rail-item" data-open="${esc(a.articleId)}">
          <div class="rail-item-cat">${esc(catLabel(a.category))}</div>
          <div class="rail-item-title">${esc(a.title)}</div>
        </div>
      `).join("");
    } catch {
      el.innerHTML = `<div class="muted">История временно недоступна</div>`;
    }
  }

  function renderStories(items, emptyMessage = "В этом разделе пока нет статей.") {
    const heroSlot = document.getElementById("hero-slot");
    const grid = document.getElementById("stories-grid");

    if (!items || items.length === 0) {
      heroSlot.innerHTML = "";
      grid.innerHTML = `<div class="loading-box">${esc(emptyMessage)}</div>`;
      return;
    }

    items.forEach((a) => state.articlesById.set(a.articleId, a));

    const isPersonal = state.section.startsWith("my:");
    const hero = isPersonal ? null : items[0];
    const rest = isPersonal ? items : items.slice(1);

    if (hero) {
      const heroLiked = isLiked(hero.articleId);
      const heroSaved = isBookmarked(hero.articleId);
      heroSlot.innerHTML = `
        <article class="hero-card" data-open="${esc(hero.articleId)}">
          <div class="story-top">
            <span class="badge">${esc(catLabel(hero.category))}</span>
            <span class="time-text">${esc(formatDate(hero.publishedAt))}</span>
          </div>
          <h2>${esc(hero.title)}</h2>
          <p>${esc(hero.abstract || "Open article to read details and related stories.")}</p>
          <div class="story-footer">
            <span>${esc(hero.author || "MSN News Desk")}</span>
            <div class="card-btns">
              <button class="mini-btn ${heroLiked ? "active" : ""}" data-like="${esc(hero.articleId)}">${heroLiked ? "♥" : "♡"} Нравится</button>
              <button class="mini-btn ${heroSaved ? "active" : ""}" data-save="${esc(hero.articleId)}">${heroSaved ? "★" : "☆"} Избранное</button>
            </div>
          </div>
        </article>
      `;
    } else {
      heroSlot.innerHTML = "";
    }

    grid.innerHTML = rest.map((a) => {
      const liked = isLiked(a.articleId);
      const saved = isBookmarked(a.articleId);
      return `
        <article class="story-card" data-open="${esc(a.articleId)}">
          <div class="story-top">
            <span class="badge">${esc(catLabel(a.category))}</span>
            <span class="time-text">${esc(formatDate(a.publishedAt))}</span>
          </div>
          <h3>${esc(a.title)}</h3>
          <p>${esc(a.abstract || "Open article to read more.")}</p>
          <div class="story-footer">
            <span>${esc(a.author || "News Desk")}</span>
            <div class="card-btns">
              <button class="mini-btn ${liked ? "active" : ""}" data-like="${esc(a.articleId)}">${liked ? "♥" : "♡"}</button>
              <button class="mini-btn ${saved ? "active" : ""}" data-save="${esc(a.articleId)}">${saved ? "★" : "☆"}</button>
            </div>
          </div>
        </article>
      `;
    }).join("");
  }

  function setActiveSection(section) {
    state.section = section;
    document.querySelectorAll(".cat-link").forEach((b) => {
      b.classList.toggle("active", b.dataset.section === section);
    });
    document.querySelectorAll(".dropdown-item").forEach((b) => {
      b.classList.toggle("active", b.dataset.section === section);
    });
    loadMainFeed();
  }

  async function loadMainFeed() {
    const titleEl = document.getElementById("section-title");
    const subEl = document.getElementById("section-subtitle");
    document.getElementById("stories-grid").innerHTML = `<div class="loading-box">Загружаем материалы...</div>`;

    try {
      if (state.section === "for-you") {
        titleEl.textContent = "Персональная подборка";
        subEl.textContent = "Подстраивается под прочитанные вами материалы и сохраняет баланс рубрик";
        const data = await api(`/api/v1/feed/${encodeURIComponent(state.userId)}?strategy=hybrid&limit=11&nocache=true`);
        state.strategyUsed = data.strategyUsed || "hybrid";
        renderStories(data.items || []);
      } else if (state.section === "trending") {
        titleEl.textContent = "Популярное сегодня";
        subEl.textContent = "Материалы с наибольшим интересом читателей прямо сейчас";
        const data = await api(`/api/v1/feed/${encodeURIComponent(state.userId)}?strategy=popular&limit=11`);
        state.strategyUsed = data.strategyUsed || "popular";
        renderStories(data.items || []);
      } else if (state.section === "my:like") {
        titleEl.textContent = "Любимые статьи";
        subEl.textContent = "Материалы, которые вы отметили лайком ♥";
        const res = await api(`/api/v1/users/${encodeURIComponent(state.userId)}/history?eventType=like&limit=30`);
        const ids = mergeUnique(state.likedIds, res.articleIds || []);
        state.likedIds = ids;
        saveLocalLists();
        const items = await hydrateIds(ids);
        renderStories(items, "Вы ещё не ставили лайки. Нажмите ♡ на любой понравившейся статье.");
      } else if (state.section === "my:bookmark") {
        titleEl.textContent = "Избранное";
        subEl.textContent = "Сохранённые вами статьи для чтения позже ★";
        const res = await api(`/api/v1/users/${encodeURIComponent(state.userId)}/history?eventType=bookmark&limit=30`);
        const ids = mergeUnique(state.bookmarkIds, res.articleIds || []);
        state.bookmarkIds = ids;
        saveLocalLists();
        const items = await hydrateIds(ids);
        renderStories(items, "В избранном пока пусто. Нажмите ☆ на карточке, чтобы сохранить статью.");
      } else if (state.section === "my:read") {
        titleEl.textContent = "Прочитанное";
        subEl.textContent = "История открытых и дочитанных вами материалов ✓";
        const [doneRes, histRes] = await Promise.all([
          api(`/api/v1/users/${encodeURIComponent(state.userId)}/history?eventType=read_complete&limit=30`),
          api(`/api/v1/users/${encodeURIComponent(state.userId)}/history?limit=30`),
        ]);
        const ids = mergeUnique(state.readIds, mergeUnique(doneRes.articleIds || [], histRes.articleIds || []));
        state.readIds = ids;
        saveLocalLists();
        const items = await hydrateIds(ids);
        renderStories(items, "История чтения пока пуста. Откройте любую новость из ленты.");
      } else if (state.section.startsWith("cat:")) {
        const cat = state.section.slice(4);
        titleEl.textContent = catLabel(cat);
        subEl.textContent = `Свежие материалы рубрики «${catLabel(cat)}»`;
        const data = await api(`/api/v1/articles?category=${encodeURIComponent(cat)}&limit=11`);
        state.strategyUsed = "editorial_category";
        renderStories(data.items || []);
      }
    } catch {
      document.getElementById("stories-grid").innerHTML = `<div class="loading-box">Не удалось загрузить материалы. Попробуйте обновить страницу.</div>`;
    }
  }

  async function openArticle(articleId) {
    let article = state.articlesById.get(articleId);
    if (!article) {
      try {
        article = await api(`/api/v1/articles/${encodeURIComponent(articleId)}`);
        state.articlesById.set(articleId, article);
      } catch {
        showToast("Статья не найдена");
        return;
      }
    }

    state.activeArticle = article;
    clearTimeout(state.readTimer);

    document.getElementById("sheet-category").textContent = catLabel(article.category);
    document.getElementById("sheet-title").textContent = article.title;
    document.getElementById("sheet-author").textContent = article.author || "MSN News Desk";
    document.getElementById("sheet-date").textContent = formatDate(article.publishedAt);
    document.getElementById("sheet-abstract").textContent = article.abstract || "Editorial coverage.";
    document.getElementById("sheet-body-extra").textContent =
      `Section: ${article.category}${article.subcategory && article.subcategory !== article.category ? ` / ${article.subcategory}` : ""}. ` +
      `Full article copy in Microsoft MIND is represented by title, abstract, and entity tags. ` +
      `Reading, liking, or bookmarking this story updates your personalized feed in real time.`;

    const readBadge = document.getElementById("sheet-read-badge");
    readBadge.classList.add("hidden");
    document.getElementById("read-timer-hint").textContent = "После 5 секунд чтения статья отметится как дочитанная";

    updateSheetButtons();
    document.getElementById("article-overlay").classList.remove("hidden");

    state.readIds = mergeUnique([article.articleId], state.readIds);
    saveLocalLists();
    trackInteraction(article, "click", 10);
    setTimeout(loadRecentRail, 900);

    state.readTimer = setTimeout(() => {
      if (state.activeArticle && state.activeArticle.articleId === article.articleId) {
        trackInteraction(article, "read_complete", 60);
        readBadge.classList.remove("hidden");
        document.getElementById("read-timer-hint").textContent = "Учтено в ваших интересах — обновите «Для вас»";
      }
    }, 5000);

    const relEl = document.getElementById("sheet-related");
    relEl.innerHTML = `<div class="muted">Подбираем похожие материалы...</div>`;
    try {
      const sim = await api(`/api/v1/articles/${encodeURIComponent(article.articleId)}/similar?strategy=content&limit=4`);
      const items = sim.items || [];
      relEl.innerHTML = items.map((a) => {
        state.articlesById.set(a.articleId, a);
        return `
          <div class="related-item" data-open="${esc(a.articleId)}">
            <span class="rail-item-cat">${esc(catLabel(a.category))}</span>
            <h4>${esc(a.title)}</h4>
            <p>${esc(a.abstract || "")}</p>
          </div>
        `;
      }).join("");
    } catch {
      relEl.innerHTML = `<div class="muted">Похожие статьи временно недоступны</div>`;
    }
  }

  function updateSheetButtons() {
    if (!state.activeArticle) return;
    const id = state.activeArticle.articleId;
    const likeBtn = document.getElementById("btn-like-sheet");
    const saveBtn = document.getElementById("btn-bookmark-sheet");
    const liked = isLiked(id);
    const saved = isBookmarked(id);
    likeBtn.classList.toggle("active", liked);
    likeBtn.textContent = liked ? "♥ Нравится" : "♡ Нравится";
    saveBtn.classList.toggle("active", saved);
    saveBtn.textContent = saved ? "★ В избранном" : "☆ В избранное";
  }

  function closeSheet() {
    clearTimeout(state.readTimer);
    state.activeArticle = null;
    document.getElementById("article-overlay").classList.add("hidden");
  }

  // User dropdown toggle
  const triggerBtn = document.getElementById("user-trigger");
  const dropdownEl = document.getElementById("user-dropdown");

  function closeDropdown() {
    dropdownEl.classList.add("hidden");
    triggerBtn.setAttribute("aria-expanded", "false");
  }

  triggerBtn.addEventListener("click", (e) => {
    e.stopPropagation();
    const isHidden = dropdownEl.classList.toggle("hidden");
    triggerBtn.setAttribute("aria-expanded", String(!isHidden));
  });

  dropdownEl.addEventListener("click", (e) => {
    const item = e.target.closest(".dropdown-item");
    if (!item || !item.dataset.section) return;
    closeDropdown();
    setActiveSection(item.dataset.section);
  });

  document.addEventListener("click", (e) => {
    if (!e.target.closest("#user-menu")) {
      closeDropdown();
    }
  });

  // Event delegation for clicking stories / like / save anywhere
  document.body.addEventListener("click", async (e) => {
    const likeBtn = e.target.closest("[data-like]");
    if (likeBtn) {
      e.stopPropagation();
      const art = state.articlesById.get(likeBtn.dataset.like);
      if (art) {
        await toggleLike(art);
        const liked = isLiked(art.articleId);
        likeBtn.classList.toggle("active", liked);
        likeBtn.textContent = likeBtn.textContent.includes("Нравится")
          ? (liked ? "♥ Нравится" : "♡ Нравится")
          : (liked ? "♥" : "♡");
      }
      return;
    }

    const saveBtn = e.target.closest("[data-save]");
    if (saveBtn) {
      e.stopPropagation();
      const art = state.articlesById.get(saveBtn.dataset.save);
      if (art) {
        await toggleBookmark(art);
        const saved = isBookmarked(art.articleId);
        saveBtn.classList.toggle("active", saved);
        saveBtn.textContent = saveBtn.textContent.includes("Избранное")
          ? (saved ? "★ Избранное" : "☆ Избранное")
          : (saved ? "★" : "☆");
      }
      return;
    }

    const openEl = e.target.closest("[data-open]");
    if (openEl) {
      openArticle(openEl.dataset.open);
    }
  });

  document.getElementById("cat-nav").addEventListener("click", (e) => {
    const btn = e.target.closest(".cat-link");
    if (!btn) return;
    setActiveSection(btn.dataset.section);
  });

  document.getElementById("btn-refresh").addEventListener("click", () => {
    syncPersonalListsFromBackend();
    loadMainFeed();
  });

  document.getElementById("btn-close-sheet").addEventListener("click", closeSheet);
  document.getElementById("overlay-bg").addEventListener("click", closeSheet);

  document.getElementById("btn-like-sheet").addEventListener("click", async () => {
    if (!state.activeArticle) return;
    await toggleLike(state.activeArticle);
    updateSheetButtons();
  });

  document.getElementById("btn-bookmark-sheet").addEventListener("click", async () => {
    if (!state.activeArticle) return;
    await toggleBookmark(state.activeArticle);
    updateSheetButtons();
  });

  document.getElementById("btn-mark-read").addEventListener("click", () => {
    if (!state.activeArticle) return;
    clearTimeout(state.readTimer);
    state.readIds = mergeUnique([state.activeArticle.articleId], state.readIds);
    saveLocalLists();
    trackInteraction(state.activeArticle, "read_complete", 75);
    document.getElementById("sheet-read-badge").classList.remove("hidden");
    showToast("Статья отмечена как прочитанная — появится в «Прочитанном»!");
    setTimeout(loadRecentRail, 900);
  });

  async function loadUserProfile() {
    try {
      const profile = await api(`/api/v1/users/${encodeURIComponent(state.userId)}`);
      if (profile && profile.displayName) {
        document.getElementById("user-display-name").textContent = profile.displayName;
        document.getElementById("user-avatar").textContent = profile.displayName.trim()[0].toUpperCase();
      }
    } catch { /* fallback to default 'User' */ }
  }

  document.getElementById("btn-rename-user").addEventListener("click", async (e) => {
    e.stopPropagation();
    closeDropdown();
    const current = document.getElementById("user-display-name").textContent || "User";
    const nextName = window.prompt("Введите новое имя профиля (сохранится в PostgreSQL):", current);
    if (!nextName || !nextName.trim()) return;
    try {
      const updated = await api(`/api/v1/users/${encodeURIComponent(state.userId)}`, {
        method: "PATCH",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ displayName: nextName.trim() }),
      });
      document.getElementById("user-display-name").textContent = updated.displayName;
      document.getElementById("user-avatar").textContent = updated.displayName.trim()[0].toUpperCase();
      showToast(`Профиль обновлён: ${updated.displayName}`);
    } catch {
      showToast("Не удалось обновить профиль");
    }
  });

  // Init
  document.getElementById("today-date").textContent = new Date().toLocaleDateString("ru-RU", {
    weekday: "long",
    day: "numeric",
    month: "long",
  });
  loadUserProfile();
  syncPersonalListsFromBackend();
  loadMainFeed();
  loadTrendingRail();
})();
