import {
  GoogleAuthProvider,
  createUserWithEmailAndPassword,
  deleteUser,
  onAuthStateChanged,
  reload,
  sendEmailVerification,
  sendPasswordResetEmail,
  signInWithEmailAndPassword,
  signInWithPopup,
  signOut,
  type Auth,
  type User,
} from 'firebase/auth';

/** Only the fields the dashboard needs; tokens stay inside the SDK. */
export interface SessionUser {
  uid: string;
  email: string;
  emailVerified: boolean;
}

export function toSessionUser(user: User | null): SessionUser | null {
  if (!user) return null;
  return { uid: user.uid, email: user.email ?? '', emailVerified: user.emailVerified };
}

/** Calls back on sign-in, sign-out and email-verification refreshes. */
export function watchAuth(auth: Auth, onChange: (user: SessionUser | null) => void): () => void {
  return onAuthStateChanged(auth, (user) => onChange(toSessionUser(user)));
}

export async function signInEmail(auth: Auth, email: string, password: string): Promise<SessionUser> {
  const credential = await signInWithEmailAndPassword(auth, email.trim(), password);
  return toSessionUser(credential.user)!;
}

/** Creates the account and sends the verification email the rules require before any write. */
export async function signUpEmail(auth: Auth, email: string, password: string): Promise<SessionUser> {
  const credential = await createUserWithEmailAndPassword(auth, email.trim(), password);
  await sendEmailVerification(credential.user);
  return toSessionUser(credential.user)!;
}

export async function signInGoogle(auth: Auth): Promise<SessionUser> {
  const credential = await signInWithPopup(auth, new GoogleAuthProvider());
  return toSessionUser(credential.user)!;
}

export async function signOutNow(auth: Auth): Promise<void> {
  await signOut(auth);
}

/** Re-reads the account so a freshly clicked verification link is noticed. */
export async function refreshUser(auth: Auth): Promise<SessionUser | null> {
  const user = auth.currentUser;
  if (!user) return null;
  await reload(user);
  return toSessionUser(user);
}

export async function resendVerification(auth: Auth): Promise<void> {
  const user = auth.currentUser;
  if (!user) throw new Error('Sign in again to resend the verification email.');
  await sendEmailVerification(user);
}

/**
 * Deletes the Firebase account itself. Firebase refuses without a recent sign-in; the page asks the
 * user to sign in again in that case (`auth/requires-recent-login`).
 */
export async function deleteAccountNow(auth: Auth): Promise<void> {
  const user = auth.currentUser;
  if (!user) throw new Error('Sign in again before deleting the account.');
  await deleteUser(user);
}

export async function sendReset(auth: Auth, email: string): Promise<void> {
  await sendPasswordResetEmail(auth, email.trim());
}

/** Turns Firebase error codes into one short sentence a person can act on. */
export function describeAuthError(error: unknown): string {
  const code = typeof error === 'object' && error !== null && 'code' in error
    ? String((error as { code?: unknown }).code)
    : '';

  switch (code) {
    case 'auth/invalid-credential':
    case 'auth/wrong-password':
    case 'auth/user-not-found':
      return 'That email and password do not match an account.';
    case 'auth/invalid-email':
      return 'That does not look like an email address.';
    case 'auth/email-already-in-use':
      return 'An account already uses that email. Sign in instead, or reset the password.';
    case 'auth/weak-password':
      return 'Use a longer password: at least 8 characters.';
    case 'auth/too-many-requests':
      return 'Too many attempts. Wait a minute and try again.';
    case 'auth/popup-closed-by-user':
    case 'auth/cancelled-popup-request':
      return 'The Google sign-in window was closed before it finished.';
    case 'auth/operation-not-allowed':
      return 'This sign-in method is turned off for the Firebase project.';
    case 'auth/network-request-failed':
      return 'Firebase could not be reached. Check your connection and try again.';
    case 'auth/requires-recent-login':
      return 'Sign in again before changing account details.';
    default:
      return error instanceof Error && error.message
        ? error.message
        : 'Something went wrong. Try again.';
  }
}
