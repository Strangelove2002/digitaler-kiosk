'use strict';
// Service Worker: macht den Kiosk installierbar und zeigt ohne Verbindung eine freundliche Seite.
// Bewusst „Netz zuerst“: Daten (/api) werden nie zwischengespeichert, Seiten und Dateien nur als Notlösung.
const CACHE = 'kiosk-v1';
const OFFLINE = ['/offline.html', '/app.css', '/icon-192.png'];

self.addEventListener('install', (e) => {
  e.waitUntil(caches.open(CACHE).then((c) => c.addAll(OFFLINE)).then(() => self.skipWaiting()));
});

self.addEventListener('activate', (e) => {
  e.waitUntil(caches.keys()
    .then((keys) => Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k))))
    .then(() => self.clients.claim()));
});

self.addEventListener('fetch', (e) => {
  const req = e.request;
  const url = new URL(req.url);
  if (req.method !== 'GET' || url.origin !== self.location.origin || url.pathname.startsWith('/api/')) return;
  if (req.mode === 'navigate') {
    e.respondWith(fetch(req).catch(() => caches.match('/offline.html')));
    return;
  }
  e.respondWith(fetch(req).then((res) => {
    if (res.ok && /\.(css|js|png|webmanifest)$/.test(url.pathname)) {
      const copy = res.clone();
      caches.open(CACHE).then((c) => c.put(req, copy));
    }
    return res;
  }).catch(() => caches.match(req)));
});
