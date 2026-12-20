# .NET retry ledger

![A lost HTTP reply and successful retry connect to the same committed receipt with zero extra writes.](evidence/cover.png)

[Open the offline report](report.html) · [View the 2880×1800 screenshot](evidence/retry-evidence.png) · [Inspect the measured run](evidence/result.json)

This fictional ingestion service runs on ASP.NET Core 8 using Npgsql and PostgreSQL 17. An accepted upload stores its original TSV bytes, invoice lines in integer USD cents, and one outbox event in the same transaction. The integration run used actual loopback HTTP and a separate PostgreSQL observer.

## Observed results

| Case | Observed outcome |
| --- | --- |
| Reply lost after commit | The raw TCP client received no response bytes. A database observer saw the committed receipt before the explicit retry. The retry returned 200 and wrote nothing further. |
| Same key, different bytes | Removing the UTF-8 BOM and converting CRLF to LF preserved every parsed business row. The altered payload returned 409 and left the accepted bytes intact. |
| Concurrent key | Two actual requests overlapped. PostgreSQL reported the second backend waiting on a lock. Responses were 201 and 200 and contained the same receipt. One outbox event committed. |
| Failure before commit | An in-process test fault after all three kinds of writes returned 503. Another database session saw no extra receipt, invoice line, or outbox event. Retrying the same key returned 201. |
| Invalid input and duplicate invoice | Malformed UTF-8, a UTF-16 BOM, and bare carriage returns returned 422. A new batch containing a previously recorded invoice returned 409, including rollback of its earlier fresh line. |

Independent `psql` readback reconciled **3 receipts, 6 invoice lines, 3 outbox events, and $641.22**. All three accepted payloads matched their original bytes. The inputs include LF and Windows CRLF, UTF-8 with and without a BOM, accented labels, signed cents, and leading-zero invoice keys.

## Five-minute review

1. Open the offline report. Compare the **Reply lost after commit**, **Concurrent duplicate**, and **Failure before commit** rows.
2. In **Stored bytes**, inspect the CRLF and UTF-8 BOM sample. Compare the digest in the [structured result](evidence/result.json) with a local SHA-256 of [the original fixture](fixtures/lost-response.tsv).
3. Run `python -B -m unittest -v` from this directory. The tests verify the packaged receipt, exact source hashes, and independent checks that reject altered line assignments, normalized source bytes, and duplicate outbox events.
4. For a fresh database run, follow **Reproduce**. The runner fails if an expected HTTP status, lock observation, or database control differs.

## Reproduce

Use Windows, Python 3.12+, .NET 8 SDK, a running local Docker Desktop Linux engine and an already cached `postgres:17` image. The build restores pinned Npgsql 8.0.8 from the official NuGet source into your explicitly chosen scratch directory. Create that directory outside the source tree.

```text
python -B run_demo.py --scratch <owned-scratch-directory> --output <fresh-evidence-directory>
python -B -m unittest -v
node report-smoke.cjs <visual-output-directory>
```

The live command creates one unique container and a temporary private bridge. PostgreSQL has one dynamic loopback port, tmpfs data, a read-only root, no host mounts, and caps of one CPU, 384 MiB and 64 PIDs. The service itself binds only to loopback. The runner generates a short-lived database identity in process memory, checks the actual Docker binding, repeats the database identity check in ASP.NET, and verifies teardown after the run. The Docker image is used with `--pull=never`.

The offline verifier reads the packaged evidence without Docker. To capture a browser preview, use installed Playwright and Chromium. Set `LEDGER_NODE_MODULES` and `LEDGER_CHROMIUM` to the existing local paths if they differ from the bundled Windows defaults. The HTML report reads the packaged evidence directly.

## Scope

The fixture supports bounded TSV uploads with six-digit invoice keys, one uniform newline style per upload, and exact signed USD cents. Idempotency compares the original bytes under one receipt key. Faults are injected only by the integration harness. The test covers local transaction and HTTP behavior, plus creation of outbox events. Production authorization, outbox dispatch, live accounts, performance under load, and server failover remain outside this run.

## Three buyer-ready sentences

- I can build a .NET 8 ingestion endpoint that safely returns a committed receipt when a client retries after losing the response.
- In a fictional ledger, I verified a real PostgreSQL lock wait, a clean rollback after an injected failure, and exact preservation of Windows line endings and UTF-8 bytes.
- For an integration pilot, I can reconcile receipt keys, invoice cents, and outbox counts independently before accepting the release.
