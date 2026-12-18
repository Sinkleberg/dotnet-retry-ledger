"use strict";

const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { pathToFileURL } = require("node:url");

const modules = process.env.LEDGER_NODE_MODULES ?? path.join(
  process.env.USERPROFILE, ".cache", "codex-runtimes", "codex-primary-runtime", "dependencies", "node", "node_modules",
);
const executablePath = process.env.LEDGER_CHROMIUM ?? path.join(
  process.env.LOCALAPPDATA, "ms-playwright", "chromium_headless_shell-1259", "chrome-headless-shell-win64", "chrome-headless-shell.exe",
);
const { chromium } = require(path.join(modules, "playwright"));
const output = process.argv[2] ? path.resolve(process.argv[2]) : path.join(__dirname, "evidence");
const url = pathToFileURL(path.join(__dirname, "report.html")).href;
const checks = [];
const errors = [];
const external = [];

function check(name, actual, expected) {
  assert.deepEqual(actual, expected, name);
  checks.push(name);
}

async function open(browser, width, height) {
  const context = await browser.newContext({ viewport: { width, height }, deviceScaleFactor: 2, offline: true });
  const page = await context.newPage();
  page.on("pageerror", (error) => errors.push(error.message));
  page.on("request", (request) => {
    const address = new URL(request.url());
    if (address.protocol !== "file:") external.push(address.protocol);
  });
  await page.goto(url, { waitUntil: "load" });
  return { context, page };
}

async function run() {
  fs.mkdirSync(output, { recursive: true });
  const browser = await chromium.launch({
    executablePath, headless: true,
    args: ["--disable-gpu", "--disable-background-networking", "--disable-component-update", "--no-pings"],
  });
  try {
    const desktop = await open(browser, 1440, 900);
    const page = desktop.page;
    check("verified fixture receipt", await page.locator("#status").textContent(), "Verified after cleanup");
    check("database-derived KPIs", await page.locator(".metric-value").allTextContents(), ["$641.22", "3", "3", "3 / 3"]);
    check("recorded integration request count", await page.locator("#count").textContent(), "11 loopback requests");
    check("real HTTP outcomes rendered", await page.locator(".control-head span").allTextContents(),
      ["No response → 200", "201 + 200", "503 → 201", "409"]);
    check("actual acknowledged database lock", (await page.locator(".control").nth(1).textContent()).includes("PostgreSQL lock"), true);
    check("all original byte representations listed", await page.locator(".byte-chip").allTextContents(),
      ["LF", "UTF-8", "CRLF", "UTF-8 BOM", "CRLF", "UTF-8"]);
    check("desktop fits viewport", await page.evaluate(() => document.documentElement.scrollWidth), 1440);
    await page.screenshot({ path: path.join(output, "retry-evidence.png"), scale: "device", animations: "disabled" });
    await desktop.context.close();

    const mobile = await open(browser, 390, 844);
    check("mobile fits viewport", await mobile.page.evaluate(() => document.documentElement.scrollWidth), 390);
    check("mobile table retains all accepted receipts", await mobile.page.locator("#bytes tr").count(), 3);
    await mobile.context.close();
    check("no external browser requests", external, []);
    check("no JavaScript errors", errors, []);
    const png = fs.readFileSync(path.join(output, "retry-evidence.png"));
    const dimensions = [png.readUInt32BE(16), png.readUInt32BE(20)];
    check("high-resolution evidence", dimensions, [2880, 1800]);
    fs.writeFileSync(path.join(output, "browser-checks.json"), JSON.stringify({
      browser: "Chromium " + browser.version(), mode: "file:// offline --disable-gpu", dimensions, checks,
    }, null, 2) + "\n");
    console.log(checks.length + " browser evidence checks passed");
  } finally {
    await browser.close();
  }
}

run().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
