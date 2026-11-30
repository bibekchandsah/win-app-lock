import './app.css';
import { mount } from 'svelte';
import App from './App.svelte';

const target = document.getElementById('app');
if (target === null) {
  throw new Error('AppLock Sync: #app mount point is missing from index.html');
}

mount(App, { target });

// The service worker only ships in a production build: a dev server must never serve a cached
// shell that hides the code being edited.
if (import.meta.env.PROD && 'serviceWorker' in navigator) {
  window.addEventListener('load', () => {
    void navigator.serviceWorker.register('/sw.js').catch(() => {
      // No offline support then; the dashboard still works online.
    });
  });
}
