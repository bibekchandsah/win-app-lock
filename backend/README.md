# Backend on Vercel (one deployment, many projects)

This folder is a small backend that keeps API keys and tokens out of client apps. It runs on
Vercel as Node.js functions and has no npm dependencies. One deployment serves any number of
projects, so a new project only needs a new entry in the project list, not a new backend.

The live deployment for AppLock is `https://applock-backend.vercel.app`.
The AppLock-specific steps are in [../docs/vercel-backend.md](../docs/vercel-backend.md).

## How one backend serves many projects

Every API call names its project with the `X-Backend-Project` header:

| Header | Required | Meaning |
|---|---|---|
| `Authorization: Bearer <Firebase ID token>` | Yes | The signed-in user of the project's Firebase app |
| `X-Backend-Project: <name>` | No | Project name. Default: `DEFAULT_PROJECT` or `applock` |

Project names use lowercase letters, digits, `_` and `-` (1 to 64 characters). The header is
case-insensitive, so `shop` and `Shop` are the same project.

The backend reads the keys of the chosen project from Vercel environment variables:

- The default project (`applock`) can use the flat variables (`FIREBASE_API_KEY`,
  `FIREBASE_API_KEYS`, `ALLOWED_UIDS`, `GITHUB_TOKEN`, ...). This is how AppLock is set up today,
  so it needs no change.
- All projects can be defined in the `BACKEND_PROJECTS` JSON variable.
- A project in `BACKEND_PROJECTS` wins over the flat variables of the same name.

## Environment variables

Set these in Vercel: project → **Settings → Environment Variables**. Mark the secret ones as
**Sensitive**. A variable change works only after **Redeploy** (Deployments → newest → `...` →
Redeploy).

### Default project (flat variables)

| Name | Meaning |
|---|---|
| `FIREBASE_API_KEY` | Public Firebase web API key of the project. Checks the ID token of each call |
| `FIREBASE_API_KEYS` | Optional. Extra public Firebase web API keys, comma separated. Tokens from these Firebase projects are also allowed |
| `ALLOWED_UIDS` | Optional. Comma separated Firebase user ids that may use the backend. Empty allows any signed-in account of the Firebase project. Set it |
| `GITHUB_TOKEN` | GitHub token with write access to the uploads repository |
| `GITHUB_REPO` | Repository name, for example `applockSync` |
| `GITHUB_OWNER` | Optional. Repository owner. Empty reads the login of the token |
| `IPINFO_TOKEN` | ipinfo.io token (short IP details) |
| `IPLOCATE_TOKEN` | iplocate.io key (full IP details, 1000 requests a day) |

### Project list (`BACKEND_PROJECTS`)

Optional JSON with a `projects` object. Each key is a project name and each value holds the keys
of that project:

```json
{
  "projects": {
    "applock": {
      "firebaseApiKey": "AIzaSy...",
      "allowedUids": ["GuoVdM3TmwTcKzTWnu4b8QAB33H3"],
      "githubToken": "github_pat_...",
      "githubOwner": "bebedudu",
      "githubRepo": "applockSync",
      "ipinfoToken": "ipinfo-token",
      "iplocateToken": "iplocate-key"
    },
    "shop": {
      "firebaseApiKeys": ["AIzaSy...", "AIzaSy..."],
      "allowedUids": "uid-one,uid-two",
      "githubToken": "github_pat_...",
      "githubRepo": "shop-backups"
    }
  }
}
```

| Field | Required | Meaning |
|---|---|---|
| `firebaseApiKey` or `firebaseApiKeys` | Yes | Public Firebase web API key of that project, or an array (or comma separated string) of keys when the project allows more than one Firebase project. An ID token is accepted only when one of these keys checks it |
| `allowedUids` | No, but set it | Firebase user ids that may use this project. Array or comma separated string. Empty allows any signed-in account of that Firebase project |
| `githubToken` | For GitHub routes | GitHub token that can write to the project's repository |
| `githubRepo` | For GitHub routes | Repository name. Only this repository can be used |
| `githubOwner` | No | Repository owner. Empty reads the login of the token |
| `ipinfoToken` | For `/api/ipinfo` | ipinfo.io token |
| `iplocateToken` | For `/api/iplocate` | iplocate.io key |

`DEFAULT_PROJECT` (optional) sets the project for calls without the `X-Backend-Project` header.
Default is `applock`.

### Allow tokens from more than one Firebase project

One backend project can allow users of several Firebase projects. Put the web API key of each
Firebase project in `firebaseApiKeys` (or in `FIREBASE_API_KEYS` for the default project).
A caller may send an ID token from any of those Firebase projects. A token from any other
Firebase project is refused with `401`. `allowedUids` still applies to every user, whatever the
source Firebase project is. To keep the accounts separate, use different project entries in
`BACKEND_PROJECTS` instead of one shared key list.

