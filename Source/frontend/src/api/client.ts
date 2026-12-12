import axios from "axios";

const resolvedBaseUrl = import.meta.env.VITE_API_BASE_URL || "/api/v1";

const ACCESS_TOKEN_KEY = "asidenote.access_token";
const REFRESH_TOKEN_KEY = "asidenote.refresh_token";
/** Web Locks name shared by every tab, so only one refresh call is in flight per browser. */
const REFRESH_LOCK_NAME = "asidenote:token-refresh";

/** Dispatched on `window` whenever this interceptor silently rotates the access token, so consumers holding a copy of it (e.g. AuthContext, SignalR hooks) can resync instead of keeping a stale/expired value. */
export const AUTH_TOKEN_REFRESHED_EVENT = "asidenote:auth-token-refreshed";
/**
 * Dispatched when the session can't be refreshed (server rejected the refresh token, or it's missing).
 * The page stays mounted: requests that hit this are held until the user signs in again (`resumeSession`)
 * or signs out (`abandonSession`), so open editors keep their unsaved changes.
 */
export const AUTH_SESSION_EXPIRED_EVENT = "asidenote:auth-session-expired";
/** Dispatched when the server answers 403 `email_unverified`, so AuthContext can route the user to verification instead of treating it as an expired session. */
export const AUTH_EMAIL_UNVERIFIED_EVENT = "asidenote:auth-email-unverified";

export interface AuthTokenRefreshedDetail {
  token: string;
  refreshToken: string;
}

/** Machine-readable codes the API puts in 403 error bodies: `{ code, message }`. */
export type ApiErrorCode = "forbidden" | "email_unverified";

/**
 * Error bodies under the #11 contract: `{error, message}` (400/401/404/409/500/503, where 400 may carry a
 * specific code such as `InvalidPassword`), `{code, message}` on 403, and ASP.NET `ValidationProblemDetails`
 * (`{title, errors: {field: [messages]}}`) for model validation.
 */
export interface ApiErrorBody {
  error?: string;
  code?: ApiErrorCode | string;
  message?: string;
  title?: string;
  errors?: Record<string, string[] | string>;
}

function getErrorBody(error: unknown): ApiErrorBody | undefined {
  const data = (error as { response?: { data?: unknown } } | null)?.response?.data;
  return data && typeof data === "object" ? (data as ApiErrorBody) : undefined;
}

/** The `error` field (e.g. `InvalidPassword`, `Conflict`), for branching on a specific failure. */
export function getApiErrorKind(error: unknown): string | undefined {
  const kind = getErrorBody(error)?.error;
  return typeof kind === "string" ? kind : undefined;
}

/**
 * A message safe to show the user: the API's `message`, else the first validation error, else `fallback`.
 * Never shows a ProblemDetails `title` ("One or more validation errors occurred.") on its own.
 */
export function getApiErrorMessage(error: unknown, fallback: string): string {
  const body = getErrorBody(error);
  if (!body) return fallback;
  if (typeof body.message === "string" && body.message.trim()) return body.message;
  if (body.errors && typeof body.errors === "object") {
    for (const value of Object.values(body.errors)) {
      const first = Array.isArray(value) ? value[0] : value;
      if (typeof first === "string" && first.trim()) return first;
    }
  }
  return fallback;
}

/** Reads the API's error `code` from an axios error, if the server sent one. */
export function getApiErrorCode(error: unknown): string | undefined {
  const data = (error as { response?: { data?: unknown } } | null)?.response?.data;
  if (data && typeof data === "object" && "code" in data) {
    const code = (data as ApiErrorBody).code;
    return typeof code === "string" ? code : undefined;
  }
  return undefined;
}

/** SignalR surfaces `HubException("email_unverified")` only as message text, so route it through the same unverified flow as a 403. */
export function notifyIfHubEmailUnverified(error: unknown): void {
  const message = error instanceof Error ? error.message : typeof error === "string" ? error : "";
  if (message.includes("email_unverified")) {
    window.dispatchEvent(new CustomEvent(AUTH_EMAIL_UNVERIFIED_EVENT));
  }
}

export const apiClient = axios.create({
  baseURL: resolvedBaseUrl,
  timeout: 10000,
});

apiClient.interceptors.request.use((config) => {
  const token = window.localStorage.getItem(ACCESS_TOKEN_KEY);

  if (token) {
    config.headers.Authorization = `Bearer ${token}`;
  }

  return config;
});

function bearerToken(header: unknown): string | null {
  return typeof header === "string" && header.startsWith("Bearer ") ? header.slice(7) : null;
}

/** Rejects requests that were held for re-authentication when the user signs out instead. */
export class SessionEndedError extends Error {
  constructor() {
    super("Session ended.");
    this.name = "SessionEndedError";
  }
}

let sessionSuspended = false;
let reauthWaiters: { resolve: (token: string) => void; reject: (error: unknown) => void }[] = [];

/**
 * Drops the dead tokens and asks AuthContext to show the sign-in dialog over the current page.
 * No hard redirect: a full page load would throw away debounced saves and unsaved editor content.
 * The user record stays in storage so other tabs can tell this apart from a sign-out.
 */
export function suspendSession() {
  window.localStorage.removeItem(ACCESS_TOKEN_KEY);
  window.localStorage.removeItem(REFRESH_TOKEN_KEY);
  if (sessionSuspended) return;
  sessionSuspended = true;
  window.dispatchEvent(new CustomEvent(AUTH_SESSION_EXPIRED_EVENT));
}

function waitForReauth(): Promise<string> {
  return new Promise((resolve, reject) => reauthWaiters.push({ resolve, reject }));
}

