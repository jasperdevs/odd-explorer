// A small headless Edge or Chrome for make-pictures.mjs, driven through its own protocol, and a server for dist.
import { spawn } from "node:child_process";
import { mkdtemp, readFile, rm, stat } from "node:fs/promises";
import { existsSync } from "node:fs";
import { createServer } from "node:http";
import os from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { base } from "../site.config.mjs";

const dist = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../dist");
const types = { ".html": "text/html; charset=utf-8", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml", ".webp": "image/webp", ".png": "image/png", ".ico": "image/x-icon", ".woff2": "font/woff2", ".txt": "text/plain; charset=utf-8", ".xml": "application/xml", ".webmanifest": "application/manifest+json" };

/** Shows dist like GitHub Pages does: under the base, with 404.html for what is not there. "extra" are pages that only exist here. */
export async function serve(extra = {}) {
  const server = createServer(async (request, response) => {
    const { pathname } = new URL(request.url, "http://localhost");
    if (extra[pathname]) return response.writeHead(200, { "Content-Type": types[".html"] }).end(extra[pathname]);
    let file = pathname.startsWith(base) ? path.join(dist, decodeURIComponent(pathname.slice(base.length))) : "";
    if (file && (await stat(file).catch(() => undefined))?.isDirectory()) file = path.join(file, "index.html");
    const body = file.startsWith(dist) ? await readFile(file).catch(() => undefined) : undefined;
    if (body) response.writeHead(200, { "Content-Type": types[path.extname(file)] ?? "application/octet-stream" }).end(body);
    else response.writeHead(404, { "Content-Type": types[".html"] }).end(await readFile(path.join(dist, "404.html")));
  });
  await new Promise((done) => server.listen(0, "127.0.0.1", done));
  return { address: `http://127.0.0.1:${server.address().port}`, close: () => { server.close(); server.closeAllConnections(); } };
}

const programs = [process.env.BROWSER_PATH, "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", "C:/Program Files/Google/Chrome/Application/chrome.exe", "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome", "/usr/bin/google-chrome", "/usr/bin/chromium"];

export async function openBrowser() {
  const program = programs.find((file) => file && existsSync(file));
  if (!program) throw new Error("No Edge or Chrome found. Set BROWSER_PATH.");
  const profile = await mkdtemp(path.join(os.tmpdir(), "oddexplorer-site-"));
  const child = spawn(program, ["--headless=new", "--remote-debugging-port=0", `--user-data-dir=${profile}`, "--no-first-run", "--no-default-browser-check", "--mute-audio", "--disable-extensions", "--hide-scrollbars", "about:blank"], { stdio: ["ignore", "ignore", "pipe"], windowsHide: true });
  const address = await new Promise((done, fail) => {
    let said = "";
    child.stderr.on("data", (part) => { said += part; const found = /ws:\/\/\S+/.exec(said); if (found) done(found[0]); });
    child.on("exit", () => fail(new Error(`The browser did not start: ${said}`)));
  });
  const socket = new WebSocket(address);
  await new Promise((done, fail) => { socket.onopen = done; socket.onerror = fail; });
  let last = 0;
  const waiting = new Map(), listeners = new Set();
  socket.onmessage = ({ data }) => {
    const message = JSON.parse(data);
    if (message.id) {
      const { done, fail } = waiting.get(message.id);
      waiting.delete(message.id);
      if (message.error) fail(new Error(message.error.message)); else done(message.result);
    } else for (const listener of listeners) listener(message);
  };
  const send = (method, params = {}, sessionId) => new Promise((done, fail) => { waiting.set(++last, { done, fail }); socket.send(JSON.stringify({ id: last, method, params, sessionId })); });

  /** A tab of a size. "messages" collects what goes wrong in it. */
  async function open({ width = 1440, height = 900, scale = 1, dark = false, still = false, phone = false } = {}) {
    const { targetId } = await send("Target.createTarget", { url: "about:blank" });
    const { sessionId } = await send("Target.attachToTarget", { targetId, flatten: true });
    const tab = (method, params) => send(method, params, sessionId), messages = [];
    listeners.add(({ sessionId: from, method, params }) => {
      if (from !== sessionId) return;
      if (method === "Runtime.exceptionThrown") messages.push(params.exceptionDetails.exception?.description ?? params.exceptionDetails.text);
      if (method === "Runtime.consoleAPICalled" && /error|warning/.test(params.type)) messages.push(params.args.map((arg) => arg.value ?? arg.description).join(" "));
      if (method === "Log.entryAdded" && params.entry.level !== "info" && params.entry.level !== "verbose") messages.push(`${params.entry.text} ${params.entry.url ?? ""}`);
    });
    for (const part of ["Page", "Runtime", "Log"]) await tab(`${part}.enable`);
    await tab("Emulation.setDeviceMetricsOverride", { width, height, deviceScaleFactor: scale, mobile: phone });
    if (phone) await tab("Emulation.setTouchEmulationEnabled", { enabled: true });
    await tab("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: dark ? "dark" : "light" }, { name: "prefers-reduced-motion", value: still ? "reduce" : "no-preference" }] });
    const run = async (code) => {
      const { result, exceptionDetails } = await tab("Runtime.evaluate", { expression: code, awaitPromise: true, returnByValue: true });
      if (exceptionDetails) throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text);
      return result.value;
    };
    const wait = (ms) => new Promise((done) => setTimeout(done, ms));
    const go = async (url, ms = 700) => {
      await tab("Page.navigate", { url });
      do await wait(100); while (await run("document.readyState") !== "complete");
      await run("document.fonts.ready.then(() => 0)");
      await wait(ms);
    };
    const picture = async (options = {}) => Buffer.from((await tab("Page.captureScreenshot", { format: "png", ...options })).data, "base64");
    return { tab, run, go, wait, picture, messages, close: () => send("Target.closeTarget", { targetId }) };
  }
  async function close() {
    // It can be gone before it answers, so only its end counts.
    const ended = new Promise((done) => { if (child.exitCode !== null) done(); else child.once("exit", done); });
    send("Browser.close").catch(() => {});
    const late = setTimeout(() => child.kill(), 4000);
    await ended;
    clearTimeout(late);
    socket.close();
    await rm(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 }).catch(() => {});
  }
  return { open, close };
}
