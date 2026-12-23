# Metrics series bound

`MetricsSeriesBound` is the documented size of the Prometheus document one API host
exports. The bound test (`MetricsEndpointIntegrationTests.The_documented_series_bound_holds_under_a_populated_fixture`)
counts the series of a scrape and compares it with `MetricsSeriesBound.FixedSeries`.

## Per meter

Measured on .NET 10 in an isolated test process, with the populated fixture
(one tenant, one agent, one heartbeat, four storage areas):

| Meter | Series | What |
|-------|--------|------|
| `BackupPlatform` | 6 | agent heartbeat maximum (1) and five buckets |
| `Microsoft.AspNetCore.Authentication` | 53 | authenticate histogram, challenges and sign ins |
| `Microsoft.AspNetCore.Authorization` | 2 | authorization attempts |
| `Microsoft.AspNetCore.RateLimiting` | 38 | request lease histogram, active leases and requests |
| `Microsoft.AspNetCore.Routing` | 10 | match attempts |
| `Microsoft.AspNetCore.Hosting` | 156 | nine http server streams of 15 buckets, sum and count (153), plus three active requests |
| `System.Runtime` | 29 | runtime instruments, without `dotnet_exceptions_total` |
| Prometheus exporter | 1 | `target_info` |
| **Total** | **295** | |

## What grows

- Each new http server method, route or status stream adds 17 series (15 histogram
  buckets, sum and count); each new route adds one active requests series.
- A host that serves network storage can add http client streams, 17 series each.
- `dotnet_exceptions_total` is process-wide: one series per exception type the test
  process has seen, including tests that ran before this class. It is excluded from
  the count because the host cannot bound it.

## What does not grow

Storage areas add no series. The document held 298 series with 0, 4 and 8 storage
areas, so there is no per-area term in the bound. The same measurement showed the
per-area term that the bound used to carry had no meter behind it.

## Why the test class is serial

OpenTelemetry subscribes to meters by name across the whole process, so two API
hosts alive at the same time in one test process export each other's series. A
two-world test proved it by recording a labelled measurement through one world and
finding it in the other world's scrape. The metrics test class therefore runs in
the `MetricsSerial` collection with `DisableParallelization`, and the proof was
removed afterwards.