/** The same user signed in again: replay every held request with the new token. */
export function resumeSession(token: string) {
  sessionSuspended = false;
  const waiters = reauthWaiters;
  reauthWaiters = [];
  waiters.forEach((waiter) => waiter.resolve(token));
}

/** The user signed out, or signed in as someone else: fail the held requests instead of replaying them. */
export function abandonSession() {
  sessionSuspended = false;
  const waiters = reauthWaiters;
  reauthWaiters = [];
  waiters.forEach((waiter) => waiter.reject(new SessionEndedError()));
}

const FALLBACK_LOCK_KEY = "asidenote.refresh_lock";
/** Longer than the axios timeout, so a tab that died mid-refresh can't hold the lock forever. */
const FALLBACK_LOCK_TTL_MS = 15000;

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

function readFallbackLock(): { owner: string; expires: number } | null {
  try {
    const raw = window.localStorage.getItem(FALLBACK_LOCK_KEY);
    return raw ? (JSON.parse(raw) as { owner: string; expires: number }) : null;
  } catch {
    return null;
  }
}

/**
 * Cross-tab lock for browsers without the Web Locks API: claim a key in localStorage, wait a beat,
 * and only proceed if the claim survived (another tab writing at the same moment wins or loses cleanly).
 */
async function withStorageLock<T>(run: () => Promise<T>): Promise<T> {
  const owner = `${Date.now()}-${Math.random().toString(36).slice(2)}`;
  for (;;) {
    const current = readFallbackLock();
    if (!current || current.expires < Date.now()) {
      window.localStorage.setItem(
        FALLBACK_LOCK_KEY,
        JSON.stringify({ owner, expires: Date.now() + FALLBACK_LOCK_TTL_MS }),
      );
      await sleep(30);
      if (readFallbackLock()?.owner === owner) break;
    }
    await sleep(50 + Math.random() * 50);
  }
  try {
    return await run();
  } finally {
    if (readFallbackLock()?.owner === owner) window.localStorage.removeItem(FALLBACK_LOCK_KEY);
  }
}

/**
 * Rotates the token pair at most once across all tabs. The server treats a refresh token presented twice
 * as reuse and revokes the whole family, so two tabs must never refresh with the same token:
 * the Web Lock serializes them, and whoever gets the lock second sees the rotated token in storage and reuses it.
 */
async function refreshAccessToken(rejectedAccessToken: string | null): Promise<string> {
  const run = async (): Promise<string> => {
    const latestAccessToken = window.localStorage.getItem(ACCESS_TOKEN_KEY);
    // Another tab (or an earlier request in this one) already rotated: retry with the new token.
    if (latestAccessToken && rejectedAccessToken && latestAccessToken !== rejectedAccessToken) {
      return latestAccessToken;
    }

    const refreshToken = window.localStorage.getItem(REFRESH_TOKEN_KEY);
    if (!refreshToken) {
      throw new Error("No refresh token.");
    }

    const { data } = await apiClient.post("/auth/refresh", { refreshToken });
    const newToken = data.token as string;
    const newRefreshToken = data.refreshToken as string;

    window.localStorage.setItem(ACCESS_TOKEN_KEY, newToken);
    window.localStorage.setItem(REFRESH_TOKEN_KEY, newRefreshToken);
    window.dispatchEvent(
      new CustomEvent<AuthTokenRefreshedDetail>(AUTH_TOKEN_REFRESHED_EVENT, {
        detail: { token: newToken, refreshToken: newRefreshToken },
      }),
    );
    return newToken;
  };

  const locks = typeof navigator !== "undefined" ? navigator.locks : undefined;
  return locks?.request ? locks.request(REFRESH_LOCK_NAME, run) : withStorageLock(run);
}

let refreshInFlight: Promise<string> | null = null;

apiClient.interceptors.response.use(
  (response) => response,
  async (error) => {
    const originalRequest = error.config;

    // 403 means the session is valid but this action isn't allowed: never refresh or log out on it.
    if (error.response?.status === 403) {
      if (getApiErrorCode(error) === "email_unverified") {
        window.dispatchEvent(new CustomEvent(AUTH_EMAIL_UNVERIFIED_EVENT));
      }
      return Promise.reject(error);
    }

    if (
      error.response?.status === 401 &&
      originalRequest &&
      !originalRequest._retry &&
      !originalRequest.url?.includes("/auth/")
    ) {
      originalRequest._retry = true;
      const retryWith = (token: string) => {
        originalRequest.headers.Authorization = `Bearer ${token}`;
        return apiClient(originalRequest);
      };

      // Already waiting on the sign-in dialog: hold this request too instead of refreshing again.
      if (sessionSuspended) return retryWith(await waitForReauth());

      const rejectedAccessToken = bearerToken(originalRequest.headers?.Authorization);

      // Requests in this tab share one refresh; other tabs wait on the cross-tab lock inside refreshAccessToken.
      refreshInFlight ??= refreshAccessToken(rejectedAccessToken).finally(() => {
        refreshInFlight = null;
      });

      let newToken: string;
      try {
        newToken = await refreshInFlight;
      } catch (refreshError) {
        // Only a refresh the server rejected (401) or a missing refresh token ends the session.
        // A timeout or network blip leaves the session intact so the next request can try again.
        const refreshRejected = axios.isAxiosError(refreshError)
          ? refreshError.response?.status === 401
          : true;
        if (!refreshRejected) return Promise.reject(refreshError);
        suspendSession();
        // Rejects with SessionEndedError if the user signs out instead of signing back in.
        return retryWith(await waitForReauth());
      }
      return retryWith(newToken);
    }

    return Promise.reject(error);
  },
);