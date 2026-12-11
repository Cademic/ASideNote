import axios from "axios";

const resolvedBaseUrl = import.meta.env.VITE_API_BASE_URL || "/api/v1";

const ACCESS_TOKEN_KEY = "asidenote.access_token";
const REFRESH_TOKEN_KEY = "asidenote.refresh_token";
/** Web Locks name shared by every tab, so only one refresh call is in flight per browser. */
const REFRESH_LOCK_NAME = "asidenote:token-refresh";

/** Dispatched on `window` whenever this interceptor silently rotates the access token, so consumers holding a copy of it (e.g. AuthContext, SignalR hooks) can resync instead of keeping a stale/expired value. */
export const AUTH_TOKEN_REFRESHED_EVENT = "asidenote:auth-token-refreshed";
/** Dispatched when refresh itself fails (refresh token missing/expired) and the interceptor is forcing a logout. */
export const AUTH_SESSION_EXPIRED_EVENT = "asidenote:auth-session-expired";
/** Dispatched when the server answers 403 `email_unverified`, so AuthContext can route the user to verification instead of treating it as an expired session. */
export const AUTH_EMAIL_UNVERIFIED_EVENT = "asidenote:auth-email-unverified";

export interface AuthTokenRefreshedDetail {
  token: string;
  refreshToken: string;
}

/** Machine-readable codes the API puts in 403 error bodies: `{ code, message }`. */
export type ApiErrorCode = "forbidden" | "email_unverified";

export interface ApiErrorBody {
  code?: ApiErrorCode | string;
  message?: string;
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

function endSession() {
  window.localStorage.removeItem(ACCESS_TOKEN_KEY);
  window.localStorage.removeItem(REFRESH_TOKEN_KEY);
  window.dispatchEvent(new CustomEvent(AUTH_SESSION_EXPIRED_EVENT));
  window.location.href = "/login";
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
  return locks?.request ? locks.request(REFRESH_LOCK_NAME, run) : run();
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
      const rejectedAccessToken = bearerToken(originalRequest.headers?.Authorization);

      // Requests in this tab share one refresh; other tabs wait on the Web Lock inside refreshAccessToken.
      refreshInFlight ??= refreshAccessToken(rejectedAccessToken).finally(() => {
        refreshInFlight = null;
      });

      try {
        const newToken = await refreshInFlight;
        originalRequest.headers.Authorization = `Bearer ${newToken}`;
        return apiClient(originalRequest);
      } catch (refreshError) {
        // Only a refresh the server rejected (401) or a missing refresh token ends the session.
        // A timeout or network blip leaves the session intact so the next request can try again.
        const refreshRejected = axios.isAxiosError(refreshError)
          ? refreshError.response?.status === 401
          : true;
        if (refreshRejected) endSession();
        return Promise.reject(refreshError);
      }
    }

    return Promise.reject(error);
  },
);