# PulseFeed — Distributed News Feed Platform + RecSys

Распределённая микросервисная платформа персонализированной ленты новостей (**C# .NET 8 + Python 3.12**) с интегрированной рекомендательной системой на реальном англоязычном датасете **Microsoft MIND-small (MSN News)**, развёрнутая в многоузловом Kubernetes (`kind` + **Cilium eBPF CNI** + **Istio Service Mesh** + **PLG/LGTM Observability**).

---

## Навигация по отчётным документам

- **[Отчёт_PulseFeed_Исламов_Ильдар.pdf](Отчёт_PulseFeed_Исламов_Ильдар.pdf)** — **Готовый PDF-отчёт** для сдачи преподавателю со всеми диаграммами Structurizr C4 (L1–L7), отрендеренными UML-диаграммами (L4 Code + 4 Sequence), скриншотами живого стенда и математическими формулами.
- **[REPORT.md](REPORT.md)** — **Итоговый сводный отчёт (Markdown)** по всем заданиям (Distributed System + Infra + RecSys) со встроенными PNG-диаграммами и скриншотами.
- **[diagrams/workspace.dsl](diagrams/workspace.dsl)** — C4-модель в Structurizr DSL (+ сохранённая раскладка `diagrams/workspace.json`, отрендеренные PNG в `diagrams/png/` и исходники UML в `diagrams/mermaid/`).

---

## Архитектура микросервисов (`services/`)

| Сервис | Язык | Реплики | Назначение |
|---|---|---:|---|
| `GatewayService` | C# (.NET 8, YARP) | 2 | L7 API Gateway + Valkey Distributed Rate Limiter (`HTTP 429`) + Unified Swagger + Web UIs |
| `ArticleService` | C# (.NET 8) | 2 | Каталог новостей (**PostgreSQL** `articles` + **Valkey** + Kafka Producer `articles.published`) |
| `UserService` | C# (.NET 8) | 2 | Профили читателей (**PostgreSQL** `users` + **Valkey** cache-aside) |
| `InteractionService` | C# (.NET 8) | 2 | Клики/реакции (**Kafka** Producer + Consumer → **MongoDB Cold** + **Valkey** + Event-Sourcing) |
| `FeedService` | C# (.NET 8) | 2 | Сборка ленты, кэш в **Valkey**, Kafka invalidator, **fallback-эвристика** при отказе RecSys |
| `RecSysService` | Python 3.12 (FastAPI) | 2 | Content-Based (TF-IDF), Item-Based CF, TruncatedSVD, Hybrid + Diversity, Popular, Same-Category + Chaos |

---

## Порты локального кластера (`kind-pulsefeed`)

| Сервис | URL |
|---|---|
| **Портал читателя (PulseFeed News)** | `http://localhost:8080/reader` |
| **Админская панель (Admin UI / RecSys Console)** | `http://localhost:8080/` |
| **Unified Swagger UI (все 6 микросервисов в одном UI)** | `http://localhost:8080/swagger` |
| **Grafana (дашборд PulseFeed, Loki Logs, Tempo Traces)** | `http://localhost:3000` (anonymous Admin / `admin:admin`) |
| **Prometheus (метрики + Alert Rules)** | `http://localhost:9090` |
| **Alertmanager** | `http://localhost:9093` |
| **Cilium Hubble UI (eBPF service map)** | `http://localhost:12000` |

---

## Быстрый старт (воспроизведение с нуля)

```bash
# 1. Подготовка датасета Microsoft MIND-small и офлайн-оценка моделей
python3 data/prepare_dataset.py
PYTHONPATH=services/recsys-service python3 services/recsys-service/app/evaluate.py

# 2. Создание 3-узлового кластера kind + Cilium (native routing для Docker Desktop/OrbStack) + Istio
kind create cluster --config infra/kind/kind-config.yaml
cilium install --set ipam.mode=kubernetes --set operator.replicas=1 \
  --set cni.exclusive=false --set socketLB.hostNamespaceOnly=true \
  --set routingMode=native --set autoDirectNodeRoutes=true \
  --set ipv4NativeRoutingCIDR=10.244.0.0/16 \
  --set hubble.enabled=true --set hubble.relay.enabled=true --set hubble.ui.enabled=true
cilium status --wait
kubectl patch svc -n kube-system hubble-ui \
  -p '{"spec":{"type":"NodePort","ports":[{"name":"http","port":80,"targetPort":8081,"nodePort":31234}]}}'
istioctl install -y -f infra/kind/istio-operator.yaml

# 3. Сборка образов и загрузка в kind
bash scripts/build-and-load.sh

# 4. Деплой инфраструктуры, БД, Kafka, микросервисов, Istio и Observability
kubectl apply -f infra/k8s/namespaces.yaml
kubectl apply -f infra/k8s/data/data-stack.yaml
kubectl apply -f infra/k8s/observability/grafana-dashboard.yaml -f infra/k8s/observability/observability-stack.yaml
kubectl apply -f infra/k8s/apps/apps.yaml
kubectl apply -f infra/k8s/istio/mesh-traffic.yaml -f infra/k8s/istio/cilium-network-policy.yaml
kubectl wait --for=condition=Ready pods --all -n pulsefeed --timeout=180s

# 5. Заполнение каталога статей и первичных взаимодействий
python3 scripts/seed-data.py http://localhost:8080

# 6. Нагрузочное тестирование Locust и автоматическая валидация Circuit Breaker / Grafana
uv run --with locust locust -f loadtest/locustfile.py --host http://localhost:8080 --headless -u 20 -r 5 -t 60s
python3 loadtest/run_validation.py
```
