# Hookline

Webhook delivery infrastructure in ASP.NET Core 8: accept an event, fan it out to every subscriber that wants it, sign each delivery with HMAC-SHA256, retry failures on an exponential backoff, dead letter what never lands, and replay it later.

**Live demo:** https://hookline-production-eb29af4d.up.railway.app (fire an event, watch the retries, kill it, replay it)

Svix and Hookdeck sell this as a service. This is a working implementation of the parts that make it hard: delivery semantics, a concurrency-safe queue, and signatures a subscriber can actually verify.

---

## What it does

| Capability | Where it lives |
| --- | --- |
| Ingest with idempotency keys | `IngestEventService`, unique index on `events.idempotency_key` |
| Fan-out by subscription pattern | `EventTypeMatcher`, `WebhookEndpoint.SubscribesTo` |
| HMAC-SHA256 signing with replay protection | `WebhookSigner`, `SignatureVerifier` |
| Retry with exponential backoff and a cap | `BackoffPolicy`, `Delivery.RecordFailure` |
| Dead letter queue and replay | `Delivery.Replay`, `ReplayService`, conditional `UPDATE` |
| Per-attempt log | `delivery_attempts` table, `DeliveryAttempt` |
| Concurrency-safe claiming | `DeliveryRepository.ClaimDueAsync` (one `UPDATE ... RETURNING`) |
| Per-endpoint secrets with rotation | `WebhookEndpoint.RotateSecret`, `AesGcmSecretProtector` |
| Public demo page | `/` in `src/Hookline.Api/wwwroot` |
| Health check for the platform | `/health` |

## Architecture

```
Hookline.Domain          entities, state machines, retry policy, signing scheme. No packages.
Hookline.Application     use cases, DTOs, ports (repositories, transport, clock, secret protector).
Hookline.Infrastructure  EF Core + SQLite, repositories, HTTP transport, AES-GCM, system clock.
Hookline.Api             minimal API endpoints, hosted dispatcher, demo page, Dockerfile.
```

Dependencies point inwards. `Domain` has no package references at all. `Application` never mentions EF Core, SQLite or ASP.NET. `Infrastructure` implements the ports `Application` declares. `Api` composes them.

The delivery state machine is in the entity, not in a service, so no caller can invent a transition:

```
Pending ──claim──▶ InFlight ──2xx──▶ Succeeded
   ▲                   │
   │                   └──failure, attempts left──▶ Pending (next_attempt_at = now + backoff)
   │                   └──failure, budget spent──▶ DeadLettered ──replay──▶ Pending
   └──replay (new attempt budget)─────────────────────────────────────────────┘
```

## Signing scheme

Every delivery is an HTTP `POST` with the raw event body and these headers:

```
X-Hookline-Signature: t=1767000000,v1=9f2c…,v1=41ab…      (one v1 per active secret)
X-Hookline-Timestamp: 1767000000
X-Hookline-Event-Id: 8f14e45f-ceea-467a-9f0b-1b7e6f0d2a11
X-Hookline-Delivery-Id: 3b1f… 
X-Hookline-Attempt: 2
X-Hookline-Event-Type: order.paid
```

The signed content is:

```
{eventId}.{timestamp}.{rawBody}
```

and `v1` is `lowercase hex(HMAC-SHA256(secret, signed content))`.

Two properties matter:

- **The event id is inside the signature.** A signature captured from one delivery cannot be replayed against a different event, because the id changes the HMAC input.
- **The timestamp is inside the signature.** A subscriber rejects anything older than its tolerance (5 minutes in the reference verifier). That is the replay protection: the same request replayed an hour later fails the freshness check even though the HMAC is still valid for that body.

