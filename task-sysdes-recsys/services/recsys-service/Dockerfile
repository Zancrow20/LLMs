FROM python:3.12-slim

WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends gcc librdkafka-dev && rm -rf /var/lib/apt/lists/*

COPY services/recsys-service/pyproject.toml /app/pyproject.toml
RUN pip install --no-cache-dir \
    fastapi>=0.115.0 \
    "uvicorn[standard]>=0.32.0" \
    numpy>=1.26.0 \
    scipy>=1.13.0 \
    scikit-learn>=1.5.0 \
    redis>=5.1.0 \
    pymongo>=4.9.0 \
    confluent-kafka>=2.6.0 \
    prometheus-client>=0.21.0 \
    opentelemetry-api>=1.27.0 \
    opentelemetry-sdk>=1.27.0 \
    opentelemetry-instrumentation-fastapi>=0.48b0 \
    opentelemetry-exporter-otlp-proto-grpc>=1.27.0

COPY services/recsys-service/app /app/app
COPY data/articles.jsonl data/interactions.jsonl data/offline_metrics.json /app/data/

ENV RECSYS_DATA_DIR=/app/data
ENV PYTHONUNBUFFERED=1
EXPOSE 8000
CMD ["uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8000"]