Vercel allows 64 KB of environment variables in total for a Node.js deployment, and no single
variable can be larger than 64 KB. One project entry is about 0.3 to 0.6 KB, so many projects fit.
Sensitive values are hidden after Save, so keep a private copy of the JSON in a password manager.

## Add a new project

1. Make or pick a Firebase project for the new app. Enable a sign-in method such as Email/Password.
   Copy the web API key (`apiKey`) from the Firebase project settings.
   You can also share one Firebase project between two apps. Then give each project its own
   `allowedUids` so a user of one app cannot use the other app.
2. If the app uploads to GitHub, create or pick a repository and a GitHub token with write access
   to it. A fine-grained token with **Contents: Read and write** on that one repository is enough.
3. Get the ipinfo.io and iplocate.io tokens if the app needs IP details.
4. Open Vercel → project `applock-backend` → **Settings → Environment Variables**.
   - Press **Add Environment Variable** (first time) or the `...` menu → **Edit** on
     `BACKEND_PROJECTS`.
   - Enter the full JSON with all projects. The new value replaces the whole project list, so keep
     the old entries.
   - Tick **Sensitive** and press **Save**.
5. Open **Deployments** → newest deployment → `...` → **Redeploy**.
6. Call the routes with `X-Backend-Project: shop` (or your project name).

The same steps with the Vercel command line tool (the JSON must be all on one line):

```bash
cd backend
printf '%s' '{"projects":{"shop":{"firebaseApiKeys":["AIza...","AIza..."],"allowedUids":["uid1"],"githubToken":"ghp_...","githubRepo":"shop-backups"}}}' \
  | vercel env add BACKEND_PROJECTS production --sensitive --force
vercel deploy --prod --yes
```

## Use it from a client app

A client app must not store the secret keys. It needs only:

- the backend URL: `https://applock-backend.vercel.app`
- its project name, if it is not the default `applock`
- a signed-in Firebase user of the project's Firebase app, to get an ID token

Send the token and the project name on every call:

```http
GET /api/ipinfo HTTP/1.1
Host: applock-backend.vercel.app
Authorization: Bearer <Firebase ID token>
X-Backend-Project: shop
```

To get an ID token by hand for a test, use the Firebase REST API:

```bash
curl -s -X POST \
  "https://identitytoolkit.googleapis.com/v1/accounts:signInWithPassword?key=<firebaseApiKey>" \
  -H "Content-Type: application/json" \
  -d '{"email":"you@example.com","password":"your-password","returnSecureToken":true}'
```

Use the `idToken` value from the answer. It lasts about one hour.

## API routes

All routes need `Authorization: Bearer <Firebase ID token>` and answer JSON. Routes for a
missing key answer `500` with a clear message.

| Route | Method | What it does | Project key it needs |
|---|---|---|---|
| `/api/ipinfo` | GET | Short IP details of the caller's public IP from ipinfo.io | `ipinfoToken` |
| `/api/iplocate` | GET | Full IP details of the caller's public IP from iplocate.io | `iplocateToken` |
| `/api/github/<path>` | any | Forwards a GitHub API call to `https://api.github.com/<path>` | `githubToken`, `githubRepo` |
| `/api/github-blob` | POST | Creates a GitHub blob from raw request bytes (one file or one part) | `githubToken`, `githubRepo` |
| `/api/github-blob-join` | POST | Joins 1 to 20 part blobs into one final blob | `githubToken`, `githubRepo` |

The IP routes use the caller's IP address (from `x-forwarded-for` / `x-real-ip`), so the answer is
the client's public address, not the Vercel server address.

### Examples

Short IP details:

```bash
curl -H "Authorization: Bearer $ID_TOKEN" \
  https://applock-backend.vercel.app/api/ipinfo
```

Full IP details for the `shop` project:

```bash
curl -H "Authorization: Bearer $ID_TOKEN" -H "X-Backend-Project: shop" \
  https://applock-backend.vercel.app/api/iplocate
```

Read the main branch of the project's repository (the GitHub path goes after `/api/github/`):

```bash
curl -H "Authorization: Bearer $ID_TOKEN" \
  https://applock-backend.vercel.app/api/github/repos/bebedudu/applockSync/git/ref/heads/main
```

Only the project's own repository is allowed. Requests for `GET user` and
`POST user/repos` (create the configured repository) are also allowed. Requests and answers are
passed through as JSON, and the query string is kept.

Create a blob from a file (raw bytes in the body):