Verification, in the shape a subscriber would write it (this is `SignatureVerifier` in the domain, which the demo's own subscriber uses):

```csharp
// 1. parse the header
// 2. reject if |now - t| > tolerance
// 3. recompute HMAC-SHA256 over $"{eventId}.{t}.{body}" with the endpoint secret
// 4. compare in constant time against every v1 in the header
var content = $"{eventId}.{timestamp}.{body}";
using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
var fresh = Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - timestamp) <= 300;
```

Node equivalent:

```js
const content = `${eventId}.${timestamp}.${rawBody}`;
const expected = crypto.createHmac('sha256', secret).update(content).digest('hex');
const valid = signatures.some(s => crypto.timingSafeEqual(Buffer.from(s, 'hex'), Buffer.from(expected, 'hex')));
```

### Secret rotation

`POST /api/v1/endpoints/{id}/rotate-secret` issues a new secret and keeps the old one signing for a window (24 hours by default). During the window the header carries two `v1` values, so a subscriber can deploy the new secret at its own pace; after the window the old secret is dropped by the maintenance sweep in the dispatcher.

Secrets are stored encrypted with AES-256-GCM (`AesGcmSecretProtector`) using a key from `Security:EncryptionKey`. The plaintext is returned exactly once, at creation or rotation, and never again.

## Retry schedule

Backoff is a pure function of the attempt number (`BackoffPolicy.DelayFor`), so this table is the code, not documentation that drifts:

| Failed attempt | Delay before the next attempt |
| --- | --- |
| 1 | 5 s |
| 2 | 10 s |
| 3 | 20 s |
| 4 | 40 s |
| 5 | 1 m 20 s |
| 6 | 2 m 40 s |
| 7 | 5 m 20 s |
| 8 | 10 m 40 s |
| 9 | 21 m 20 s |
| 10 | dead letter |

Defaults: base 5 s, multiplier 2, cap 6 h, 10 attempts per delivery, plus a deterministic jitter of ±15% derived from the delivery id so a batch that failed together does not come back as one burst. All of it is configuration (`Delivery:Backoff:*`), and the demo instance runs a compressed schedule (2 s base, 4 attempts) so a visitor sees the whole story in seconds.

Retry timing is jittered but reproducible: the same delivery always gets the same delay for the same attempt, which is why the test can assert bounds instead of hoping.

## Idempotent ingest

```
POST /api/v1/events
X-Event-Type: order.paid
Idempotency-Key: order-A-1043-paid
Content-Type: application/json

{"orderId":"A-1043","amount":4900}
```

- `201` with `duplicate: false` the first time.
- `200` with the same event id and `duplicate: true` on every retry.
- `400` if the key or the type is missing, or the body is not JSON.

Two producers retrying at the same instant cannot both win: the unique index on `events.idempotency_key` decides, the loser catches the constraint violation and returns the winner's event. The event row and all of its delivery rows are written in one `SaveChanges`, so an accepted event cannot exist without its deliveries.

## Concurrency-safe claiming

A worker claims a batch with a single statement (`DeliveryRepository.ClaimDueAsync`):

```sql
UPDATE deliveries
SET status = 1, lease_owner = @owner, lease_expires_at = @lease,
    attempt_count = attempt_count + 1, updated_at = @now
WHERE id IN (
    SELECT id FROM deliveries
    WHERE (status = 0 AND next_attempt_at <= @now)
       OR (status = 1 AND lease_expires_at IS NOT NULL AND lease_expires_at <= @now)
    ORDER BY next_attempt_at
    LIMIT @limit
)
RETURNING id;
```

Why this is safe:

- The sub-select and the update are one statement, so there is no read-then-write window. SQLite executes it under the database write lock, and two workers issuing it at the same time are serialised: the second one's sub-select can no longer see rows the first one moved to `InFlight`.
- The attempt counter is incremented at claim time, not at result time. A worker that dies mid-send consumes an attempt, which is the honest accounting: the delivery returns after its lease expires and eventually dead letters instead of retrying forever.
- `(status, next_attempt_at)` is indexed, so the sub-select is an index range scan.

`ClaimConcurrencyTests` proves it: 200 due deliveries, 6 workers claiming in a loop from separate connections, and the test asserts the union of what they took is exactly 200 ids with no duplicates. It runs the real repository against a real SQLite file, not a mock.

## Dead letter and replay

After the last allowed attempt the delivery becomes `DeadLettered` with the last status code, error and attempt log intact.

```
POST /api/v1/deliveries/{id}/replay     one delivery
POST /api/v1/events/{id}/replay         every dead lettered delivery of that event
```

Replay is a conditional update (`WHERE status = 3`), so two operators pressing replay at once cannot both win; the loser gets `409 Conflict`. A replay grants a fresh attempt budget and keeps the attempt numbers moving forward, so the log stays append-only and `(delivery_id, attempt_number)` stays unique.

## The demo page

`/` serves a page that fires real events at the service. Three scenarios:

1. **Deliver**: the subscriber accepts on the first attempt.
2. **Retry, then succeed**: two `500`s, then acceptance, with the live backoff countdown between attempts.
3. **Dead letter**: fails until the attempts run out, then a Replay button sends it again.

Each attempt shows the status code, latency, the response snippet, and whether the subscriber's signature check passed. The subscriber is `/demo/sink/{scenario}` inside the same app, and it verifies the HMAC with the same `SignatureVerifier` the documentation describes, so the page proves the scheme rather than illustrating it.

Everything the page shows is read back from the database through `/demo/state/{eventId}`. It polls only while a delivery is in flight, and only the fire endpoint is rate limited.

## API

| Method | Path | Purpose |
| --- | --- | --- |
| POST | `/api/v1/events` | Ingest an event (`X-Event-Type`, `Idempotency-Key`, raw JSON body) |
| GET | `/api/v1/events?limit=` | Recent events |
| GET | `/api/v1/events/{id}` | Event with its deliveries and attempts |
| POST | `/api/v1/events/{id}/replay` | Replay every dead letter of the event |
| GET | `/api/v1/endpoints` | Subscribers (secrets masked) |
| POST | `/api/v1/endpoints` | Create a subscriber, returns its secret once |
| PATCH | `/api/v1/endpoints/{id}` | Update name, URL, subscriptions |
| POST | `/api/v1/endpoints/{id}/rotate-secret` | Rotate, returns the new secret once |
| POST | `/api/v1/endpoints/{id}/disable`, `/enable` | Stop or resume fan-out to it |
| GET | `/api/v1/deliveries?status=&endpointId=&limit=` | Delivery queue |
| GET | `/api/v1/deliveries/{id}` | One delivery with its attempt log |
| POST | `/api/v1/deliveries/{id}/replay` | Replay one dead letter |
| GET | `/health` | Database reachability and queue depth |

Management endpoints require `X-Api-Key` when `Api:Key` is configured. The deployed demo instance uses `hookline-demo-key` so you can try the API with curl:

```bash
curl -s -X POST https://hookline-production-eb29af4d.up.railway.app/api/v1/events \
  -H "X-Api-Key: hookline-demo-key" \
  -H "X-Event-Type: order.paid" \
  -H "Idempotency-Key: order-A-1043" \
  -H "Content-Type: application/json" \
  -d '{"orderId":"A-1043","amount":4900}'
```

## Running it

```bash
dotnet run --project src/Hookline.Api
# http://localhost:5000, demo page at /
```

SQLite lives at `Storage:DatabasePath` (default `data/hookline.db`). The schema is created at startup.

```bash
dotnet test                       # 75 tests: domain, application, integration
docker build -t hookline .
docker run -p 8080:8080 -e Storage__DatabasePath=/tmp/hookline.db hookline
```

## Deployment

The app is a single process on purpose: the dispatcher is a `BackgroundService` in the same host, so a free-tier instance (0.5 GB RAM, one vCPU) runs the whole thing. Scaling out later means running the same image on another instance with `Dispatcher:Enabled` still true: the claim statement already makes multiple workers safe.

Container notes: listens on `8080` (`ASPNETCORE_URLS`), writes SQLite under `/tmp` because the container runs non-root with a read-only filesystem, and exposes `/health` for the platform health check.

## Design decisions and tradeoffs

- **At-least-once, not exactly-once.** A worker can die after the subscriber accepted the request but before the attempt was recorded, and the delivery will be retried. The event id and delivery id are in the headers so a subscriber can deduplicate; that is the standard contract.
- **SQLite instead of Postgres.** It keeps the deployment free and the whole system in one file, and the claim statement above is still atomic. The repository interface is the seam: swapping in Postgres means one `UPDATE ... RETURNING` with `FOR UPDATE SKIP LOCKED`.
- **The dispatcher sends one delivery at a time per worker.** Concurrency comes from leases and multiple workers, not from a thread pool inside one process. On one vCPU that is the right shape; the batch is claimed up front so the queue latency stays low.
- **No outbox on the producer side.** Ingest is synchronous: the API returns after the event and its deliveries are committed. A producer that needs stronger guarantees writes to its own outbox and retries with the same idempotency key, which this API handles.
- **Subscription matching is in memory.** Patterns are a domain rule (`order.*`, `*`), and expressing them in SQL would duplicate the rule. Endpoint counts are small; if that stops being true, cache the active set.
- **The demo compresses the retry schedule.** The page shows the schedule it is running, and the README documents the production defaults.

## What I would do next

- Keyset pagination and filtering on the delivery list, plus an operator UI over it.
- Per-endpoint rate limits and circuit breaking (a subscriber that is down should not consume the whole batch).
- Signature scheme v2 with asymmetric signing so subscribers can verify without holding a shared secret.
- A second delivery channel (SQS, Kafka) behind the same transport interface.
- Metrics endpoint (`/metrics`) with attempt latency histograms.
