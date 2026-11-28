import { getAuth, type Auth } from 'firebase/auth';
import { getDatabase, type Database } from 'firebase/database';
import { initializeApp, type FirebaseApp } from 'firebase/app';
import { readFirebaseConfig } from './firebase';

export interface FirebaseServices {
  app: FirebaseApp;
  auth: Auth;
  db: Database;
}

let cached: FirebaseServices | null = null;
let unavailable = false;

/**
 * Creates the Firebase services once from the public web config. Returns null when the config is
 * missing or invalid, so the page can explain the problem instead of throwing at startup.
 */
export function getFirebase(): FirebaseServices | null {
  if (cached) return cached;
  if (unavailable) return null;

  const config = readFirebaseConfig();
  if (!config) return null;

  try {
    const app = initializeApp(config);
    cached = { app, auth: getAuth(app), db: getDatabase(app) };
    return cached;
  } catch {
    unavailable = true;
    return null;
  }
}