```bash
curl -X POST -H "Authorization: Bearer $ID_TOKEN" -H "Content-Type: application/octet-stream" \
  --data-binary @small.bin \
  https://applock-backend.vercel.app/api/github-blob
```

The answer is the GitHub JSON with the new blob `sha`. One request can hold at most 4 MB. The
Vercel request body limit is 4.5 MB, so send larger files as parts of at most 3 MB.

Join part blobs into one final blob:

```bash
curl -X POST -H "Authorization: Bearer $ID_TOKEN" -H "Content-Type: application/json" \
  -d '{"parts":["<sha1>","<sha2>"]}' \
  https://applock-backend.vercel.app/api/github-blob-join
```

Send 1 to 20 part SHAs and at most 50 MB in total. The part blobs stay in the repository as
unreferenced objects.

### Health check

Open `https://applock-backend.vercel.app/api/ipinfo` in a browser. The root URL `/` has no page
(404 is normal). Without a token the route answers `401 {"message":"Sign in first."}`. That means
the backend is up and asks for a sign-in token.

### Errors

Answers are JSON: `{"message": "..."}`.

| Status | Meaning |
|---|---|
| 400 | Bad header, bad body, or no client IP address |
| 401 | No token, or token invalid or expired, or unknown project without a token |
| 403 | The signed-in user is not in `allowedUids`, or the GitHub path is outside the project's repository |
| 404 | Unknown project, or empty GitHub path |
| 405 | Wrong HTTP method |
| 413 | A file part is larger than 4 MB, or joined parts are larger than 50 MB |
| 500 | A project key is missing, or `BACKEND_PROJECTS` is not valid JSON |
| 502 | GitHub refused the token, or a part blob could not be read |

## Safety

- Every route needs a Firebase ID token. The backend checks it with the project's
  `firebaseApiKey` or `firebaseApiKeys` at Google Identity Toolkit (`accounts:lookup`) and caches
  the answer for 5 minutes. A token from a Firebase project that is not in the key list is refused
  with `401`.
- `allowedUids` blocks other accounts of the same Firebase project. Always set it. With one shared
  backend, a user of project A must not be allowed in project B: use different `allowedUids`, and
  best use a different Firebase project for each app.
- The GitHub proxy is locked to one repository per project.
- The secret keys stay in Vercel. A `firebaseApiKey` is public by design: it only lets a person
  call Firebase sign-in. It does not open the backend or GitHub without an allowed user.
- Mark `BACKEND_PROJECTS` and all secret variables as Sensitive. Never commit `backend/.env`.
- After any variable change, Redeploy.
- Limits on the Vercel Hobby plan (personal use): request body 4.5 MB, 64 KB of environment
  variables in total, 1,000,000 function calls and 4 CPU-hours per month.
- To rotate a key or token: change the value in Vercel, then Redeploy. The client apps keep working
  without a new build or a config change. If a GitHub token leaks, revoke it on GitHub first.

## Add a new route

To add another API route for all projects:

1. Create `api/<name>.js`:

   ```js
   import { getProject, requireUser, sendJson } from '../lib/backend.js';

   export default async function handler(req, res) {
     if (req.method !== 'GET') return sendJson(res, 405, { message: 'Use GET.' });

     const project = getProject(req, res);
     if (!project) return;

     const user = await requireUser(req, res, project);
     if (!user) return;

     // Use a per-project key from the BACKEND_PROJECTS entry here.
     const key = project.myServiceToken;
     if (!key) return sendJson(res, 500, { message: 'The project has no myServiceToken set.' });

     return sendJson(res, 200, { ok: true, uid: user.uid });
   }
   ```

2. Add the new field to `normalizeProject` in `lib/backend.js` (JSON name, for example
   `myServiceToken`) and to the docs above.
3. Deploy and test locally with a stubbed `fetch`, like the other routes.

`getProject` checks the token presence, the project name and the project entry. `requireUser`
checks the Firebase ID token and `allowedUids`. `sendJson` sends a JSON answer with `no-store`.

## Files

- `api/ipinfo.js` — short IP details (ipinfo.io)
- `api/iplocate.js` — full IP details (iplocate.io)
- `api/github/[...path].js` — JSON proxy to the GitHub API for the project's repository
- `api/github-blob.js` — raw bytes to one GitHub blob
- `api/github-blob-join.js` — joins part blobs into one blob
- `lib/backend.js` — project lookup (`getProject`), token check (`requireUser`), helpers
- `lib/github.js` — GitHub owner lookup and blob helper
- `vercel.json` — rewrite for nested `/api/github/...` paths
- `package.json` — Node.js 24, ESM
- `.env.example` — list of environment variable names
- `../docs/vercel-backend.md` — AppLock setup steps
