# Итоговый отчёт по проекту «PulseFeed» — Исламов Ильдар
## Распределённая платформа персонализированной ленты новостей с рекомендательной системой (Distributed Systems + Infrastructure + PrEng. RecSys)

**Выполнил:** Исламов Ильдар  
**Проект:** PulseFeed (Блок 3: Distributed Systems + Infrastructure + проектный модуль PrEng. RecSys)  
**Репозиторий:** [https://github.com/Zancrow20/LLMs](https://github.com/Zancrow20/LLMs) (каталог `task-sysdes-recsys/`)  
**Стек:** C# (.NET 8) · Python 3.12 (FastAPI) · Apache Kafka · PostgreSQL · MongoDB · Valkey · Kubernetes (kind + Cilium + Istio) · PLG/LGTM Observability

> **Статус стенда**: полностью развёрнут, проиндексирован на реальном англоязычном датасете **Microsoft MIND-small** (MSN News), проверен нагрузочным тестом **Locust**, chaos-тестом **Istio Circuit Breaker** и сквозной наблюдаемостью (**Prometheus + Alertmanager + Loki + Tempo + Grafana + Cilium Hubble**).

---

## Оглавление

1. [Матрица соответствия требованиям заданий](#1-матрица-соответствия-требованиям-заданий)
2. [Техническое задание (ГОСТ 34.602 / ГОСТ 19.201)](#2-техническое-задание-гост-34602--гост-19201)
3. [User Stories, Use Cases и Нефункциональные требования (NFR)](#3-user-stories-use-cases-и-нефункциональные-требования-nfr)
4. [Архитектура C4 (Structurizr DSL, L0–L7) и UML Sequence Diagrams](#4-архитектура-c4-structurizr-dsl-l0l7-и-uml-sequence-diagrams)
5. [Микросервисная декомпозиция, код и веб-интерфейсы](#5-микросервисная-декомпозиция-код-и-веб-интерфейсы)
6. [ADR: Событийная шина (Kafka vs RabbitMQ vs NATS) и Полиглотное хранение](#6-adr-событийная-шина-kafka-vs-rabbitmq-vs-nats-и-полиглотное-хранение)
7. [Инфраструктура: Kubernetes, Cilium, Istio, Edge HA и Observability](#7-инфраструктура-kubernetes-cilium-istio-edge-ha-и-observability)
8. [Нагрузочное тестирование и валидация платформы (Часть 6)](#8-нагрузочное-тестирование-и-валидация-платформы-часть-6)
9. [Рекомендательная система (PrEng. RecSys — Части I, II, III)](#9-рекомендательная-система-preng-recsys--части-i-ii-iii)
10. [Точки доступа и команды воспроизведения](#10-точки-доступа-и-команды-воспроизведения)

---

## 1. Матрица соответствия требованиям заданий

| Требование задания | Реализация в PulseFeed | Ключевые артефакты |
|---|---|---|
| **ТЗ (ГОСТ 19 / 34)** | Ключевые разделы ТЗ: общие сведения, цели, роли, ФТ-1..ФТ-8, ИБ, критерии приёмки | Раздел 2 |
| **User Stories + Use Cases + NFR** | 10 User Stories (Reader / Editor / SRE), 5 Use Cases с альтернативными потоками, таблица NFR/SLO | Раздел 3 |
| **C4 (L1–L7) + UML Sequence** | Единая модель в **Structurizr DSL** (валидируется `structurizr validate`, C4 L0–L7) + L4 Code (`classDiagram`) + 4 UML Sequence | Раздел 4, `diagrams/workspace.dsl` |
| **Микросервисы (3+, ≥2 на участника)** | **6 сервисов** (5 доменных + API Gateway, 12 подов в K8s): C# .NET 8 (Vertical Slices + Options Pattern + Unified Swagger) и Python 3.12 FastAPI | Раздел 5, каталог `services/` |
| **Kafka + EDA + сравнение RabbitMQ / NATS** | Apache Kafka 3.8 KRaft (2 топика × 3 партиции, 3 независимые consumer groups) + честный ADR-разбор, почему на малом масштабе объективно лучше NATS JetStream | Раздел 6.1 |
| **Полиглотные данные (RDBMS + NoSQL + Valkey)** | PostgreSQL 16 (`articles` + `users`), MongoDB 7 (холодный архив + Event Sourcing реакций), Valkey 8 (кэш, Rate Limiter, recent/trending fallback) | Раздел 6.2, `infra/k8s/data/data-stack.yaml` |
| **Слой роутинга + балансировщик + Rate Limiter** | Istio IngressGateway + GatewayService (YARP) + Valkey Fixed-Window Rate Limiter (`HTTP 429`) + референс HAProxy/Keepalived | Раздел 7.2, `infra/haproxy-keepalived/` |
| **Инфра: K8s + Cilium + Istio (Части 1 и 3)** | 3-узловой кластер `kind`, Cilium 1.20 eBPF + Hubble UI + `CiliumNetworkPolicy`, Istio 1.32 mTLS + Circuit Breaker (Outlier Detection) + Retries | Раздел 7.1–7.2, `infra/kind/`, `infra/k8s/istio/` |
| **Инфра: Observability + Alerting + AI-monitoring (Часть 4)** | Сравнение стеков (Prometheus/VictoriaMetrics/InfluxDB, Loki/VictoriaLogs/ELK/SigNoz, Tempo/Jaeger/Uptrace), развёрнут PLG/LGTM + OTel Collector + 5 алертов Alertmanager + ML-панели в Grafana | Раздел 7.3–7.4, `infra/k8s/observability/` |
| **Инфра: Нагрузочное тестирование и Chaos (Часть 6)** | Locust (4 501 req, 100.32 RPS, 0.00% ошибок), Istio Outlier Detection на 1 вышедшем из строя поде (`ejections_active=1`, алерт `IstioCircuitBreakerTripped`), Valkey fallback на полном отказе RecSys | Раздел 8, `loadtest/locustfile.py`, `loadtest/run_validation.py` |
| **PrEng. RecSys: Части I, IIa, IIb, III** | Реальный датасет **Microsoft MIND-small**, 4 ML-подхода (`content`, `cf`, `svd`, `hybrid` + diversity) + 2 эвристики (`popular`, `category`), разбор 5 проблем подходов и 5 прод-проблем, реальная таблица офлайн-метрик, бизнес-метрики и прод-мониторинг | Раздел 9, `services/recsys-service/` |

---

## 2. Техническое задание (ГОСТ 34.602 / ГОСТ 19.201)

### 2.1 Общие сведения
- **Полное наименование**: Распределённая платформа персонализированной новостной ленты с рекомендательной системой «PulseFeed».
- **Состав команды**: Исламов Ильдар (1 разработчик: архитектура, 5 доменных микросервисов + API Gateway, инфраструктура Kubernetes/Cilium/Istio/Observability, ML-модуль RecSys, нагрузочное и chaos-тестирование, два веб-интерфейса).
- **Технологический стек**:
  - Основные микросервисы и шлюз: **C# / .NET 8** (ASP.NET Core Minimal API, Vertical Slice Architecture, Options Pattern с валидацией при старте, YARP Reverse Proxy, Swashbuckle OpenAPI/Swagger).
  - Сервис рекомендаций (`RecSysService`): **Python 3.12** (FastAPI, scikit-learn, SciPy, NumPy, confluent-kafka).
  - Событийная шина (EDA): **Apache Kafka 3.8 (KRaft)** без ZooKeeper.
  - Полиглотный слой данных: **PostgreSQL 16** (RDBMS), **MongoDB 7** (NoSQL холодный архив), **Valkey 8** (Redis-совместимый кэш, счётчики Rate Limiter и fallback-эвристики).
  - Инфраструктура: **Kubernetes (`kind` multi-node, 3 узла) + Cilium 1.20 (eBPF / Hubble) + Istio 1.32 Service Mesh + Prometheus / Alertmanager / Loki / Promtail / Tempo / OpenTelemetry Collector / Grafana**.

### 2.2 Назначение и цели создания
Система предназначена для агрегации, публикации, хранения и персонализированной выдачи новостных материалов в реальном времени с учётом истории взаимодействий читателя, свежести публикаций и защиты от «информационного пузыря» (*filter bubble*).

**Ключевые цели:**
1. **Персонализация на реальных данных**: гибридное ранжирование новостей поверх открытого англоязычного датасета **Microsoft MIND-small** (MSN News).
2. **Отказоустойчивость без простоя (Graceful Degradation)**: при сбое одного пода `RecSysService` Istio автоматически исключает его (Outlier Detection) и повторяет запрос на здоровую реплику; при полном отказе ML-сервиса `FeedService` деградирует на тренды/свежие новости из Valkey с ответом `HTTP 200`.
3. **Событийная развязка (EDA)**: асинхронная обработка кликов и публикаций через Apache Kafka для независимого масштабирования холодного архивирования, инвалидации кэша и онлайн-обновления RecSys.
4. **Сквозная наблюдаемость**: единый сбор метрик (включая Kafka lag, Rate Limiter, Istio Circuit Breaker и AI/ML-метрики), структурированных JSON-логов и распределённых трейсов с корреляцией по `TraceId`.

### 2.3 Функциональные требования
- **ФТ-1 (Каталог статей)**: CRUD и пакетная загрузка новостей, фильтрация по категориям, batch-гидрация списка ID (`POST /api/v1/articles/lookup`) с кэшированием в Valkey.
- **ФТ-2 (Событийная шина)**: публикация `articles.published` (ключ `articleId`) и `user.interactions` (ключ `userId`) в Kafka (3 партиции на топик).
- **ФТ-3 (Холодное хранилище, Event Sourcing реакций и аналитика)**: асинхронное архивирование всех событий и снапшотов статей в MongoDB, поддержка установки и снятия реакций (`like`/`unlike`, `bookmark`/`unbookmark`, `DELETE /api/v1/users/{id}/reactions/{type}/{articleId}`), аналитический агрегат `/api/v1/analytics/cold-stats` и история `/api/v1/users/{id}/history`.
- **ФТ-4 (Персонализированная лента)**: выдача top-K новостей с выбором стратегии (`hybrid`, `content`, `cf`, `svd`, `popular`, `category`), кэшированием в Valkey (TTL 20s) и событийной инвалидацией при клике.
- **ФТ-5 (Блок «Похожие статьи»)**: подбор похожих материалов по контенту (TF-IDF), совместному чтению (Item-CF) или рубрике (Same-Category).
- **ФТ-6 (Профили читателей, Unified Swagger и веб-интерфейсы)**: реестр профилей читателей в PostgreSQL (`UserService`, 1 000 профилей + Valkey cache-aside), объединённый Swagger UI (`/swagger`), Портал читателя (`/reader`) с выпадающим меню профиля (`Любимое`, `Избранное`, `Прочитанное`, переименование) и Админская панель (`/`).
- **ФТ-7 (Защита периметра и отказоустойчивость)**: распределённый Valkey Rate Limiter (`HTTP 429` + заголовки `X-RateLimit-*`), Istio Circuit Breaker (Outlier Detection) + retries/timeouts + Valkey fallback.
- **ФТ-8 (Офлайн-оценка и прод-мониторинг RecSys)**: расчёт Precision@K, Recall@K, NDCG@K, HitRate@K, Coverage@10, ILD@10, Category Entropy@10 и публикация онлайн-метрик в Prometheus/Grafana.

### 2.4 Требования к информационной безопасности
- Изоляция namespace `data` (PostgreSQL, MongoDB, Valkey, Kafka) правилами **CiliumNetworkPolicy** (eBPF L3/L4): входящие соединения к портам `5432, 27017, 6379, 9092` разрешены строго из namespace `pulsefeed`, `observability`, `data`.
- Внутреннее межсервисное шифрование **Istio mTLS** (`PeerAuthentication` в режиме `PERMISSIVE`, готово к переключению в `STRICT`).

---

## 3. User Stories, Use Cases и Нефункциональные требования (NFR)

### 3.1 User Stories

**Читатель (Reader)**
- **US-01**: Как *постоянный читатель*, я хочу видеть на главной ленте персонализированную подборку новостей по моим интересам и свежести, чтобы не искать статьи вручную.
- **US-02**: Как *новый пользователь (Cold Start)*, я хочу сразу получать осмысленную ленту популярных и актуальных новостей без истории кликов.
- **US-03**: Как *читатель*, я хочу, чтобы прочитанная статья не предлагалась повторно, а лента оперативно учитывала новые клики.
- **US-04**: Как *читатель*, я хочу видеть разнообразие рубрик (не более 3 статей одной категории в топ-10), чтобы не попадать в «информационный пузырь».
- **US-05**: Как *читатель открытой статьи*, я хочу видеть блок «Похожие статьи / С этим также читают» для углубления в тему.
- **US-06**: Как *читатель*, я хочу ставить и снимать лайки/закладки, просматривать «Любимое», «Избранное» и «Прочитанное» в меню профиля и менять своё имя с сохранением в БД (`UserService`).

**Редактор / Издатель (Editor)**
- **US-07**: Как *редактор*, я хочу публиковать срочную новость через API или Админскую панель так, чтобы она за секунды попадала в каталог, кэш свежих новостей и контентный TF-IDF индекс RecSys без ночного переобучения.

**SRE / ML-инженер (Operator)**
- **US-08**: Как *SRE-инженер*, я хочу, чтобы всплески запросов от агрессивных клиентов резались Rate Limiter-ом (`HTTP 429`), не затрагивая остальных пользователей.
- **US-09**: Как *SRE-инженер*, я хочу, чтобы вышедший из строя под `RecSysService` автоматически исключался Istio Circuit Breaker-ом, а при полном падении RecSys лента автоматически отдавала Valkey-тренды.
- **US-10**: Как *ML-инженер*, я хочу видеть в Grafana задержки инференса, долю cold-start и fallback, онлайн-атрибуцию стратегий и офлайн-метрики качества, а также тестировать все API через единый Swagger UI (`/swagger`).

### 3.2 Ключевые Use Cases

- **UC-01 (Получение персонализированной ленты)**: `GET /api/v1/feed/{userId}` → Istio Ingress → `GatewayService` (проверка квоты в Valkey) → `FeedService` (проверка кэша `feed:{uid}:*`) → при cache miss запрос к `RecSysService` через Istio → batch-гидрация через `ArticleService` (Valkey `MGET` → PostgreSQL) → запись в Valkey (TTL 20s) → `200 OK`.
  - *Альтернатива A1*: превышение лимита → `HTTP 429 Too Many Requests` + `Retry-After`.
  - *Альтернатива A2*: 5xx на одном поде RecSys → автоматический Istio Retry на здоровый под + Outlier Ejection вышедшего из строя пода на 30s (`HTTP 200`, 0 fallback).
  - *Альтернатива A3*: отказ обоих подов RecSys → `FeedService` берёт топ из Valkey (`trending:articles` / `articles:fresh`) и возвращает `HTTP 200` с `fallbackUsed: true`.
- **UC-02 (Клик, реакция и Event-Sourcing снятие лайка/закладки)**: `POST /api/v1/interactions` → запись в Kafka `user.interactions` (`key=userId`, `HTTP 202`) → параллельный fan-out на 3 consumer groups (`interaction-cold-archiver` → MongoDB + Valkey; `feed-cache-invalidator` → сброс кэша ленты; `recsys-online-updater` → профиль + CTR метрики). При снятии лайка/закладки `DELETE /api/v1/users/{id}/reactions/{type}/{aid}` удаляет активную запись в MongoDB и публикует компенсирующее undo-событие (`unlike`/`unbookmark`) в Kafka.
- **UC-03 (Управление профилем читателя)**: `/reader` запрашивает `GET /api/v1/users/U10197` (`UserService` → Valkey → PostgreSQL `users`); при переименовании `PATCH /api/v1/users/U10197` обновляет строку в PostgreSQL и кэш профиля.
- **UC-04 (Публикация срочной новости — Item Cold-Start Mitigation)**: `POST /api/v1/articles` → PostgreSQL + Valkey + Kafka `articles.published` → `FeedService` обновляет `articles:fresh`, `InteractionService` архивирует в MongoDB `articles_cold`, `RecSysService` немедленно векторизует статью текущим TF-IDF и включает в выдачу.
- **UC-05 (Chaos-валидация Circuit Breaker)**: запуск Locust → `POST /admin/chaos` (`HTTP 503`) на один под `recsys-service` → подтверждение `envoy_cluster_outlier_detection_ejections_active == 1`, `upstream_rq_retry > 0` и алерта `IstioCircuitBreakerTripped` в Alertmanager при сохранении 2xx на клиентах.

### 3.3 Нефункциональные требования (NFR / SLO)

| Категория | Метрика | Целевой SLO (стенд) | Фактически достигнуто | Механизм обеспечения |
|---|---|---|---|---|
| **Latency (Cache Hit)** | `GET /api/v1/feed/{id}` | p95 < 30 ms | Median 10 ms (всего) | Valkey in-memory cache (`feed:{uid}:*`) |
| **Latency (Cache Miss, ML)** | `GET /api/v1/feed/{id}` | p95 < 250 ms | p95 = **180 ms** (инференс **0.32 ms**) | Предвычисленные SciPy CSR-матрицы + batch lookup |
| **Latency (Kafka Produce)** | `POST /api/v1/interactions` | p95 < 50 ms (produce) | p95 = **120 ms** (end-to-end HTTP под 100 RPS) | `Acks=Leader`, `LingerMs=5`, Snappy |
| **EDA Lag** | Consumer Lag (p95) | < 2 s | < 1 s под 100 RPS | 3 партиции на топик, 3 независимых consumer group |
| **Availability** | Доступность выдачи ленты | 99.9% (100% при отказе 1 пода RecSys) | **100%** (25/25 при chaos 1 пода; 8/8 при полном отказе) | ≥ 2 реплики, Istio Retries + Outlier Detection, Valkey Fallback |
| **Rate Limiting** | Ограничение burst-трафика | `120/10s` (default), `5/10s` (strict) | 5×200 + 5×429 на strict; 2 075 отбитых в Locust | Распределённый Valkey fixed-window (`INCR + EXPIRE`) |
| **Consistency** | Модель согласованности | Strong (статьи/профили), Eventual < 2s (лента/архив) | Выполнено | PostgreSQL ACID + Kafka EDA + MongoDB/Valkey |
| **Observability** | Покрытие 3 столпами | 100% сервисов | 14/14 Prometheus targets UP, 13/13 apps в Loki, OTLP → Tempo | OpenTelemetry (.NET + Python) + PLG/LGTM |
| **Security** | Изоляция данных и шифрование | Запрет прямого доступа к `data`, mTLS | `CiliumNetworkPolicy` `VALID: True`, Istio mTLS | Cilium eBPF L3/L4 + Istio `PeerAuthentication` |

---

## 4. Архитектура C4 (Structurizr DSL, L0–L7) и UML Sequence Diagrams

Вся C4-модель описана декларативно в формате **Structurizr DSL** (**Architecture as Code**, проходит проверку `structurizr validate` без ошибок) и дополнена диаграммой кода **C4 L4 (Code)** и четырьмя **UML Sequence Diagrams**.

### 4.1 C4 Level 1 — System Context

Акторы платформы (**Читатель**, **Редактор / Newsroom**, **SRE / ML-инженер**) и внешние связи с датасетом **Microsoft MIND-small** и стеком наблюдаемости **PLG / LGTM**.

![C4 Level 1 — System Context](diagrams/png/l1-context.png)

### 4.2 C4 Level 2 — Container Diagram

Контейнерная декомпозиция на **Istio IngressGateway**, **GatewayService** (YARP + Valkey Rate Limiter + Unified Swagger + Web UIs), **5 доменных микросервисов** (`ArticleService`, `UserService`, `InteractionService`, `FeedService`, `RecSysService`), шину **Apache Kafka 3.8 (KRaft)** и полиглотный слой хранения (**PostgreSQL 16**, **MongoDB 7**, **Valkey 8**, `Data Exporters`).

![C4 Level 2 — Container Diagram](diagrams/png/l2-containers.png)

### 4.3 C4 Level 3 — Component Diagrams

#### `FeedService` (Vertical Slices, Istio Typed HttpClients, Valkey Fallback, Kafka Invalidator)

![C4 Level 3 — FeedService Components](diagrams/png/l3-components-feed.png)

#### `RecSysService` (TF-IDF, Item-CF, TruncatedSVD, Hybrid + Diversity Reranker, Эвристики, Kafka)

![C4 Level 3 — RecSysService Components](diagrams/png/l3-components-recsys.png)

#### `InteractionService` (Kafka Producer, Event-Sourcing реакций, MongoDB Cold Archiver)

![C4 Level 3 — InteractionService Components](diagrams/png/l3-components-interaction.png)

### 4.4 C4 Level 4 — Code Diagram (Vertical Slices, `RecSysEngine` и EDA-контракты)

![C4 Level 4 — Code Diagram](diagrams/png/l4-code.png)

### 4.5 C4 Level 5 — Dynamic Diagram (Чтение ленты и асинхронный EDA-цикл клика)

![C4 Level 5 — Dynamic Diagram](diagrams/png/l5-dynamic-feed.png)

### 4.6 C4 Level 6 — Deployment Diagram (3-узловой кластер `kind` + Cilium + Istio + Observability)

![C4 Level 6 — Deployment Diagram](diagrams/png/l6-deployment.png)

### 4.7 C4 Level 7 — Network & Traffic Control Diagram

![C4 Level 7 — Network & Traffic Control](diagrams/png/l7-network.png)

### 4.8 UML Sequence Diagrams

#### Sequence 1: Чтение персонализированной ленты (Cache Miss → RecSys → Batch-гидрация)

![Sequence 1 — Чтение персонализированной ленты](diagrams/png/seq1-feed.png)

#### Sequence 2: Клик/лайк, Kafka EDA Fan-Out и Event-Sourcing снятие реакции

![Sequence 2 — Клик/лайк, Kafka EDA Fan-Out и Event-Sourcing снятие реакции](diagrams/png/seq2-eda.png)

#### Sequence 3: Отказ пода RecSys — Istio Circuit Breaker (Outlier Detection) + Fallback

![Sequence 3 — Istio Circuit Breaker (Outlier Detection) и Valkey Fallback](diagrams/png/seq3-circuit-breaker.png)

#### Sequence 4: Публикация срочной новости (решение Item Cold Start)

![Sequence 4 — Публикация срочной новости (решение Item Cold Start)](diagrams/png/seq4-publish.png)

---

## 5. Микросервисная декомпозиция, код и веб-интерфейсы

Все C#-сервисы спроектированы по единому архитектурному стандарту:
- **Vertical Slice Architecture**: каждый сценарий инкапсулирован в самостоятельный слайс (`Features/<Slice>/<Name>Endpoint.cs`), реализующий `IEndpoint` (`services/Shared/Endpoints/IEndpoint.cs`) и автоматически регистрируемый через `AddEndpointsFromAssembly` / `MapEndpoints`.
- **Strongly-Typed Options Pattern**: конфигурация перенесена в `appsettings.json` и секции переменных окружения (`__`) с биндингом через `IOptions<T>` + `ValidateDataAnnotations().ValidateOnStart()` (`services/Shared/Configuration/Options.cs`) — никаких сырых `Environment.GetEnvironmentVariable(...)` в `Program.cs`.
- **OpenAPI / Unified Swagger UI**: каждый микросервис генерирует собственную OpenAPI-спецификацию, а `GatewayService` агрегирует все 6 схем в единый интерфейс `http://localhost:8080/swagger` с выпадающим переключателем микросервисов.

| Сервис | Стек | Реплики | Зона ответственности и ключевые эндпоинты | Хранилища / шины |
|---|---|---:|---|---|
| **`GatewayService`** | C# .NET 8, YARP | 2 | L7 Reverse Proxy, Valkey Rate Limiter (`120/10s`, `strict 5/10s`), Unified Swagger (`/swagger`), Портал читателя (`/reader`), Админская панель (`/`) | Valkey |
| **`ArticleService`** | C# .NET 8, Npgsql | 2 | Каталог новостей (`GET/POST /api/v1/articles`, `POST /articles/lookup`, `POST /articles/batch`) | PostgreSQL (`articles`), Valkey, Kafka Producer (`articles.published`) |
| **`UserService`** | C# .NET 8, Npgsql | 2 | Реестр профилей читателей (`GET/POST/PATCH /api/v1/users`, `POST /users/batch`), 1 000 предзагруженных профилей | PostgreSQL (`users`), Valkey (`user:profile:{id}`) |
| **`InteractionService`** | C# .NET 8, MongoDB | 2 | Приём событий (`POST /api/v1/interactions`), история и Event-Sourcing проекция реакций (`GET /users/{id}/history`, `DELETE /users/{id}/reactions/{type}/{aid}`), холодная аналитика (`/analytics/cold-stats`) | Kafka Producer + Consumer, MongoDB (`interactions_cold`, `articles_cold`), Valkey |
| **`FeedService`** | C# .NET 8, Typed HttpClient | 2 | Сборка персонализированной ленты (`GET /api/v1/feed/{userId}`) и блока похожих (`GET /articles/{id}/similar`), Valkey кэш + автономный fallback | Valkey (`feed:*`, `trending:articles`, `articles:fresh`), Kafka Consumer, HTTP → RecSys & Article |
| **`RecSysService`** | Python 3.12, FastAPI, scikit-learn, SciPy | 2 | ML-ранжирование (`hybrid`, `content`, `cf`, `svd`) + эвристики (`popular`, `category`), офлайн-бенчмарк (`/metrics/offline`), `/admin/retrain`, `/admin/chaos` | Kafka Consumer, Valkey (`user:{uid}:recent`), SciPy CSR матрицы в RAM |

**Два разделённых веб-интерфейса:**
1. **Портал читателя (`http://localhost:8080/reader`)**: чистый новостной интерфейс для конечного пользователя без админских ссылок; профиль `User` (`U10197`, хранится в PostgreSQL `users`) с выпадающим меню (`♥ Любимое`, `★ Избранное`, `✓ Прочитанное`, `✎ Изменить имя`), персональной лентой, чтением статей, мгновенными реакциями и блоком «Похожие статьи».
2. **Админская панель (`http://localhost:8080/`)**: выбор стратегии RecSys, симуляция публикаций срочных новостей, просмотр live-метрик офлайн-бенчмарка, холодного архива MongoDB и быстрые переходы в Swagger, Grafana, Prometheus, Alertmanager и Hubble UI.

### 5.1 Демонстрация Портала читателя (`/reader`)

**Главная персональная лента («Для вас»):** отображается персонализированная подборка англоязычных новостей **Microsoft MIND-small** (стратегия `hybrid` с балансом рубрик не более 3 статей одной категории в топ-10), навигация по рубрикам, профиль `User` (`U10197`, загружен из PostgreSQL `UserService`) и правый сайдбар с трендами («Сейчас читают») и историей («Вы недавно читали»).

![Портал читателя — персональная лента «Для вас» (стратегия hybrid)](screenshots/image%20copy.png)

**Чтение статьи, отметка «Прочитано» и блок «Читайте также»:** при открытии статьи фиксируется клик, через 5 секунд (или по кнопке) отправляется событие `read_complete` в Kafka `user.interactions`, а ниже отображается блок контентно-похожих рекомендаций (`GET /api/v1/articles/{id}/similar`), подобранных по TF-IDF.

![Портал читателя — открытая статья с отметкой «Прочитано» и блоком похожих материалов «Читайте также»](screenshots/image%20copy%202.png)

**Персональный раздел «Избранное»:** отображает сохранённые закладки читателя, вычисляемые через Event-Sourcing проекцию в MongoDB (`GET /api/v1/users/U10197/history`), с возможностью мгновенно снять или добавить реакцию.

![Портал читателя — раздел «Избранное» (закладки читателя из MongoDB)](screenshots/image.png)

---

## 6. ADR: Событийная шина (Kafka vs RabbitMQ vs NATS) и Полиглотное хранение

### 6.1 ADR-01: Apache Kafka vs RabbitMQ vs NATS (Core / JetStream)

| Критерий | Apache Kafka 3.8 (KRaft) | RabbitMQ (AMQP / Streams) | NATS + JetStream |
|---|---|---|---|
| **Архитектурная модель** | Распределённый append-only commit log (pull, партиции) | Smart broker / dumb consumer (push, exchanges + queues) | Сверхлёгкий pub/sub + опциональный персистентный Stream |
| **Пропускная способность** | Сотни тыс. – млн msg/s | ~20–50k msg/s на узел (деградирует при длинных очередях) | Сотни тыс. – млн msg/s |
| **Задержка (Latency)** | 5–20 ms (с батчингом) | 2–10 ms | < 1–2 ms |
| **Порядок сообщений** | Строгий внутри партиции (`key = userId`) | Только при 1 консьюмере на очередь / consistent-hash | Порядок внутри subject/stream |
| **Replay / Retention** | Нативный (хранение по времени/объёму, offset per group) | Классические очереди удаляют после ack (Streams слабее экосистемой) | Поддерживается в JetStream |
| **Fan-out на N сервисов** | Нативный: независимые consumer groups читают один топик | Требуется отдельная очередь + биндинг на каждого потребителя | Нативный: независимые durable consumers |
| **Потребление RAM и ops** | Высокое (JVM, 512MB–4GB+; KRaft убрал ZooKeeper, но тяжёлый) | Среднее (Erlang VM, 256MB–1GB) | Минимальное (Go-бинарник, 30–100 MB RAM) |
| **Экосистема Data / ML** | Стандарт индустрии (Flink, Spark, ClickHouse Kafka Engine, Feast) | Слабее для ML и кликстрим-аналитики | Быстро растёт, но меньше готовых BI/ML-коннекторов |

- **Почему выбрали Apache Kafka**: кликстрим `user.interactions` — бесконечный журнал событий; требуется строгий порядок по `userId` (критично для вычисления последней прочитанной категории и undo-реакций), нативный fan-out на 3 независимых консьюмера (`interaction-cold-archiver`, `feed-cache-invalidator`, `recsys-online-updater`) без дублирования очередей, replay для переобучения моделей и прозрачные метрики `kafka-exporter` в Grafana.
- **Что объективно подошло бы лучше на текущем масштабе**: для соло-проекта или раннего продакшена до ~5–10 тыс. RPS в компактном K8s-кластере объективно лучшим выбором был бы **NATS JetStream** (в 5–10× меньше RAM, субмиллисекундная задержка, старт за < 1s при наличии replay и durable consumers). **RabbitMQ** для кликстрима хуже из-за раздувания очередей и отсутствия естественного replay (он выигрывает только в задачах со сложной маршрутизацией, приоритетами и отложенными ретраями). **Kafka** становится безальтернативной точкой перелома при росте до десятков тысяч RPS и интеграции с Flink/Spark/ClickHouse.

### 6.2 ADR-02: Полиглотное хранение (Polyglot Persistence)

| Слой | Хранилище | Данные | Обоснование выбора |
|---|---|---|---|
| **Hot OLTP (RDBMS)** | **PostgreSQL 16** | Таблицы `articles` (2 509 статей) и `users` (1 000 профилей) | Строгая схема, ACID-транзакции при публикации статей и смене профиля, составные B-Tree индексы `(category, published_at DESC)`, нативные массивы `TEXT[]`. |
| **Cold / Analytical NoSQL** | **MongoDB 7** | Коллекции `interactions_cold` и `articles_cold` | Гибкая документная схема для эволюционирующего кликстрима (`dwellTimeSec`, `recommendationStrategy`, undo-события), идемпотентный upsert по `eventId`, Aggregation Pipeline (`/analytics/cold-stats`), малый RAM-footprint в локальном K8s (~250 MB). |
| **In-Memory Cache & State** | **Valkey 8** | Кэш `article:{id}` (10m), `feed:{uid}:*` (20s), `user:profile:{id}`, счётчики Rate Limiter, `user:{uid}:recent` (LIST), `trending:articles` / `articles:fresh` (ZSET) | Субмиллисекундный доступ, атомарные `INCR`/`ZINCRBY`/`LPUSH`, LRU eviction (`256mb allkeys-lru`), открытая лицензия BSD-3-Clause, одновременная роль кэша, Rate Limiter и **автономного fallback-источника** для `FeedService`. |

*Эволюция холодного контура в большом проде (100M+ событий/день)*: **ClickHouse** для горячей/тёплой OLAP-аналитики (10× колоночное сжатие, мгновенные A/B-отчёты) + **S3 / MinIO + Apache Parquet / Iceberg** для сверххолодного хранения кликстрима за годы по минимальной цене (USD/TB) под переобучение RecSys.

---

## 7. Инфраструктура: Kubernetes, Cilium, Istio, Edge HA и Observability

### 7.1 Kubernetes (`kind`) + Cilium eBPF (Часть 1)
- Развёрнут 3-узловой кластер `kind` (`pulsefeed-control-plane`, `pulsefeed-worker`, `pulsefeed-worker2`) поверх OrbStack ARM64 (`disableDefaultCNI: true`).
- Установлен **Cilium 1.20.3** с **Hubble Relay** и **Hubble UI** (`http://localhost:12000`) для eBPF-наблюдаемости L3/L4/L7 потоков и политикой `CiliumNetworkPolicy` (`data-tier-isolation`, статус `VALID: True`), изолирующей namespace `data`.
- **Ключевой инженерный нюанс совместной работы Cilium + Istio**: применены флаги `--set cni.exclusive=false --set socketLB.hostNamespaceOnly=true`, чтобы Cilium не конфликтовал с iptables-перехватом Envoy sidecars.

### 7.2 Ядро системы и управление трафиком (Часть 3)
- **Prod Edge Reference (`infra/haproxy-keepalived/`)**: конфигурации **Keepalived** (VRRP VIP `192.168.97.250`, active/backup health check) и **HAProxy** (L7 `leastconn` на NodePort `:30080`, health-check `:31521/healthz/ready`, stick-table защита от DDoS).
- **Istio 1.32 Service Mesh (`infra/k8s/istio/mesh-traffic.yaml`)**:
  - `Istio IngressGateway` (`localhost:8080`) → балансировка на 2 реплики `GatewayService`.
  - `PeerAuthentication` (`PERMISSIVE`) и авто-инъекция Envoy sidecars в `pulsefeed` (12 подов, `2/2 Running`).
  - `VirtualService` с таймаутами (`2.5s` для RecSys, `15s` для batch-импорта статей) и `retries` (`attempts: 2`, `retryOn: 5xx,connect-failure,refused-stream,reset`).
  - `DestinationRule` для `recsys-service`, `article-service`, `user-service`, `interaction-service` с `connectionPool` и **Circuit Breaker Outlier Detection** (`consecutive5xxErrors: 2`, `interval: 5s`, `baseEjectionTime: 30s`, `maxEjectionPercent: 50`).
  - На подах `feed-service` и `gateway-service` включён `proxyStatsMatcher` для экспорта raw-метрик `envoy_cluster_outlier_detection_*` и `envoy_cluster_upstream_rq_retry` в Prometheus.
- **Distributed Rate Limiter**: `ValkeyRateLimitingMiddleware` в `GatewayService` (атомарный `INCR + EXPIRE` в Valkey, квоты `120 req/10s` default и `5 req/10s` для `X-RateLimit-Tier: strict`, fail-open при отказе Valkey).

#### Карты сетевых потоков в Cilium Hubble UI (eBPF L3/L4/L7)

**Namespace `pulsefeed` (рабочий контур микросервисов):** eBPF-карта реальных соединений показывает входящий трафик от `istio-ingressgateway` в 2 реплики `gateway-service`, распределение на `feed-service`, `recsys-service:8000`, `article-service`, `user-service` и `interaction-service`, исходящие вызовы к хранилищам `postgres:5432`, `mongodb:27017`, `kafka:9092`, `valkey:6379`, а также отправку трейсов в `otel-collector` и связь с `istiod:15012`.

![Cilium Hubble UI — карта межсервисных eBPF-потоков в namespace pulsefeed](screenshots/image%20copy%208.png)

**Namespace `istio-system` (Control Plane и Edge Ingress):** отображает контрольную плоскость `istiod` (порт `15012` — раздача xDS-конфигураций и mTLS-сертификатов всем Envoy sidecars в `pulsefeed`) и точку входа `istio-ingressgateway`.

![Cilium Hubble UI — контрольная плоскость istiod:15012 и istio-ingressgateway в namespace istio-system](screenshots/image%20copy%2012.png)

**Namespace `data` (изолированный слой данных под `CiliumNetworkPolicy`):** подтверждает, что к портам `postgres:5432`, `mongodb:27017`, `kafka:9092` и `valkey:6379` подключаются исключительно разрешённые микросервисы `pulsefeed` и локальные экспортеры `kafka-exporter` / `valkey-exporter`.

![Cilium Hubble UI — изолированный слой данных (PostgreSQL, MongoDB, Kafka, Valkey и экспортеры) в namespace data](screenshots/image%20copy%2013.png)

### 7.3 Выбор стека Observability: сравнение и аргументация (Часть 4)

| Слой | Рассмотренные варианты | Выбрано в PulseFeed | Обоснование выбора и альтернативы на масштабе |
|---|---|---|---|
| **Метрики** | Prometheus vs **VictoriaMetrics** vs InfluxDB | **Prometheus 2.55 + Alertmanager** | Нативный PromQL и сервис-дискавери K8s/Istio (`:15020/stats/prometheus` + `kafka-exporter` + `valkey-exporter`). На масштабе > 50M серий логично мигрировать на **VictoriaMetrics Cluster** (в 3–5× меньше RAM при полной совместимости с PromQL/Grafana). |
| **Логи** | **Loki + Promtail** vs VictoriaLogs vs ELK vs SigNoz | **Loki 3.2 + Promtail DaemonSet** | Индексирует только labels (~200 MB RAM против 2–4+ GB у ELK/Elasticsearch), бесшовная связка `derivedFields` по `TraceId` → Tempo в 1 клик в Grafana. На большом объёме полнотекстового поиска альтернатива — **VictoriaLogs** или **SigNoz (ClickHouse)**. |
| **Трейсы** | **Tempo** vs Jaeger vs Uptrace | **Grafana Tempo 2.6 + OTel Collector** | Минимальное потребление RAM без внешней БД-индекса, нативный `tracesToLogsV2` ↔ Loki внутри единого интерфейса Grafana. |

### 7.4 Алертинг (Alertmanager) и AI/ML-мониторинг

В Prometheus подключены 5 правил алертинга (доставляются в **Alertmanager** на `http://localhost:9093`):

| Алерт | Условие (PromQL) | Severity | Назначение |
|---|---|---|---|
| `RateLimiterRejectingTraffic` | `sum(rate(gateway_rate_limiter_requests_total{decision="rejected"}[1m])) > 0.2` | `warning` | Всплеск отказов `HTTP 429` |
| `IstioCircuitBreakerTripped` | `max(envoy_cluster_outlier_detection_ejections_active{cluster_name=~".*recsys-service.*"}) > 0` | `critical` | Envoy исключил вышедший из строя под `RecSysService` |
| `FeedRecSysFallbackActive` | `sum(increase(feed_recsys_fallback_total[2m])) > 0` | `warning` | `FeedService` перешёл на Valkey-эвристику |
| `KafkaConsumerLagHigh` | `max(kafka_consumergroup_lag) > 100` | `warning` | Рост отставания потребителей Kafka |
| `RecSysInferenceSlowP95` | `histogram_quantile(0.95, sum(rate(recsys_inference_duration_seconds_bucket[2m])) by (le)) > 0.25` | `warning` | Деградация скорости инференса RecSys |

В преднастроенном дашборде Grafana (`pulsefeed-overview`) реализованы панели **AI/ML-мониторинга**: p95 латентности инференса по стратегиям, доля `is_cold_start`, счётчик пустых выдач `recsys_empty_recommendations_total`, онлайн-атрибуция кликов `recsys_online_interactions_total{strategy, event_type}`, срабатывания fallback и актуальный размер проиндексированного каталога.

**Настроенные правила алертинга в Prometheus (`http://localhost:9090/alerts`, штатное состояние):** все 5 правил загружены из `/etc/prometheus/alert_rules.yml` и в нормальной работе стенда находятся в статусе `Inactive` (0 активных инцидентов).

![Prometheus Alerts — 5 настроенных правил алертинга с PromQL-условиями в штатном состоянии](screenshots/image%20copy%207.png)

---

## 8. Нагрузочное тестирование и валидация платформы (Часть 6)

### 8.1 Нагрузочный тест Locust (Задание 6.1)

Сценарий `loadtest/locustfile.py` (`-u 24 -r 6 -t 45s`: 16 `ReaderUser`, 3 `PublisherUser`, 5 `RateLimitBurstUser`):

| Эндпоинт | Запросов | Ошибок | Median (ms) | p95 (ms) | RPS |
|---|---:|---:|---:|---:|---:|
| `GET /api/v1/feed/[userId]` | 790 | 0 (0.00%) | 10 | 180 | 17.61 |
| `POST /api/v1/interactions` (Kafka) | 788 | 0 (0.00%) | 12 | 120 | 17.56 |
| `GET /api/v1/articles/[id]` | 306 | 0 (0.00%) | 4 | 8 | 6.82 |
| `GET /api/v1/articles/[id]/similar` | 306 | 0 (0.00%) | 8 | 200 | 6.82 |
| `GET /api/v1/feed/[cold_start]` | 157 | 0 (0.00%) | 8 | 190 | 3.50 |
| `POST /api/v1/articles` (PG + Kafka) | 59 | 0 (0.00%) | 16 | 23 | 1.31 |
| `GET /api/v1/articles [rate-limit-burst]` | 2 095 | 0 (429 ожидаемы) | 2 | 4 | 46.69 |
| **Aggregated** | **4 501** | **0 (0.00%)** | **5** | **22** | **100.32** |

### 8.2 Chaos-проверка Istio Circuit Breaker и Fallback (Задание 6.2)

Проведена автоматическим скриптом `loadtest/run_validation.py`:
- **Rate Limiter (strict tier `5/10s`)**: из 10 подряд запросов первые **5 → `HTTP 200`**, следующие **5 → `HTTP 429`** с заголовками `X-RateLimit-Remaining: 0` и `Retry-After: 10`.
- **Фаза A (отказ 1 из 2 подов `recsys-service` через `POST /admin/chaos` → `503`)**: **25/25** клиентских запросов `GET /api/v1/feed/...?nocache=true` завершились **`HTTP 200`** с **0 fallback**; в Prometheus зафиксированы `envoy_cluster_outlier_detection_ejections_active = 1` и `envoy_cluster_upstream_rq_retry = 4`, а **Alertmanager** поднял критический алерт **`IstioCircuitBreakerTripped`**.
- **Фаза B (отказ обоих подов `recsys-service`)**: **8/8** запросов завершились **`HTTP 200`** за счёт автоматического fallback `FeedService` на Valkey (`fallbackUsed: true`, `strategyUsed: "heuristic_valkey_trending"`).
- **Фаза C**: снятие chaos-флагов и автоматическое восстановление пула.

**Срабатывание алертов в Prometheus во время chaos-теста (`Firing (2)`):** при инжекции `HTTP 503` на поды `recsys-service` одновременно перешли в статус `Firing` критический алерт `IstioCircuitBreakerTripped` (Envoy исключил вышедший из строя под) и предупреждение `FeedRecSysFallbackActive` (`FeedService` переключился на Valkey fallback).

![Prometheus Alerts — активные алерты IstioCircuitBreakerTripped и FeedRecSysFallbackActive во время chaos-теста](screenshots/image%20copy%2010.png)

**Доставка критического алерта `IstioCircuitBreakerTripped` в Alertmanager (`http://localhost:9093`):** подтверждает сквозной маршрут `Envoy sidecar (:15020) → Prometheus → Alertmanager` при срабатывании Outlier Detection (`severity="critical"`).

![Alertmanager — полученный критический алерт IstioCircuitBreakerTripped](screenshots/image%20copy%2011.png)

**Доставка алерта `FeedRecSysFallbackActive` в Alertmanager:** фиксирует переход `FeedService` на автономную эвристику Valkey при полном отказе ML-подов (`severity="warning"`).

![Alertmanager — полученный алерт FeedRecSysFallbackActive при переходе на Valkey fallback](screenshots/image%20copy%209.png)

### 8.3 Валидация Observability и Grafana (Задание 6.3)

Подтверждена работоспособность **14/14** scrape-таргетов Prometheus (`UP`), **13/13** приложений в Loki (с `TraceId`), сквозных трейсов в Tempo и метрик на дашборде Grafana:
- Отказы Rate Limiter (`HTTP 429`): **2 075** (`gateway_rate_limiter_requests_total{decision="rejected"}`).
- Kafka produced / consumed: **3 471** / **14 282** событий; замеры produce-латентности (**3 471**) и e2e consumer lag (**7 140**); `kafka_topic_partition_current_offset` = **3 571**.
- MongoDB холодный архив: **910** архивированных событий и **2 561** архивированная статья на момент теста.
- Istio Circuit Breaker ejections: **2**, upstream retries: **8**, `FeedService` fallbacks: **16**, `RecSysService` served: **992**.

**Дашборд Grafana `pulsefeed-overview` (платформа, Rate Limiter, Istio и Kafka):** зафиксирован всплеск трафика под Locust — `Gateway Rate Limiter` отбивает burst-запросы (`allowed` и `429 rejected` ~50 req/s), панель `Istio Service Mesh RPS` показывает распределение HTTP-кодов по микросервисам (`200`, `201`, `202`, `429`), а панели Kafka отражают p95 латентность записи/доставки, throughput, consumer lag и наполнение партиций (`~2 500` статей и поток взаимодействий).

![Grafana pulsefeed-overview — Gateway Rate Limiter, Istio Service Mesh RPS и метрики Apache Kafka](screenshots/image%20copy%205.png)

**Дашборд Grafana `pulsefeed-overview` (AI/ML-мониторинг RecSys и Valkey):** отображает `RecSys Inference Latency (p95 by Strategy)`, распределение запросов по стратегиям (`RecSys Strategy Mix`), онлайн-сигналы по типам событий и сводные счётчики проиндексированного каталога (`Indexed Articles: 2 565`, `Active Users: 1 001`, `Valkey Cache Hit %: 25.9%`).

![Grafana pulsefeed-overview — задержки инференса RecSys, микс стратегий, размер каталога и Valkey Cache Hit %](screenshots/image%20copy%204.png)

---

## 9. Рекомендательная система (PrEng. RecSys — Части I, II, III)

### 9.1 Датасет: Microsoft MIND-small (MSN News, English)

Для исключения синтетических игрушечных данных выбран промышленный англоязычный датасет **Microsoft MIND-small** (`mteb/mind_small` + каталог метаданных и Wikidata-сущностей `linxinyuan/mind`, исходно 101 527 статей MSN News). Воспроизводимый срез (`data/prepare_dataset.py`):
- **2 509** реальных англоязычных новостей (`title`, `abstract`, `category`, `subcategory`, `tags`, `publishedAt`);
- **1 000** активных пользователей (≥ 10 уникальных прочитанных статей);
- **26 590** хронологических взаимодействий (`click`, `read_complete`);
- **14 рубрик**: `news`, `lifestyle`, `sports`, `finance`, `tv`, `foodanddrink`, `health`, `movies`, `autos`, `travel`, `music`, `entertainment`, `video`, `weather`.

### 9.2 Часть I — Реализованные подходы (4 ML-модели + 2 эвристики)

Все 6 стратегий реализованы в `services/recsys-service/app/models.py` и доступны в живом API (`?strategy=...`):

1. **Content-Based Filtering (`content`)**: TF-IDF (`max_features=10000`, `ngram_range=(1, 2)`, `sublinear_tf=True`, `stop_words="english"`, L2) по взвешенному тексту (`title × 2 + abstract + category + subcategory + tags`); профиль пользователя — recency-взвешенное среднее векторов прочитанных статей (`0.5 .. 1.5`), ранжирование по косинусному сходству.
2. **Item-Based Collaborative Filtering (`cf`)**: разреженная матрица взаимодействий с логарифмическими весами событий (`read_complete=3.0`, `bookmark=2.5`, `like=2.0`, `click=1.0`), IUF-нормализацией по пользователям и L2 по айтемам → разреженная матрица совстречаемостей $S = \hat{R}^T \hat{R}$ (обнулённая диагональ).
3. **Matrix Factorization (`svd`)**: низкоранговое разложение `TruncatedSVD` (`n_components=48`) в латентное пространство пользователей и статей ($u_i \cdot v_j$).
4. **Hybrid + Diversity Reranker (`hybrid`, основная прод-стратегия)**:
   $$\text{score}(u, i) = 0.65 \cdot \text{Content}(u, i) + 0.20 \cdot \text{ItemCF}(u, i) + 0.05 \cdot \text{SVD}(u, i) + 0.10 \cdot \text{PopFresh}(i)$$
   где $\text{PopFresh}(i) = 0.75 \cdot \text{PopNorm}(i) + 0.25 \cdot e^{-0.0096 \cdot \text{age\_hours}}$ (период полураспада свежести ~72ч), поверх топ-40 кандидатов применяется **Category-Capped Diversity Reranking** (≤ 3 статей одной рубрики в топ-10).
5. **Эвристика 1 — Popular / Trending (`popular`)**: глобальная популярность + свежесть; работает как автоматический cold-start внутри RecSys и как автономный **Valkey fallback** в `FeedService`.
6. **Эвристика 2 — Same-Category / Recently Viewed (`category`)**: берёт рубрику последней прочитанной статьи пользователя и выдаёт лучшие свежие материалы этой рубрики.

### 9.3 Часть II (a) — Проблемы и ограничения подходов RecSys

| # | Проблема | Возможное решение | Недостатки решения | Обсуждение (Best Practices) |
|---|---|---|---|---|
| **1** | **Cold Start** (новые пользователи и срочные новости; критично для CF/SVD) | Онбординг-опрос любимых рубрик + `popular` для юзера; онлайн TF-IDF векторизация через Kafka `articles.published` для новой статьи (реализовано) | Опрос повышает ранний отток (*early churn*); чистый `popular` усиливает popularity bias; онлайн TF-IDF не знает новых OOV-слов/имён до retrain | Неявный прогрессивный cold-start без анкет: контекстные тренды + **in-session personalization** после 1–2 кликов (Valkey `recent`) + **Contextual Bandits** (5–15% exploration) + плотные эмбеддинги (E5/BGE) против OOV |
| **2** | **Этика, Brand Safety и Filter Bubble** (в нашем тесте `content` уронил энтропию рубрик до `0.91`, а `category` — до `0.00`; CF подмешивает таблоид/криминал к серьёзным новостям) | Blocklist/allowlist рубрик, токсичность/кликбейт-классификатор, diversity reranking (`max_per_category=3` или MMR) | Падает краткосрочный CTR (кликбейт и узкие темы кликаются чаще); хрупкость ручных правил и ложные блокировки | **Multi-Objective Optimization** (клик + `dwell_time` + `read_complete` + editorial score), раздельные слоты (*editorial* + *personalized* + *serendipity*), пользовательский контроль и guardrail-метрики Entropy/ILD в A/B |
| **3** | **Popularity Bias (Matthew Effect)** (`popular` на MIND покрывает лишь **0.6%** каталога — 15 из 2 509 статей!) | Inverse Propensity / power-law damping $1 / \text{pop}(i)^\alpha$ + гибридизация с Content-Based (покрытие выросло до **33.6%–49.3%**) | Чрезмерный штраф за популярность выталкивает нишевые статьи в ущерб Precision@K и главным новостям дня | В новостях breaking news должны видеть все: разделять блок «Главное сейчас» и персональную ленту (long-tail hybrid) |
| **4** | **Data Sparsity и «Серые овцы» (Gray Sheep)** (плотность матрицы MIND ≈ **1.06%**, в большом проде < 0.05%) | Латентная факторизация (SVD/ALS), Wikidata-сущности из MIND, автоматическое подмешивание Content-Based | SVD требует переобучения и плохо ловит резкие смены интереса; контентное сглаживание теряет поведенческий стиль | Двухэтапная архитектура (**Two-Tower Retrieval + GBDT/Deep Reranker**) + плавный fallback с CF на Content при низкой уверенности |
| **5** | **Shilling / Click-Farm накрутки** (боты продвигают фейки в `trending` и Item-CF) | Valkey Rate Limiting на Gateway, фильтрация кликов с `dwellTime < 3s` (bounce), дедупликация по `userId`/сессии | Риск ложной блокировки корпоративных NAT; задержка обновления трендов | Периметровый Rate Limiting по JWT/fingerprint + робастные агрегаты (усечённый логарифм уникальных авторизованных читателей) |

### 9.4 Часть II (b) — Проблемы и ограничения RecSys в продакшене

| # | Проблема в проде | Возможное решение | Недостатки решения | Обсуждение (Best Practices) |
|---|---|---|---|---|
| **1** | **Высокий Latency / Tail Latency** (пересчёт сходств на запрос, N+1 запросы к БД) | Предвычисленные SciPy CSR-матрицы (**0.32 ms**), Valkey кэш ленты (20s) + batch-гидрация `POST /articles/lookup`, ANN-индексы (HNSW/FAISS/Qdrant) | Кэш даёт устаревание пока TTL не истёк; ANN приближённый (небольшая потеря Recall) и требует RAM | В PulseFeed кэш ленты инвалидируется **событийно через Kafka** сразу после клика; на > 100k статей — разделение на Retrieval (ANN, 10 ms) и Ranking (25 ms) |
| **2** | **Устаревание модели (Model Staleness)** (новости живут 2–6 часов) | Онлайн-обновление через Kafka (`articles.published`, `user.interactions`) + частый scheduled retrain (`/admin/retrain`) + freshness decay | Пики CPU/RAM при retrain, риск рассинхронизации памяти между репликами | Разделять **медленный слой** (версионированный batch-retrain с holdout-гейтом) и **быстрый потоковый слой** (Kafka → Valkey / Feature Store) |
| **3** | **Feedback Loops & Position Bias** (модель учится только на том, что сама показала сверху) | Логирование impressions с позицией, обучение с **IPS** (Inverse Propensity Weighting), 5–10% exploration-трафика | Рост объёма логов в Kafka/Cold Store в 10–30×; временное проседание UX на exploration-слотах | Контекстные бандиты (LinUCB / Thompson Sampling) + negative sampling при сохранении показов |
| **4** | **Train-Serving Skew** (офлайн-признаки считаются иначе, чем в онлайне) | Единый код `RecSysEngine` для `evaluate.py` и `main.py` (реализовано), point-in-time feature logging, Feature Store (Feast) | Инфраструктурная сложность и добавочная сетевая задержка чтения фичей | Начинать с единого переиспользуемого модуля фичей и строго хронологического сплита; внедрять Feature Store с ростом команды |
| **5** | **Отказы ML-сервиса и каскадные сбои** (OOM при retrain, Python GIL-спайки) | Двухуровневая защита (проверена в chaos-тесте): Istio Circuit Breaker Outlier Detection + Retries + Valkey heuristic fallback в `FeedService` | Во время полного fallback временно теряется персонализация; агрессивный CB может ложно выбивать под | Всегда проектировать ML как **degradable dependency** с автономным fallback вне ML-процесса и алертом `FeedRecSysFallbackActive` |

### 9.5 Часть III — Офлайн-метрики, Бизнес-метрики и Прод-мониторинг

#### Реальные офлайн-метрики на Microsoft MIND-small
Строгий **хронологический 80/20 сплит** по каждому пользователю без data leakage (`services/recsys-service/app/evaluate.py`, 400 тестовых пользователей, 2 509 англоязычных статей, 20 870 обучающих кликов, время обучения 0.124s):

| Стратегия | Тип | P@5 | P@10 | R@5 | R@10 | NDCG@5 | NDCG@10 | HR@10 | Cov@10 | ILD@10 | Entropy@10 | Latency (ms) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **`popular`** | Эвристика 1 | 0.0085 | 0.0090 | 0.0073 | 0.0158 | 0.0092 | 0.0132 | 0.0850 | **0.0060** | **0.9897** | **2.4948** | **0.023** |
| **`category`** | Эвристика 2 | 0.0125 | **0.0123** | **0.0119** | **0.0227** | 0.0118 | 0.0170 | **0.1125** | 0.0674 | 0.9539 | **0.0000** | 0.068 |
| **`content`** | ML: TF-IDF | 0.0120 | 0.0117 | 0.0108 | 0.0212 | 0.0137 | **0.0186** | 0.1075 | **0.4930** | 0.8682 | 0.9119 | 0.105 |
| **`cf`** | ML: Item-CF | 0.0080 | 0.0088 | 0.0064 | 0.0144 | 0.0089 | 0.0122 | 0.0800 | 0.4619 | 0.9877 | 2.1265 | 0.205 |
| **`svd`** | ML: TruncatedSVD | 0.0050 | 0.0068 | 0.0040 | 0.0111 | 0.0050 | 0.0085 | 0.0650 | 0.1068 | 0.9885 | 2.1277 | 0.041 |
| **`hybrid`** | **ML: Hybrid + Div** | **0.0135** | 0.0112 | 0.0117 | 0.0196 | **0.0138** | 0.0171 | 0.1075 | 0.3356 | 0.9486 | 1.9975 | 0.318 |

**Ключевые выводы:**
1. **`hybrid`** обеспечивает лучший продуктовый баланс: максимальные **Precision@5 (`0.0135`)** и **NDCG@5 (`0.0138`)**, **+29.5% по NDCG@10** относительно `popular`, **56× выше покрытие каталога** (`33.6%` vs `0.6%`), субмиллисекундный инференс (**0.32 ms**) и **> 2× выше разнообразие рубрик** (`Entropy = 1.9975`), чем у чистого `content` (`0.9119`).
2. Эксперимент наглядно подтверждает классические ограничения: `popular` замыкается на 15 хитах (`Cov = 0.6%`), `category` создаёт 100%-й пузырь (`Entropy = 0.00`), `content` силён по NDCG@10 (`0.0186`) и покрытию (`49.3%`), но сужает интересы (`ILD = 0.8682`), а `cf`/`svd` на разреженных новостях уступают контентно-гибридной модели.

#### Бизнес-метрики: ожидания бизнеса vs реальность внедрения

| Бизнес-метрика | Ожидания бизнеса | Реалистичный результат и подводные камни |
|---|---|---|
| **CTR** (`Clicks / Impressions`) | +20–40% сразу после запуска | Реалистично +5–15% после спада эффекта новизны; оптимизация голого CTR плодит кликбейт и снижает доверие |
| **Read-Through Rate (RTR)** (`ReadCompletes / Clicks`) | Рост вовлечённости | Главный «честный» индикатор качества: дочитывание (`dwell_time >= 30s`) отсекает случайные и кликбейтные клики |
| **Dwell Time & Session Depth** | Пропорциональный рост RPM | Каннибализация главной страницы: суммарное время растёт плавнее (+3–8%) |
| **Retention (D1 / D7 / D30)** | Сильный скачок возвращаемости | Долгосрочный эффект проявляется лишь через 2–4 недели A/B-теста |
| **Guardrail-метрики** | Не должны проседать | Задержка тяжёлой ML-модели (+300 ms) способна полностью «съесть» выигрыш от релевантности; обязателен контроль Bounce Rate (< 5s), p95 Latency и Category Entropy |

**Онлайн-мониторинг бизнес-сигналов в Grafana (`Online Business Signals`):** детализация живого потока событий (`click`, `like`, `bookmark`, `read_complete`, `unlike`, `unbookmark`) в разрезе стратегий рекомендаций (`hybrid`, `content`, `cf`, `popular`, `category`), позволяющая сравнивать вовлечённость стратегий в реальном времени.

![Grafana — детализация панели Online Business Signals (атрибуция событий по стратегиям рекомендаций)](screenshots/image%20copy%206.png)

#### Направления дальнейшего развития модели
1. Замена TF-IDF на плотные эмбеддинги (`intfloat/multilingual-e5-small` / BGE) + векторный ANN-поиск (Qdrant/FAISS) для снятия проблемы OOV и синонимов.
2. Двухэтапное ранжирование: multi-channel retrieval (Content + Item-CF + Freshness) → GBDT-реранкер (LightGBM / CatBoost) по контекстным фичам (время суток, устройство, история рубрик, свежесть).
3. Онлайн A/B-роутинг средствами **Istio `VirtualService`** (canary weight split 90/10 между версиями модели) с автоматическим сравнением бизнес-метрик в Grafana.

---

## 10. Точки доступа и команды воспроизведения

- **Исходный код проекта (GitHub):** [https://github.com/Zancrow20/LLMs](https://github.com/Zancrow20/LLMs) (каталог `task-sysdes-recsys/`)

### Живые точки доступа локального кластера (`kind-pulsefeed`)
- **Портал читателя (Reader UI)**: http://localhost:8080/reader
- **Админская панель (Admin UI)**: http://localhost:8080/
- **Единый Swagger UI (все 6 сервисов)**: http://localhost:8080/swagger
- **Grafana (дашборд `pulsefeed-overview`)**: http://localhost:3000
- **Prometheus**: http://localhost:9090
- **Alertmanager**: http://localhost:9093
- **Cilium Hubble UI (eBPF-сеть)**: http://localhost:12000

### Команды воспроизведения и работы с Structurizr DSL
```bash
# Проверка состояния кластера и подов
kubectl get pods -A | grep -E "pulsefeed|data|observability|istio|cilium"

# Валидация и локальный просмотр C4-диаграмм Structurizr
structurizr validate -w task-sysdes-recsys/diagrams/workspace.dsl
structurizr local task-sysdes-recsys/diagrams

# Нагрузочный тест Locust + Chaos-валидация Circuit Breaker и Fallback
uv run --with locust locust -f task-sysdes-recsys/loadtest/locustfile.py --host http://localhost:8080 --headless -u 24 -r 6 -t 45s
python3 task-sysdes-recsys/loadtest/run_validation.py
```
