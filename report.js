"use strict";

const data = window.LEDGER_EVIDENCE;
const q = (id) => document.getElementById(id);
const money = (cents) => new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" }).format(cents / 100);
const node = (tag, text, css) => {
  const part = document.createElement(tag);
  if (text !== undefined) part.textContent = text;
  if (css) part.className = css;
  return part;
};

function metric(title, amount, note, primary) {
  const box = node("div", undefined, primary ? "metric primary" : "metric");
  box.append(node("p", title, "metric-label"), node("strong", amount, "metric-value"), node("p", note, "metric-note"));
  return box;
}

function control(title, response, note, fault) {
  const box = node("article", undefined, fault ? "control fault" : "control");
  const top = node("div", undefined, "control-head");
  top.append(node("h3", title), node("span", response));
  box.append(top, node("p", note));
  return box;
}

function render(report) {
  const db = report.postgres_audit;
  const http = report.observed;
  q("runtime").textContent = ".NET " + http.framework_runtime + " · PostgreSQL " + report.runtime.postgres_version.split(" ")[0];
  q("status").textContent = report.owned_resources_removed ? "Verified after cleanup" : "Review required";
  q("count").textContent = http.requests + " loopback requests";
  q("metrics").replaceChildren(
    metric("Net receipt amount", money(db.net_cents), db.lines + " invoice lines verified", true),
    metric("Receipts committed", String(db.receipts), "One receipt per accepted key"),
    metric("Outbox events", String(db.outbox), "One event per committed receipt"),
    metric("Exact payload matches", db.matching_payloads + " / " + db.receipts, "Compared using PostgreSQL bytea"),
  );
  q("recovery").replaceChildren(
    control("Reply lost after commit", "No response → " + http.lost_response.retry_status,
      "The database showed one receipt before retry. Replaying the same bytes returned it with zero extra writes.", true),
    control("Concurrent duplicate", http.concurrent.statuses.join(" + "),
      "The second request waited on a PostgreSQL lock. Both replies contained the same receipt, with one committed event."),
    control("Failure before commit", http.rollback.first_status + " → " + http.rollback.retry_status,
      "The failed attempt left no partial receipt, invoice line, or outbox event. The next attempt committed once.", true),
    control("Same key, changed bytes", String(http.key_conflict.status),
      "The parsed rows agreed, but changing the byte representation produced a conflict with zero writes."),
  );

  const labels = { "response-drop-07": "Lost response", "concurrent-post-07": "Concurrent retry", "rollback-retry-07": "Rollback retry" };
  for (const item of db.byte_evidence) {
    const row = node("tr");
    const name = node("th", labels[item.receipt_key]);
    name.scope = "row";
    name.append(node("code", item.sha256.slice(0, 12), "hash"));
    const format = node("td");
    format.append(node("span", item.line_ending, "byte-chip"), node("span", item.utf8_bom ? "UTF-8 BOM" : "UTF-8", "byte-chip"));
    row.append(name, format, node("td", String(item.bytes), "number"));
    q("bytes").append(row);
  }
  q("negatives").replaceChildren(
    node("h3", "Rejected inputs left zero writes"),
    node("p", "Malformed UTF-8, UTF-16 BOM and bare CR returned " + http.negative_controls.malformed_utf8 +
      ". An already recorded invoice returned " + http.negative_controls.duplicate_invoice + "."),
  );
  q("repro").textContent = "Service checks " + (http.elapsed_ms / 1000).toFixed(2) + " s · One local run · No external transactions";
}

if (data?.schema_version === 1) render(data);
else {
  q("status").textContent = "Evidence unavailable";
  q("error").hidden = false;
  q("error").textContent = "Saved retry evidence is unavailable.";
}
