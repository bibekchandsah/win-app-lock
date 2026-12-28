# AppLock backend on Vercel

The PC app must not carry the private API keys. The small backend in `backend/` holds these keys in
Vercel environment variables and does the calls for the app:

| Route | What it does | Secret it uses |
|---|---|---|
| `GET /api/ipinfo` | Short IP details of the calling PC (ipinfo.io) | `IPINFO_TOKEN` |
| `GET /api/iplocate` | Full IP details of the calling PC (iplocate.io, on request) | `IPLOCATE_TOKEN` |
| `/api/github/*` | Small GitHub API calls for the uploader | `GITHUB_TOKEN` |
| `POST /api/github-blob` | One file (or one 3 MB part of a large file) as raw bytes | `GITHUB_TOKEN` |
| `POST /api/github-blob-join` | Joins the parts of a large file into one blob | `GITHUB_TOKEN` |

The PC sends its Firebase ID token with every request. The backend checks the token with
`FIREBASE_API_KEY` and only talks to the one repository named by `GITHUB_REPO`.

The IP routes use the caller's IP address from `x-forwarded-for`, so the answer is the PC's public
address, not the Vercel server address.

## 1. Deploy

1. Create a free Vercel account (<https://vercel.com>) and use the Hobby plan (personal use only).
2. Install the Vercel command line tool, or add the project from the Vercel dashboard and set the
   Root Directory to `backend`.

   ```bash
   npm install -g vercel
   cd backend
   vercel
   vercel --prod
   ```

3. Copy the project URL, for example `https://applock-backend.vercel.app`.

## 2. Set the environment variables

Vercel dashboard → the project → **Settings → Environment Variables**. Use the names from
`backend/.env.example`:

| Name | Value |
|---|---|
| `FIREBASE_API_KEY` | The public Firebase web API key (same as `apiKey` in `sync.config.json`) |
| `FIREBASE_API_KEYS` | Optional. Extra public Firebase web API keys, comma separated. Tokens from these Firebase projects are also allowed |
| `ALLOWED_UIDS` | Optional. Comma separated Firebase user ids that may use the backend. Empty allows any signed-in account of the Firebase project |
| `GITHUB_TOKEN` | GitHub token with write access to the uploads repository |
| `GITHUB_REPO` | Repository name, for example `applockSync` |
| `GITHUB_OWNER` | Optional. Repository owner. Empty reads it from the token |
| `IPINFO_TOKEN` | ipinfo.io token |
| `IPLOCATE_TOKEN` | iplocate.io key |

Add each name to Production (and Preview if you want). Then open **Deployments**, press the `...`
menu on the newest deployment and choose **Redeploy**. A new environment variable takes effect only
in a new deployment.

## Use the same backend for other projects

One deployment can serve more projects. A caller picks a project with the `X-Backend-Project`
header. Without the header the backend uses the default project (`applock`), which reads the flat
variables above. To add another project, put every project in the `BACKEND_PROJECTS` JSON variable
and redeploy. See [../backend/README.md](../backend/README.md) for the format, steps and the full
API guide.

### Rotate a key or token

1. Vercel → Settings → Environment Variables → edit the value.
2. Deployments → newest deployment → `...` → **Redeploy**.

The app keeps working without a new installer and without a config change on the PC.

## 3. Connect the PC app

Put the backend URL in `sync.config.json` next to `AppLock.exe` or in
`%APPDATA%\AppLock\sync.config.json`:

```json
{
  "projectId": "meroapplock",
  "apiKey": "...",
  "databaseUrl": "...",
  "googleClientId": "...",
  "googleClientSecret": "...",
  "backendUrl": "https://applock-backend.vercel.app",
  "githubRepoName": "applockSync",
  "githubRepoVisibility": "private",
  "githubRepoUpload": "uploads"
}
```

Remove `githubToken`, `ipinfoAPI` and `iplocateAPI` from the file that ships with the app.
`backendUrl` is not a secret. With it set, the PC uses the backend for the IP details and for the
GitHub uploads, and needs no local keys. The PC must be signed in to Sync, because the backend
checks the Firebase ID token.

`projectId`, `apiKey`, `databaseUrl`, `googleClientId` and `googleClientSecret` stay in the file:
they are the public Firebase client config and the desktop OAuth client values. They do not give
write access to a repository or to a paid API.

The environment variable `APPLOCK_SYNC_BACKEND_URL` overrides `backendUrl` for development.

## Limits and notes

- The Vercel Hobby plan limits a function request body to 4.5 MB. The uploader sends raw bytes and
  splits a file larger than 3 MB into parts. `github-blob-join` joins them into the final GitHub
  blob. The temporary part blobs stay in the repository as unreferenced objects.
- The Hobby plan allows 1,000,000 function calls and 4 CPU-hours per month, and only personal,
  non-commercial use.
- When `ALLOWED_UIDS` is empty, any account that can sign in to the Firebase project can use the
  backend. Set `ALLOWED_UIDS` to the owner UID to stop that.
- To allow more than one Firebase project, add every web API key to `firebaseApiKeys` in the
  `BACKEND_PROJECTS` entry, or to `FIREBASE_API_KEYS` for the default project. A token from a
  Firebase project that is not in the list is refused with `401`.
- The old direct mode still works: if `backendUrl` is empty, the PC reads `githubToken`, `ipinfoAPI`
  and `iplocateAPI` from `sync.config.json` as before.
