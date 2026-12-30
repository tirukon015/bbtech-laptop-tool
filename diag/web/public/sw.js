// Keeps BBTECH DIAG usable without a connection. Pages: the network first, the last saved copy when it fails.
// Built files never change under their name, so the saved copy is used at once. Nothing under /api/ is ever stored.
const CACHE = "bbtech-diag-1";
const PAGES = ["/", "/inspection", "/agent", "/report"];
const ASSETS = ["/urbanist.woff2", "/bbtech-logo.webp", "/manifest.webmanifest"];

async function savePage(cache, path) {
  const res = await fetch(path, { cache: "no-store", credentials: "same-origin" });
  if (!res.ok) throw new Error(path);
  const html = await res.clone().text();
  await cache.put(path, res);
  const files = [...new Set([...html.matchAll(/\/_next\/static\/[^"'\\\s)]+/g)].map((m) => m[0]))];
  await Promise.all(files.map(async (f) => { if (!(await cache.match(f))) await cache.add(f); }));
}
self.addEventListener("install", (e) => e.waitUntil((async () => {
  const cache = await caches.open(CACHE);
  await cache.addAll(ASSETS);
  for (const p of PAGES) await savePage(cache, p);
  await self.skipWaiting();
})()));
self.addEventListener("activate", (e) => e.waitUntil((async () => {
  for (const k of await caches.keys()) if (k !== CACHE) await caches.delete(k);
  await self.clients.claim();
})()));
self.addEventListener("fetch", (e) => {
  const url = new URL(e.request.url);
  if (e.request.method !== "GET" || url.origin !== location.origin || url.pathname.startsWith("/api/")) return;
  if (e.request.mode === "navigate" && PAGES.includes(url.pathname)) {
    e.respondWith((async () => {
      const cache = await caches.open(CACHE);
      try {
        const res = await fetch(e.request, { signal: AbortSignal.timeout(6000) });
        if (res.ok) e.waitUntil(savePage(cache, url.pathname).catch(() => {}));
        return res;
      } catch { return (await cache.match(url.pathname)) ?? Response.error(); }
    })());
    return;
  }
  if (url.pathname.startsWith("/_next/static/") || ASSETS.includes(url.pathname))
    e.respondWith((async () => {
      const cache = await caches.open(CACHE), hit = await cache.match(e.request);
      if (hit) return hit;
      const res = await fetch(e.request);
      if (res.ok) await cache.put(e.request, res.clone());
      return res;
    })());
});
