// HexCasa PWA Service Worker (Blazor Interactive Server safe)
// Never intercepts /_blazor WebSockets or /api/ file streams; provides a clean offline fallback.
const CACHE_NAME = 'hexcasa-pwa-v2';

self.addEventListener('install', (event) => {
  self.skipWaiting();
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches.keys()
      .then((keys) => Promise.all(keys.filter((k) => k !== CACHE_NAME).map((k) => caches.delete(k))))
      .then(() => self.clients.claim())
  );
});

self.addEventListener('fetch', (event) => {
  const req = event.request;
  if (req.method !== 'GET') return;

  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;
  if (url.pathname.startsWith('/_blazor') || url.pathname.startsWith('/api/') || url.pathname.startsWith('/health')) {
    return;
  }

  // Network-first for navigation so Blazor Server always loads fresh HTML
  if (req.mode === 'navigate') {
    event.respondWith(
      fetch(req).catch(() =>
        new Response(
          '<!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>HexCasa Offline</title><style>body{margin:0;min-height:100vh;display:flex;align-items:center;justify-content:center;background:#0d0c14;color:#f8fafc;font-family:-apple-system,BlinkMacSystemFont,sans-serif;text-align:center;padding:24px}button{margin-top:16px;padding:10px 20px;border-radius:10px;border:0;background:#7c3aed;color:#fff;font-weight:600;font-size:15px}</style></head><body><div><h2>HexCasa Server Unreachable</h2><p style="color:#94a3b8">Check your Wi-Fi or Remote Access connection and try again.</p><button onclick="location.reload()">Retry</button></div></body></html>',
          { headers: { 'Content-Type': 'text/html; charset=utf-8' } }
        )
      )
    );
  }
});
