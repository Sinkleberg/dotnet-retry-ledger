window.LEDGER_EVIDENCE = {
  "dotnet_sdk": "8.0.428",
  "elapsed_ms": {
    "restore_and_build": 3259.95,
    "total_with_cleanup": 7120.62
  },
  "fictional": true,
  "monetary_unit": "USD cents",
  "observed": {
    "concurrent": {
      "committed_events": 1,
      "committed_receipts": 1,
      "elapsed_ms": 13.92,
      "equal_response_bodies": true,
      "no_partial_rows_visible": true,
      "postgres_lock_observed": true,
      "statuses": [
        201,
        200
      ]
    },
    "elapsed_ms": 215.86,
    "framework_runtime": "8.0.34",
    "key_conflict": {
      "extra_rows": 0,
      "reason": "request_key_bytes_differ",
      "same_parsed_rows": true,
      "status": 409
    },
    "lost_response": {
      "committed_before_retry": {
        "events": 1,
        "lines": 2,
        "receipts": 1
      },
      "elapsed_ms": 96.18,
      "extra_rows_on_retry": 0,
      "no_response_bytes": true,
      "retry_status": 200
    },
    "negative_controls": {
      "bare_cr": 422,
      "duplicate_invoice": 409,
      "extra_rows": 0,
      "malformed_utf8": 422,
      "utf16_bom": 422
    },
    "requests": 11,
    "rollback": {
      "elapsed_ms": 22.6,
      "first_status": 503,
      "receipt_line_event_counts": {
        "events": 3,
        "lines": 6,
        "receipts": 3
      },
      "retry_status": 201,
      "rows_after_failure": {
        "events": 2,
        "lines": 4,
        "receipts": 2
      }
    }
  },
  "owned_resources_removed": true,
  "postgres_audit": {
    "byte_evidence": [
      {
        "bytes": 84,
        "line_count": 2,
        "line_ending": "LF",
        "net_cents": 17842,
        "receipt_key": "concurrent-post-07",
        "sha256": "60c8b718ede17be110e00367de612c35cba7784286c10d7237462c6a421e06bb",
        "source": "concurrent.tsv",
        "utf8_bom": false
      },
      {
        "bytes": 99,
        "line_count": 2,
        "line_ending": "CRLF",
        "net_cents": 20325,
        "receipt_key": "response-drop-07",
        "sha256": "e67d06a28618b874555448284dab418e26417e00c8a8e27962df47267f0ba06b",
        "source": "lost-response.tsv",
        "utf8_bom": true
      },
      {
        "bytes": 83,
        "line_count": 2,
        "line_ending": "CRLF",
        "net_cents": 25955,
        "receipt_key": "rollback-retry-07",
        "sha256": "dd2c43b8efd54ce6608d20bafadd28febb2e13753c0c366fa65cb0970281efd3",
        "source": "rollback.tsv",
        "utf8_bom": false
      }
    ],
    "invoice_keys": [
      "000701",
      "000702",
      "000703",
      "000704",
      "000705",
      "000706"
    ],
    "lines": 6,
    "matching_payloads": 3,
    "net_cents": 64122,
    "outbox": 3,
    "receipts": 3
  },
  "runtime": {
    "cached_image": "sha256:3b0cda93be7c8dba2ed484d19393d93845dc3dafb88973e248ba8e6d99d784e1",
    "cpu_cap": 1,
    "database_port_binding": "IPv4 loopback",
    "host_mounts": 0,
    "memory_cap_mib": 384,
    "pid_cap": 64,
    "postgres_version": "17.11 (Debian 17.11-1.pgdg13+2)",
    "private_bridge": true,
    "read_only_root": true,
    "tmpfs_database": true
  },
  "schema_version": 1,
  "source_sha256": {
    "CheckoutHost.cs": "ae263bce5ecefedeefb2791d3e8c31e192ce8c3163e05b0c15e085290a71fd52",
    "Ledger.cs": "656a67bc8c3e09e8a9f3ab640ed48ac88afd0660a1453df7abeae08daecca522",
    "NuGet.Config": "fd79b58c2e338869066ddcc13c4099c21ab5171632c16e7b0093aff80d0fe355",
    "Payload.cs": "81bf095664ab61736ddf20ec8fa55d255e9895cfe3ef24e6bd0c6faeac81730c",
    "Program.cs": "c418494658a15dc94d86927874c627886c0c65706ca5b4458129ff93690c5a51",
    "RetryLedger.csproj": "81e7b47e4891967eb0e1aeb3c60f2d96d9cc6d3900d30a86b2756542cfa6069b",
    "fixtures/concurrent.tsv": "60c8b718ede17be110e00367de612c35cba7784286c10d7237462c6a421e06bb",
    "fixtures/invoice-conflict.tsv": "a127b5c309a0aa58c65c09241a599c99a640dd7634a246154d3c1598c06aefa8",
    "fixtures/lost-response.tsv": "e67d06a28618b874555448284dab418e26417e00c8a8e27962df47267f0ba06b",
    "fixtures/rollback.tsv": "dd2c43b8efd54ce6608d20bafadd28febb2e13753c0c366fa65cb0970281efd3",
    "global.json": "58d6c3ab32baa36cdd6e004f731c6b6bf8714a2eaa53a9e0b171702dc5c6e2f7",
    "run_demo.py": "7d0dbccfb2ee480c4044c344fa7a1e65cac2e748a1ca3904a7173c7d127ca2bd",
    "schema.sql": "6ee64f1476d5eb28b21206dcbafe5b4a00f6fcf1c48e00f8e3b0eafee85719a9",
    "snapshot.sql": "15f8c23760a9aad5b4d1d321016c708dcb7dbda2042112b45198ce4baa0d01d0"
  }
};
