workspace "PulseFeed" "C4-модель распределённой платформы персонализированной ленты новостей с рекомендательной системой (Distributed System + Infra + RecSys)" {

    !identifiers hierarchical

    model {
        reader = person "Читатель" "Просматривает персонализированную ленту новостей, открывает статьи, ставит лайки и закладки (/reader)"
        editor = person "Редактор / Newsroom" "Публикует срочные новости и управляет каталогом статей через API и админскую панель"
        sre = person "SRE / ML-инженер" "Контролирует SLO, метрики Kafka/Istio/RecSys, алерты, логи, трейсы и запускает нагрузочные/chaos-тесты"

        dataset = softwareSystem "Microsoft MIND-small" "Открытый англоязычный датасет новостей MSN News (2 509 статей, 1 000 пользователей, 26 590 кликов)" "External"

        pulsefeed = softwareSystem "PulseFeed Platform" "Распределённая микросервисная платформа персонализированной новостной ленты (C# .NET 8 + Python FastAPI + Kafka EDA + RecSys)" {

            group "Routing & Edge (Namespace: istio-system & pulsefeed)" {
                ingress = container "Istio IngressGateway" "Точка входа кластера (Edge L7 HTTP :80 -> NodePort :30080), балансировка трафика на реплики GatewayService" "Envoy Proxy, Istio 1.32" "Gateway"
                gateway = container "GatewayService" "YARP API Gateway (маршрутизация URL по сервисам), Valkey Rate Limiter (120/10s, strict 5/10s), Swagger (/swagger), Портал читателя (/reader) и Админская панель (/)" "C# .NET 8, ASP.NET Core, YARP" "Gateway" {
                    gwRateLimit = component "ValkeyRateLimitingMiddleware" "Распределённый fixed-window Rate Limiter через Valkey INCR+EXPIRE (HTTP 429, fail-open)" "IMiddleware"
                    gwYarp = component "YARP Reverse Proxy" "Декларативная L7-маршрутизация из appsettings.json на 5 доменных микросервисов" "YARP 2.2"
                    gwSwagger = component "SwaggerProxyEndpoints" "Проксирование OpenAPI JSON всех 5 микросервисов в единый Swagger UI (/swagger)" "Vertical Slice (IEndpoint)"
                    gwStatic = component "Static Web UIs" "Портал читателя (/reader) и Админская панель (/)" "HTML5, CSS3, Vanilla JS"
                }
            }

            group "Domain Microservices (Namespace: pulsefeed, istio-injection=enabled)" {
                article = container "ArticleService" "Каталог новостных статей (CRUD, batch-импорт, гидрация), публикация событий в Kafka" "C# .NET 8, Npgsql, Confluent.Kafka" {
                    artEndpoints = component "Article Vertical Slices" "ListArticles, GetArticle, LookupArticles, PublishArticle, BatchImportArticles" "IEndpoint Slices"
                    artRepo = component "ArticleRepository" "PostgreSQL CRUD + Valkey cache-aside (article:{id}, TTL 10m)" "Npgsql, StackExchange.Redis"
                    artPub = component "ArticleEventPublisher" "Публикация ArticlePublishedEvent в Kafka (key=articleId, Snappy)" "Confluent.Kafka"
                    artInit = component "ArticleSchemaInitializer" "Автоматическая инициализация схемы и индексов таблицы articles" "IHostedService"
                }

                users = container "UserService" "Реестр профилей читателей (имя, email, предпочитаемые рубрики), кэш профилей" "C# .NET 8, Npgsql" {
                    usrEndpoints = component "User Vertical Slices" "ListUsers, GetUser, CreateUser (+batch), UpdateUser (PATCH)" "IEndpoint Slices"
                    usrRepo = component "UserRepository" "PostgreSQL таблица users + Valkey cache-aside (user:profile:{id})" "Npgsql, StackExchange.Redis"
                    usrInit = component "UserSchemaInitializer" "Инициализация таблицы users и дефолтного профиля U10197" "IHostedService"
                }

                interaction = container "InteractionService" "Приём пользовательских событий, Event-Sourcing проекция реакций (like/unlike, bookmark/unbookmark) и холодное архивирование" "C# .NET 8, MongoDB.Driver, Confluent.Kafka" {
                    intRecord = component "RecordInteraction Endpoint" "POST /api/v1/interactions -> синхронная запись в Kafka user.interactions (HTTP 202)" "Vertical Slice"
                    intHistory = component "GetUserHistory Endpoint" "История Valkey + Event-Sourcing проекция активных like/bookmark из MongoDB" "Vertical Slice"
                    intRemove = component "RemoveReaction Endpoint" "DELETE /users/{id}/reactions/{type}/{aid} -> удаление в MongoDB + undo-событие в Kafka" "Vertical Slice"
                    intAnalytics = component "GetColdAnalytics Endpoint" "Aggregation Pipeline по MongoDB interactions_cold и articles_cold" "Vertical Slice"
                    intWorker = component "KafkaColdArchiver Worker" "Потребляет user.interactions и articles.published -> MongoDB Cold + Valkey recent/trending" "BackgroundService"
                }

                feed = container "FeedService" "Оркестрация персонализированной ленты и блока похожих статей, кэш-инвалидация и graceful fallback при отказе ML" "C# .NET 8, Typed HttpClient, Confluent.Kafka" {
                    feedGet = component "GetPersonalizedFeed Endpoint" "GET /api/v1/feed/{userId}: Valkey cache -> RecSysClient -> ValkeyFallback -> ArticleCatalogClient" "Vertical Slice"
                    feedSim = component "GetSimilarArticles Endpoint" "GET /api/v1/articles/{id}/similar (content / cf / category + fallback)" "Vertical Slice"
                    feedRecClient = component "RecSysClient" "Typed HttpClient к RecSysService через Istio Circuit Breaker (Outlier Detection) и Retries" "IHttpClientFactory"
                    feedArtClient = component "ArticleCatalogClient" "Batch-гидрация метаданных статей POST /api/v1/articles/lookup" "IHttpClientFactory"
                    feedFallback = component "ValkeyFallbackProvider" "Автономный fallback на Valkey trending:articles / articles:fresh при отказе RecSys" "Resilience Component"
                    feedWorker = component "FeedEventConsumer Worker" "Инвалидирует feed:{uid}:* при кликах и обновляет articles:fresh при публикациях" "BackgroundService"
                }

                recsys = container "RecSysService" "ML- и эвристическое ранжирование новостей, онлайн-обновление из Kafka, офлайн-метрики и Chaos-эндпоинт" "Python 3.12, FastAPI, scikit-learn, SciPy" {
                    recApi = component "FastAPI Router & Chaos Guard" "/recommend, /similar, /metrics/offline, /admin/retrain, /admin/chaos (HTTP 503 injection)" "FastAPI"
                    recContent = component "Content-Based (TF-IDF)" "TF-IDF (10k features, bigrams, English stopwords) + косинусное сходство с профилем пользователя" "scikit-learn"
                    recCf = component "Item-Based CF" "Разреженная IUF/L2-нормализованная матрица совстречаемости айтемов S = R^T R" "SciPy CSR"
                    recSvd = component "Matrix Factorization (SVD)" "Низкоранговое разложение TruncatedSVD (48 латентных факторов)" "scikit-learn"
                    recHybrid = component "Hybrid Fusion & Diversity Reranker" "0.65 Content + 0.20 CF + 0.05 SVD + 0.10 PopFresh + cap <= 3 статей рубрики в top-10" "RecSysEngine"
                    recHeur = component "Heuristic Baselines" "Popular/Trending (cold-start) и Same-Category/Recently-Viewed" "RecSysEngine"
                    recKafka = component "Online Kafka Updater" "Подписка на articles.published (онлайн TF-IDF индексация) и user.interactions (CTR метрики)" "confluent-kafka"
                }
            }

            group "Data & Streaming Tier (Namespace: data, CiliumNetworkPolicy)" {
                postgres = container "PostgreSQL 16" "OLTP RDBMS: таблицы articles и users (ACID, B-Tree индексы, TEXT[] массивы)" "PostgreSQL 16 Alpine" "Database"
                mongodb = container "MongoDB 7" "NoSQL холодное хранилище: коллекции interactions_cold и articles_cold" "MongoDB 7" "Database"
                valkey = container "Valkey 8" "In-memory кэш (article/feed/user), счётчики Rate Limiter, recent-история и trending ZSET для fallback" "Valkey 8 Alpine" "Database"
                kafka = container "Apache Kafka 3.8 (KRaft)" "Событийная шина EDA без ZooKeeper: топики articles.published (3p) и user.interactions (3p)" "Apache Kafka 3.8" "Queue"
                exporters = container "Data Exporters" "kafka-exporter (:9308) и valkey-exporter (:9121) для Prometheus" "Go Exporters"
            }
        }

        obs = softwareSystem "Observability Stack (PLG / LGTM)" "Сбор метрик, логов, распределённых трейсов, алертинг и eBPF-наблюдаемость" {
            otel = container "OpenTelemetry Collector" "Приём OTLP gRPC (:4317) трейсов от всех C# и Python сервисов, батчинг в Tempo" "OTel Collector Contrib"
            prometheus = container "Prometheus + Alertmanager" "Сбор метрик (Envoy merged :15020 + exporters), 5 правил алертинга (Circuit Breaker, Rate Limit, Lag, Fallback)" "Prometheus 2.55, Alertmanager 0.27" "Database"
            loki = container "Loki + Promtail" "Агрегация структурированных JSON-логов всех 13 приложений с TraceId" "Grafana Loki 3.2" "Database"
            tempo = container "Grafana Tempo" "Хранилище распределённых трейсов со сквозной связкой с Loki" "Grafana Tempo 2.6" "Database"
            grafana = container "Grafana" "Преднастроенный дашборд PulseFeed (Gateway, Kafka, Istio CB, RecSys ML/Business) на :3000" "Grafana 11.3"
            hubble = container "Cilium Hubble UI" "eBPF-наблюдаемость сетевых потоков L3/L4/L7 и проверка CiliumNetworkPolicy на :12000" "Cilium 1.20 / Hubble"
        }

        # --- Actor relationships ---
        reader -> pulsefeed.ingress "Чтение ленты, лайки, закладки, профиль" "HTTPS/HTTP :8080"
        editor -> pulsefeed.ingress "Публикация статей, анализ метрик" "HTTP/REST :8080"
        sre -> obs.grafana "Анализ дашбордов, логов и трейсов" "HTTP :3000"
        sre -> obs.prometheus "PromQL и статус алертов" "HTTP :9090 / :9093"
        sre -> obs.hubble "Карта eBPF-потоков" "HTTP :12000"
        sre -> pulsefeed.ingress "Нагрузочные тесты Locust и chaos-валидация" "HTTP :8080"
        dataset -> pulsefeed.article "Первичная загрузка 2 509 англоязычных новостей" "Batch JSON"
        dataset -> pulsefeed.users "Загрузка 1 000 профилей читателей" "Batch JSON"
        dataset -> pulsefeed.recsys "Обучение и офлайн-оценка моделей (80/20 split)" "JSONL"

        # --- Edge & Gateway ---
        pulsefeed.ingress -> pulsefeed.gateway "Ingress-балансировка (2 реплики)" "HTTP :8080"
        pulsefeed.gateway.gwRateLimit -> pulsefeed.valkey "INCR + EXPIRE счётчиков квот" "RESP :6379"
        pulsefeed.gateway.gwRateLimit -> pulsefeed.gateway.gwYarp "Пропуск запроса при соблюдении лимита"
        pulsefeed.gateway.gwStatic -> pulsefeed.gateway.gwYarp "Вызовы REST API из браузера"
        pulsefeed.gateway.gwSwagger -> pulsefeed.gateway.gwYarp "Агрегация OpenAPI JSON (/swagger)"

        pulsefeed.gateway -> pulsefeed.article "/api/v1/articles/* & OpenAPI" "HTTP (Istio mTLS)"
        pulsefeed.gateway -> pulsefeed.users "/api/v1/users/* & OpenAPI" "HTTP (Istio mTLS)"
        pulsefeed.gateway -> pulsefeed.interaction "/api/v1/interactions, /history, /analytics" "HTTP (Istio mTLS)"
        pulsefeed.gateway -> pulsefeed.feed "/api/v1/feed/*, /similar" "HTTP (Istio mTLS)"
        pulsefeed.gateway -> pulsefeed.recsys "/api/v1/recsys/*" "HTTP (Istio mTLS)"

        pulsefeed.gateway.gwYarp -> pulsefeed.article.artEndpoints "/api/v1/articles/*" "HTTP (Istio mTLS)"
        pulsefeed.gateway.gwYarp -> pulsefeed.users.usrEndpoints "/api/v1/users/*" "HTTP (Istio mTLS)"
        pulsefeed.gateway.gwYarp -> pulsefeed.interaction.intRecord "/api/v1/interactions" "HTTP (Istio mTLS)"
        pulsefeed.gateway.gwYarp -> pulsefeed.interaction.intHistory "/api/v1/users/{id}/history" "HTTP (Istio mTLS)"
        pulsefeed.gateway.gwYarp -> pulsefeed.interaction.intRemove "/api/v1/users/{id}/reactions/*" "HTTP (Istio mTLS)"
        pulsefeed.gateway.gwYarp -> pulsefeed.interaction.intAnalytics "/api/v1/analytics/cold-stats" "HTTP (Istio mTLS)"
        pulsefeed.gateway.gwYarp -> pulsefeed.feed.feedGet "/api/v1/feed/{userId}" "HTTP (Istio mTLS)"
        pulsefeed.gateway.gwYarp -> pulsefeed.feed.feedSim "/api/v1/articles/{id}/similar" "HTTP (Istio mTLS)"
        pulsefeed.gateway.gwYarp -> pulsefeed.recsys.recApi "/api/v1/recsys/*" "HTTP (Istio mTLS)"

        # --- ArticleService internals ---
        pulsefeed.article.artEndpoints -> pulsefeed.article.artRepo "Чтение/запись статей"
        pulsefeed.article.artEndpoints -> pulsefeed.article.artPub "Публикация события"
        pulsefeed.article.artRepo -> pulsefeed.postgres "SQL CRUD (articles)" "TCP :5432"
        pulsefeed.article.artRepo -> pulsefeed.valkey "Cache-aside (article:{id})" "RESP :6379"
        pulsefeed.article.artInit -> pulsefeed.postgres "DDL схемы articles" "TCP :5432"
        pulsefeed.article.artPub -> pulsefeed.kafka "Produce articles.published" "Kafka :9092"

        # --- UserService internals ---
        pulsefeed.users.usrEndpoints -> pulsefeed.users.usrRepo "CRUD профилей"
        pulsefeed.users.usrRepo -> pulsefeed.postgres "SQL CRUD (users)" "TCP :5432"
        pulsefeed.users.usrRepo -> pulsefeed.valkey "Cache-aside (user:profile:{id})" "RESP :6379"
        pulsefeed.users.usrInit -> pulsefeed.postgres "DDL схемы users" "TCP :5432"

        # --- InteractionService internals ---
        pulsefeed.interaction.intRecord -> pulsefeed.kafka "Produce user.interactions (key=userId)" "Kafka :9092"
        pulsefeed.interaction.intHistory -> pulsefeed.valkey "Чтение recent-списка" "RESP :6379"
        pulsefeed.interaction.intHistory -> pulsefeed.mongodb "Event-Sourcing проекция like/bookmark" "Mongo :27017"
        pulsefeed.interaction.intRemove -> pulsefeed.mongodb "Удаление активной реакции" "Mongo :27017"
        pulsefeed.interaction.intRemove -> pulsefeed.kafka "Produce unlike/unbookmark" "Kafka :9092"
        pulsefeed.interaction.intAnalytics -> pulsefeed.mongodb "Агрегации холодного архива" "Mongo :27017"
        pulsefeed.kafka -> pulsefeed.interaction.intWorker "Consume (interaction-cold-archiver)" "Kafka :9092"
        pulsefeed.interaction.intWorker -> pulsefeed.mongodb "Архивирование событий и статей" "Mongo :27017"
        pulsefeed.interaction.intWorker -> pulsefeed.valkey "Обновление recent и trending ZSET" "RESP :6379"

        # --- FeedService internals ---
        pulsefeed.feed.feedGet -> pulsefeed.valkey "Cache-aside (feed:{uid}:*)" "RESP :6379"
        pulsefeed.feed.feedGet -> pulsefeed.feed.feedRecClient "Запрос ранжирования"
        pulsefeed.feed.feedGet -> pulsefeed.feed.feedFallback "Fallback при 5xx / Circuit Open"
        pulsefeed.feed.feedGet -> pulsefeed.feed.feedArtClient "Гидрация метаданных"
        pulsefeed.feed.feedSim -> pulsefeed.feed.feedRecClient "Запрос похожих статей"
        pulsefeed.feed.feedSim -> pulsefeed.feed.feedFallback "Fallback при отказе RecSys"
        pulsefeed.feed.feedSim -> pulsefeed.feed.feedArtClient "Гидрация метаданных"
        pulsefeed.feed.feedRecClient -> pulsefeed.recsys.recApi "GET /recommend, /similar (Istio CB + Retry)" "HTTP :8000"
        pulsefeed.feed.feedArtClient -> pulsefeed.article.artEndpoints "POST /api/v1/articles/lookup" "HTTP :8080"
        pulsefeed.feed.feedFallback -> pulsefeed.valkey "ZREVRANGE trending:articles / articles:fresh" "RESP :6379"
        pulsefeed.kafka -> pulsefeed.feed.feedWorker "Consume (feed-cache-invalidator)" "Kafka :9092"
        pulsefeed.feed.feedWorker -> pulsefeed.valkey "Инвалидация feed:{uid}:* и запись articles:fresh" "RESP :6379"

        # --- RecSysService internals ---
        pulsefeed.recsys.recApi -> pulsefeed.recsys.recHybrid "Гибридное ранжирование"
        pulsefeed.recsys.recApi -> pulsefeed.recsys.recHeur "Popular / Same-Category"
        pulsefeed.recsys.recApi -> pulsefeed.valkey "Свежая история user:{uid}:recent" "RESP :6379"
        pulsefeed.recsys.recHybrid -> pulsefeed.recsys.recContent "Вес 0.65"
        pulsefeed.recsys.recHybrid -> pulsefeed.recsys.recCf "Вес 0.20"
        pulsefeed.recsys.recHybrid -> pulsefeed.recsys.recSvd "Вес 0.05"
        pulsefeed.recsys.recHybrid -> pulsefeed.recsys.recHeur "PopFresh 0.10"
        pulsefeed.kafka -> pulsefeed.recsys.recKafka "Consume (recsys-online-updater)" "Kafka :9092"
        pulsefeed.recsys.recKafka -> pulsefeed.recsys.recContent "Инкрементальная TF-IDF индексация"
        pulsefeed.recsys.recKafka -> pulsefeed.recsys.recHeur "Онлайн-популярность и CTR"

        # --- Data Exporters & Observability ---
        pulsefeed.exporters -> pulsefeed.kafka "Сбор оффсетов и consumer lag" "Kafka :9092"
        pulsefeed.exporters -> pulsefeed.valkey "Сбор статистики кэша" "RESP :6379"

        pulsefeed.gateway -> obs.otel "OTLP трейсы" "gRPC :4317"
        pulsefeed.article -> obs.otel "OTLP трейсы" "gRPC :4317"
        pulsefeed.users -> obs.otel "OTLP трейсы" "gRPC :4317"
        pulsefeed.interaction -> obs.otel "OTLP трейсы" "gRPC :4317"
        pulsefeed.feed -> obs.otel "OTLP трейсы" "gRPC :4317"
        pulsefeed.recsys -> obs.otel "OTLP трейсы" "gRPC :4317"
        obs.otel -> obs.tempo "Экспорт батчей спанов" "OTLP :4317"

        obs.prometheus -> pulsefeed.ingress "Scrape Envoy stats" "HTTP :15020"
        obs.prometheus -> pulsefeed.gateway "Scrape merged metrics" "HTTP :15020"
        obs.prometheus -> pulsefeed.article "Scrape merged metrics" "HTTP :15020"
        obs.prometheus -> pulsefeed.users "Scrape merged metrics" "HTTP :15020"
        obs.prometheus -> pulsefeed.interaction "Scrape merged metrics" "HTTP :15020"
        obs.prometheus -> pulsefeed.feed "Scrape merged metrics" "HTTP :15020"
        obs.prometheus -> pulsefeed.recsys "Scrape merged metrics" "HTTP :15020"
        obs.prometheus -> pulsefeed.exporters "Scrape Kafka & Valkey metrics" "HTTP :9308 / :9121"

        obs.grafana -> obs.prometheus "PromQL дашборды" "HTTP :9090"
        obs.grafana -> obs.loki "LogQL + TraceId links" "HTTP :3100"
        obs.grafana -> obs.tempo "Trace drill-down" "HTTP :3200"

        # --- C4 L6: Deployment Environment (Kubernetes Multi-Node) ---
        deploymentEnvironment "Kubernetes (kind)" {
            k8sCluster = deploymentNode "macOS Host (Apple Silicon) — kind Cluster (Cilium 1.20 eBPF CNI)" "3 узла: control-plane + worker + worker2 · cni.exclusive=false · socketLB.hostNamespaceOnly=true" "Kubernetes v1.37 + OrbStack" {
                nsIstio = deploymentNode "Namespace: istio-system" "Istio 1.32 Control Plane (istiod) + Edge Ingress" "Istio Mesh" {
                    k8sIngress = infrastructureNode "Istio IngressGateway" "Envoy Proxy Edge (:80 -> NodePort :30080), балансировка трафика в кластер" "Envoy / Istio 1.32" "Gateway"
                }
                nsApp = deploymentNode "Namespace: pulsefeed (istio-injection=enabled)" "12 подов (6 сервисов × 2 реплики), Envoy sidecar в каждом поде, mTLS PERMISSIVE" "App Tier" {
                    k8sGateway = infrastructureNode "GatewayService (×2)" "YARP L7 Proxy, Valkey Rate Limiter (HTTP 429), Unified Swagger (/swagger), UI (/reader, /)" "C# .NET 8" "Gateway"
                    k8sCore = infrastructureNode "Core Microservices (×2 each)" "ArticleService · UserService · InteractionService · FeedService" "C# .NET 8 (8 pods)" "Container"
                    k8sRecsys = infrastructureNode "RecSysService (×2)" "TF-IDF · Item-CF · SVD · Hybrid + Diversity · Istio CB Outlier Detection" "Python 3.12 FastAPI" "Container"
                }
                nsData = deploymentNode "Namespace: data (CiliumNetworkPolicy: data-tier-isolation)" "eBPF L3/L4 изоляция: доступ только из pulsefeed / observability / data" "Stateful Tier" {
                    k8sValkey = infrastructureNode "Valkey 8" "Cache, Rate Limit, recent/trending fallback (:6379)" "Deployment" "Database"
                    k8sPg = infrastructureNode "PostgreSQL 16" "OLTP: таблицы articles и users (:5432)" "StatefulSet" "Database"
                    k8sMongo = infrastructureNode "MongoDB 7" "Cold Archive: interactions_cold, articles_cold (:27017)" "StatefulSet" "Database"
                    k8sKafka = infrastructureNode "Apache Kafka 3.8 (KRaft)" "articles.published (3p), user.interactions (3p) (:9092)" "StatefulSet" "Queue"
                }
                nsObs = deploymentNode "Namespace: observability & kube-system" "PLG / LGTM Stack + eBPF Network Visibility" "Observability Tier" {
                    k8sOtel = infrastructureNode "OTel Collector -> Tempo & Loki" "OTLP трейсы (:4317) + Promtail JSON-логи с TraceId" "Tracing & Logs" "Observability"
                    k8sProm = infrastructureNode "Prometheus + Alertmanager" "Scrape Envoy :15020 + kafka/valkey exporters, 5 алертов (:9090 / :9093)" "Monitoring" "Observability"
                    k8sGrafana = infrastructureNode "Grafana + Cilium Hubble UI" "Дашборд pulsefeed-overview (:3000) и карта eBPF-потоков (:12000)" "Visualization" "Observability"
                }
            }

            k8sCluster.nsIstio.k8sIngress -> k8sCluster.nsApp.k8sGateway "HTTP :8080 (2 реплики)" "Istio VirtualService"
            k8sCluster.nsApp.k8sGateway -> k8sCluster.nsApp.k8sCore "L7 URL Routing" "Istio mTLS"
            k8sCluster.nsApp.k8sGateway -> k8sCluster.nsData.k8sValkey "Rate Limit INCR/EXPIRE" "RESP :6379"
            k8sCluster.nsApp.k8sCore -> k8sCluster.nsApp.k8sRecsys "GET /recommend, /similar" "Istio CB + Retry"
            k8sCluster.nsApp.k8sCore -> k8sCluster.nsData.k8sPg "SQL CRUD (articles, users)" "TCP :5432"
            k8sCluster.nsApp.k8sCore -> k8sCluster.nsData.k8sMongo "Cold Archive & Reactions" "TCP :27017"
            k8sCluster.nsApp.k8sCore -> k8sCluster.nsData.k8sValkey "Cache & Fallback ZSET" "RESP :6379"
            k8sCluster.nsApp.k8sCore -> k8sCluster.nsData.k8sKafka "Produce / Consume EDA" "Kafka :9092"
            k8sCluster.nsApp.k8sRecsys -> k8sCluster.nsData.k8sKafka "Online TF-IDF & CTR" "Kafka :9092"
            k8sCluster.nsApp.k8sRecsys -> k8sCluster.nsData.k8sValkey "Recent history" "RESP :6379"
            k8sCluster.nsObs.k8sProm -> k8sCluster.nsApp.k8sCore "Scrape :15020" "Prometheus"
            k8sCluster.nsObs.k8sProm -> k8sCluster.nsApp.k8sRecsys "Scrape ML :15020" "Prometheus"
            k8sCluster.nsObs.k8sProm -> k8sCluster.nsData.k8sKafka "kafka/valkey exporters" "HTTP :9308/:9121"
            k8sCluster.nsApp.k8sCore -> k8sCluster.nsObs.k8sOtel "OTLP spans & JSON logs" "gRPC :4317"
            k8sCluster.nsApp.k8sRecsys -> k8sCluster.nsObs.k8sOtel "OTLP spans & JSON logs" "gRPC :4317"
            k8sCluster.nsObs.k8sGrafana -> k8sCluster.nsObs.k8sProm "PromQL" "HTTP :9090"
            k8sCluster.nsObs.k8sGrafana -> k8sCluster.nsObs.k8sOtel "Tempo & Loki" "HTTP :3200/:3100"
        }

        # --- C4 L7: Network & Traffic Control Topology ---
        deploymentEnvironment "Network & Traffic" {
            zEdge = deploymentNode "1. Prod Edge Layer (Reference HA)" "Keepalived VRRP VIP (192.168.97.250) + HAProxy L7 leastconn + DDoS stick-table" "Edge HA" {
                netClients = infrastructureNode "Внешние клиенты" "Портал читателя (/reader), Админская панель (/), Swagger (/swagger), Locust" "Browser / HTTP Client" "External"
                netHaproxy = infrastructureNode "HAProxy + Keepalived" "Active/Backup VRRP VIP, L7 health-check :31521/healthz/ready, DDoS protection" "HAProxy / VRRP" "Gateway"
            }

            zIngress = deploymentNode "2. Ingress & Rate-Limit Perimeter" "Точка входа кластера и защита от всплесков трафика" "istio-system -> pulsefeed" {
                netIngress = infrastructureNode "Istio IngressGateway" "Envoy Edge L7 (:80 -> NodePort :30080), балансировка на реплики Gateway" "Envoy Proxy" "Gateway"
                netGateway = infrastructureNode "GatewayService (YARP + Limiter)" "L7 маршрутизация URL по 5 сервисам + Valkey Fixed-Window (120/10s, strict 5/10s -> HTTP 429)" "C# .NET 8 / YARP" "Gateway"
            }

            zMesh = deploymentNode "3. Istio Service Mesh (mTLS PERMISSIVE)" "Прозрачные Envoy Sidecars в namespace pulsefeed: шифрование, ретраи, таймауты и Circuit Breaker" "Envoy Sidecars" {
                netCoreMesh = infrastructureNode "Core API Mesh (×2 pods)" "FeedService · ArticleService · UserService · InteractionService (Retries 2×, Timeouts 2–15s)" "Istio VirtualService" "Container"
                netRecsysMesh = infrastructureNode "RecSys ML Mesh (×2 pods)" "DestinationRule Outlier Detection: consecutive5xxErrors=2 -> eject 30s (fallback в FeedService)" "Istio Circuit Breaker" "Container"
            }

            zData = deploymentNode "4. Cilium eBPF Zero-Trust Data Plane" "Namespace data: сетевая изоляция на уровне ядра Linux (eBPF)" "CiliumNetworkPolicy" {
                netCiliumGate = infrastructureNode "Cilium eBPF Policy Gate" "data-tier-isolation (VALID): allow ONLY from pulsefeed / observability / data; deny all else" "eBPF L3/L4 Firewall" "Policy"
                netPg = infrastructureNode "PostgreSQL 16" "TCP :5432 (articles, users)" "RDBMS" "Database"
                netValkey = infrastructureNode "Valkey 8" "RESP :6379 (cache, rate limit, fallback)" "In-Memory" "Database"
                netKafka = infrastructureNode "Apache Kafka 3.8" "TCP :9092 (articles.published, user.interactions)" "EDA Broker" "Queue"
                netMongo = infrastructureNode "MongoDB 7" "TCP :27017 (interactions_cold, articles_cold)" "NoSQL Cold" "Database"
            }

            zObs = deploymentNode "5. Telemetry & Network Audit" "Сквозная наблюдаемость трафика, алерты и eBPF-аудит" "observability" {
                netObs = infrastructureNode "PLG/LGTM + Alertmanager + Hubble" "Envoy stats :15020 · OTLP :4317 · Hubble eBPF :12000 · Alerts: CB / 429 / Lag / Fallback" "Prometheus / Grafana / Hubble" "Observability"
            }

            zEdge.netClients -> zEdge.netHaproxy "HTTPS / HTTP :80" "TLS / L7"
            zEdge.netHaproxy -> zIngress.netIngress "NodePort :30080" "L7 leastconn"
            zIngress.netIngress -> zIngress.netGateway "HTTP :8080" "Envoy -> YARP"
            zIngress.netGateway -> zMesh.netCoreMesh "L7 URL Routing (/api/v1/*)" "Istio mTLS"
            zIngress.netGateway -> zData.netCiliumGate "Rate-Limit квоты (RESP :6379)" "eBPF allow"
            zMesh.netCoreMesh -> zMesh.netRecsysMesh "GET /recommend, /similar" "Istio CB + 2× Retry"
            zMesh.netCoreMesh -> zData.netCiliumGate "SQL / Cache / Kafka / Mongo" "eBPF allow"
            zMesh.netRecsysMesh -> zData.netCiliumGate "Recent :6379 & Kafka :9092" "eBPF allow"
            zData.netCiliumGate -> zData.netPg "TCP :5432" "Allowed"
            zData.netCiliumGate -> zData.netValkey "RESP :6379" "Allowed"
            zData.netCiliumGate -> zData.netKafka "TCP :9092" "Allowed"
            zData.netCiliumGate -> zData.netMongo "TCP :27017" "Allowed"
            zMesh.netCoreMesh -> zObs.netObs "Metrics :15020 · OTLP :4317" "Telemetry"
            zMesh.netRecsysMesh -> zObs.netObs "ML & CB Metrics :15020" "Telemetry"
        }
    }

    views {
        systemLandscape "l0-landscape" "System Landscape: PulseFeed, датасет MIND и стек Observability" {
            include *
            autoLayout tb 320 240
        }

        systemContext pulsefeed "l1-context" "C4 Level 1 — System Context: акторы и внешние связи PulseFeed" {
            include *
            autoLayout tb 320 240
        }

        container pulsefeed "l2-containers" "C4 Level 2 — Container Diagram: 6 микросервисов, шина Kafka и полиглотное хранилище" {
            include *
            exclude obs
            exclude pulsefeed.exporters
            autoLayout tb 300 220
        }

        component pulsefeed.feed "l3-components-feed" "C4 Level 3 — Components: FeedService (кэш, Istio-клиенты, Valkey fallback, Kafka)" {
            include *
            exclude "pulsefeed.gateway -> pulsefeed.valkey"
            exclude "pulsefeed.gateway -> pulsefeed.article"
            exclude "pulsefeed.gateway -> pulsefeed.recsys"
            exclude "pulsefeed.article -> pulsefeed.valkey"
            exclude "pulsefeed.article -> pulsefeed.kafka"
            exclude "pulsefeed.kafka -> pulsefeed.recsys"
            exclude "pulsefeed.recsys -> pulsefeed.valkey"
            autoLayout lr 300 220
        }

        component pulsefeed.recsys "l3-components-recsys" "C4 Level 3 — Components: RecSysService (TF-IDF, Item-CF, SVD, Hybrid, Heuristics, Kafka)" {
            include *
            exclude "pulsefeed.gateway -> pulsefeed.valkey"
            exclude "pulsefeed.gateway -> pulsefeed.feed"
            exclude "pulsefeed.feed -> pulsefeed.valkey"
            exclude "pulsefeed.kafka -> pulsefeed.feed"
            autoLayout lr 300 220
        }

        component pulsefeed.interaction "l3-components-interaction" "C4 Level 3 — Components: InteractionService (EDA, Event-Sourcing реакций, MongoDB Cold)" {
            include *
            exclude "pulsefeed.gateway -> pulsefeed.valkey"
            autoLayout lr 300 220
        }

        dynamic pulsefeed "l5-dynamic-feed" "C4 Level 5 — Dynamic: чтение персонализированной ленты и асинхронный EDA-цикл клика" {
            reader -> pulsefeed.ingress "GET /api/v1/feed/U10197"
            pulsefeed.ingress -> pulsefeed.gateway "Ingress-балансировка"
            pulsefeed.gateway -> pulsefeed.valkey "Проверка Rate Limit"
            pulsefeed.gateway -> pulsefeed.feed "Проксирование на FeedService"
            pulsefeed.feed -> pulsefeed.recsys "GET /recommend (Istio CB + Retry)"
            pulsefeed.feed -> pulsefeed.article "Batch lookup метаданных"
            pulsefeed.article -> pulsefeed.postgres "SELECT articles при cache miss"
            reader -> pulsefeed.ingress "POST /api/v1/interactions (click/like)"
            pulsefeed.gateway -> pulsefeed.interaction "Приём события"
            pulsefeed.interaction -> pulsefeed.kafka "Produce user.interactions"
            pulsefeed.kafka -> pulsefeed.interaction "Cold Archive -> MongoDB"
            pulsefeed.kafka -> pulsefeed.feed "Инвалидация кэша ленты"
            pulsefeed.kafka -> pulsefeed.recsys "Онлайн-обновление профиля и CTR"
            autoLayout lr 300 220
        }

        deployment * "Kubernetes (kind)" "l6-deployment" "C4 Level 6 — Deployment: 3-узловой кластер kind + Cilium + Istio + Observability" {
            include *
            autoLayout tb 280 220
        }

        deployment * "Network & Traffic" "l7-network" "C4 Level 7 — Network & Traffic: Edge HA, Rate Limiter, Istio Circuit Breaker, Cilium eBPF Policy" {
            include *
            autoLayout tb 260 220
        }

        styles {
            relationship "Relationship" {
                routing Orthogonal
                dashed false
                thickness 2
                color #334155
                fontSize 22
            }
            element "Element" {
                color #ffffff
            }
            element "Person" {
                shape Person
                background #08427b
                stroke #052e56
            }
            element "Software System" {
                background #1168bd
                stroke #0b4884
            }
            element "Container" {
                background #438dd5
                stroke #2e6295
            }
            element "Gateway" {
                background #1d4ed8
                stroke #1e3a8a
            }
            element "Component" {
                background #85bbf0
                stroke #5d82a8
                color #0f172a
            }
            element "Database" {
                shape Cylinder
                background #0f766e
                stroke #115e59
            }
            element "Queue" {
                shape Pipe
                background #b45309
                stroke #78350f
            }
            element "Policy" {
                shape RoundedBox
                width 540
                background #9a3412
                stroke #431407
            }
            element "Observability" {
                background #4f46e5
                stroke #3730a3
            }
            element "External" {
                background #64748b
                stroke #475569
            }
            element "Group" {
                color #334155
            }
            element "Deployment Node" {
                background #f8fafc
                stroke #64748b
                color #0f172a
            }
        }
    }
}
