#!/usr/bin/env node
/**
 * PulseFeed Rate Limiter (HTTP 429) verification script.
 *
 * Usage:
 *   node loadtest/test_rate_limit_429.mjs            # Default tier (120 req / 10s -> sends 140 req)
 *   node loadtest/test_rate_limit_429.mjs --strict   # Strict tier (5 req / 10s -> sends 10 req)
 */

const BASE_URL = process.env.BASE_URL ?? "http://localhost:8080";
const isStrict = process.argv.includes("--strict");
const totalRequests = isStrict ? 10 : 140;
const clientId = `js-burst-${Date.now()}`;

const headers = { "X-Client-Id": clientId };
if (isStrict) {
  headers["X-RateLimit-Tier"] = "strict";
}

console.log(
  `Sending ${totalRequests} requests to ${BASE_URL}/api/v1/articles?limit=5 ` +
    `(tier=${isStrict ? "strict: 5/10s" : "default: 120/10s"}, clientId=${clientId})...\n`
);

const stats = {};
let first429Sample = null;

async function sendOne(index) {
  const res = await fetch(`${BASE_URL}/api/v1/articles?limit=5`, { headers });
  stats[res.status] = (stats[res.status] ?? 0) + 1;

  const limit = res.headers.get("x-ratelimit-limit");
  const remaining = res.headers.get("x-ratelimit-remaining");
  const retryAfter = res.headers.get("retry-after");

  if (isStrict || res.status === 429) {
    if (isStrict) {
      console.log(
        `#${String(index).padStart(2, "0")} -> HTTP ${res.status} | ` +
          `limit=${limit} remaining=${remaining}` +
          (retryAfter ? ` retry-after=${retryAfter}s` : "")
      );
    }
    if (res.status === 429 && !first429Sample) {
      first429Sample = {
        status: res.status,
        headers: { limit, remaining, retryAfter },
        body: await res.json().catch(() => null),
      };
    }
  }
}

if (isStrict) {
  for (let i = 1; i <= totalRequests; i++) {
    await sendOne(i);
  }
} else {
  await Promise.all(
    Array.from({ length: totalRequests }, (_, idx) => sendOne(idx + 1))
  );
}

console.log("\nStatus summary:", stats);
if (first429Sample) {
  console.log("Sample HTTP 429 response:", JSON.stringify(first429Sample, null, 2));
} else {
  console.log("No 429 responses received — increase request count or ensure GatewayService is running.");
}
