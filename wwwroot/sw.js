// Service Worker for Tennis Intelligence PWA
const CACHE_NAME = 'tennis-intelligence-v4';
const OFFLINE_URL = '/offline.html';

const SHELL_ASSETS = [
  '/offline.html',
  '/css/site.css',
  '/js/site.js',
  '/lib/bootstrap/dist/css/bootstrap.min.css',
  '/lib/bootstrap/dist/js/bootstrap.bundle.min.js'
];
const SHELL_ASSET_PATHS = new Set(SHELL_ASSETS);

// Navigation requests (HTML pages) that should show loading shell during cold start
const isNavigationRequest = (request) =>
  request.mode === 'navigate' && request.method === 'GET';

self.addEventListener('install', event => {
  event.waitUntil(
    caches.open(CACHE_NAME).then(cache => cache.addAll(SHELL_ASSETS))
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
  if (event.request.method !== 'GET') return;

  // Navigation remains network-only so authenticated pages are never replayed from a cache.
  if (isNavigationRequest(event.request)) {
    event.respondWith(
      fetch(event.request).catch(() =>
        caches.match(OFFLINE_URL).then(offline => offline || Response.error())
      )
    );
    return;
  }

  const requestUrl = new URL(event.request.url);
  if (requestUrl.origin !== self.location.origin ||
      !SHELL_ASSET_PATHS.has(requestUrl.pathname)) {
    return;
  }

  // Only the public application shell is cached. Private pages and APIs always use the network.
  event.respondWith(
    caches.match(event.request).then(cached => {
      if (cached) return cached;
      return fetch(event.request).then(response => {
        if (response.ok) {
          const clone = response.clone();
          caches.open(CACHE_NAME).then(cache => cache.put(event.request, clone));
        }
        return response;
      });
    })
  );
});
