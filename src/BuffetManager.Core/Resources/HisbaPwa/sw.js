const CACHE_NAME = 'hisba-pwa-v4.1.0';
const SHELL_URLS = [
  '/hisba-sync/manifest.json',
  '/hisba-sync/icon.svg',
  '/hisba-sync/html5-qrcode.min.js'
];

self.addEventListener('install', event => {
  event.waitUntil(
    caches.open(CACHE_NAME).then(cache => cache.addAll(SHELL_URLS)).catch(() => {})
  );
  self.skipWaiting();
});

self.addEventListener('activate', event => {
  event.waitUntil(
    caches.keys().then(keys =>
      Promise.all(keys.filter(k => k !== CACHE_NAME).map(k => caches.delete(k)))
    )
  );
  self.clients.claim();
});

self.addEventListener('fetch', event => {
  const req = event.request;
  if (req.method !== 'GET') return;

  const url = new URL(req.url);
  // Never cache dynamic HTML (which embeds session token) or API/WebSocket routes
  if (url.pathname === '/' ||
      url.pathname === '/hisba-sync' ||
      url.pathname === '/hisba-sync/' ||
      url.pathname.startsWith('/api/') ||
      url.pathname.startsWith('/ws')) {
    event.respondWith(fetch(req));
    return;
  }

  // Only cache static shell assets (manifest.json, icon.svg)
  if (SHELL_URLS.includes(url.pathname)) {
    event.respondWith(
      fetch(req)
        .then(res => {
          if (res && res.ok) {
            const clone = res.clone();
            caches.open(CACHE_NAME).then(c => c.put(req, clone)).catch(() => {});
          }
          return res;
        })
        .catch(() => caches.match(req))
    );
  }
});
