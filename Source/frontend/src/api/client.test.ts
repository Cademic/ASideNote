import { beforeEach, describe, expect, it, vi } from "vitest";
import { AxiosError, type AxiosAdapter, type InternalAxiosRequestConfig } from "axios";

const store = new Map<string, string>();
const target = new EventTarget();
const location = { href: "/" };
vi.stubGlobal("CustomEvent", class extends Event {
  detail: unknown;
  constructor(type: string, init?: { detail?: unknown }) {
    super(type);
    this.detail = init?.detail;
  }
});
vi.stubGlobal("window", {
  localStorage: {
    getItem: (k: string) => store.get(k) ?? null,
    setItem: (k: string, v: string) => void store.set(k, v),
    removeItem: (k: string) => void store.delete(k),
  },
  addEventListener: target.addEventListener.bind(target),
  removeEventListener: target.removeEventListener.bind(target),
  dispatchEvent: target.dispatchEvent.bind(target),
  location,
});

const {
  apiClient,
  getApiErrorCode,
  notifyIfHubEmailUnverified,
  resumeSession,
  abandonSession,
  SessionEndedError,
  AUTH_EMAIL_UNVERIFIED_EVENT,
  AUTH_SESSION_EXPIRED_EVENT,
} = await import("./client");

function rejectWith(status: number, data: unknown): AxiosAdapter {
  return (config: InternalAxiosRequestConfig) =>
    Promise.reject(
      new AxiosError("fail", String(status), config, null, {
        status,
        statusText: "",
        headers: {},
        config,
        data,
      }),
    );
}

describe("apiClient 403 handling", () => {
  beforeEach(() => {
    store.clear();
    store.set("asidenote.access_token", "access");
    store.set("asidenote.refresh_token", "refresh");
    location.href = "/";
  });

  it("dispatches the unverified event and keeps the session on 403 email_unverified", async () => {
    const unverified = vi.fn();
    const expired = vi.fn();
    window.addEventListener(AUTH_EMAIL_UNVERIFIED_EVENT, unverified);
    window.addEventListener(AUTH_SESSION_EXPIRED_EVENT, expired);

    const error = await apiClient
      .get("/boards", { adapter: rejectWith(403, { code: "email_unverified", message: "Verify your email." }) })
      .catch((e: unknown) => e);

    expect(getApiErrorCode(error)).toBe("email_unverified");
    expect(unverified).toHaveBeenCalledTimes(1);
    expect(expired).not.toHaveBeenCalled();
    expect(store.get("asidenote.access_token")).toBe("access");
    expect(location.href).toBe("/");
    window.removeEventListener(AUTH_EMAIL_UNVERIFIED_EVENT, unverified);
    window.removeEventListener(AUTH_SESSION_EXPIRED_EVENT, expired);
  });

  it("rejects 403 forbidden without refreshing or logging out", async () => {
    const unverified = vi.fn();
    window.addEventListener(AUTH_EMAIL_UNVERIFIED_EVENT, unverified);

    const error = await apiClient
      .delete("/notes/1", { adapter: rejectWith(403, { code: "forbidden", message: "Not allowed." }) })
      .catch((e: unknown) => e);

    expect(getApiErrorCode(error)).toBe("forbidden");
    expect(unverified).not.toHaveBeenCalled();
    expect(store.get("asidenote.refresh_token")).toBe("refresh");
    expect(location.href).toBe("/");
    window.removeEventListener(AUTH_EMAIL_UNVERIFIED_EVENT, unverified);
  });

  it("returns undefined for errors without a code", () => {
    expect(getApiErrorCode(new Error("network"))).toBeUndefined();
    expect(getApiErrorCode(null)).toBeUndefined();
  });
});
describe("notifyIfHubEmailUnverified", () => {
  it("dispatches only for the email_unverified hub error", () => {
    const unverified = vi.fn();
    window.addEventListener(AUTH_EMAIL_UNVERIFIED_EVENT, unverified);
    notifyIfHubEmailUnverified(new Error("Server returned an error on close: Connection closed with an error. HubException: email_unverified"));
    notifyIfHubEmailUnverified(new Error("Invocation canceled"));
    notifyIfHubEmailUnverified(undefined);
    expect(unverified).toHaveBeenCalledTimes(1);
    window.removeEventListener(AUTH_EMAIL_UNVERIFIED_EVENT, unverified);
  });
});
describe("apiClient single-flight refresh", () => {
  beforeEach(() => {
    store.clear();
    location.href = "/";
  });

  function router(refreshCalls: string[]): AxiosAdapter {
    return async (config: InternalAxiosRequestConfig) => {
      if (config.url === "/auth/refresh") {
        refreshCalls.push(JSON.parse(String(config.data)).refreshToken);
        await new Promise((r) => setTimeout(r, 5));
        return { status: 200, statusText: "OK", headers: {}, config, data: { token: "access-2", refreshToken: "refresh-2" } };
      }
      const auth = String(config.headers?.Authorization ?? "");
      if (auth === "Bearer access-2") {
        return { status: 200, statusText: "OK", headers: {}, config, data: { ok: true } };
      }
      return rejectWith(401, {})(config);
    };
  }

  it("refreshes once for concurrent 401s and retries both requests", async () => {
    store.set("asidenote.access_token", "access-1");
    store.set("asidenote.refresh_token", "refresh-1");
    const refreshCalls: string[] = [];
    const previous = apiClient.defaults.adapter;
    apiClient.defaults.adapter = router(refreshCalls);
    try {
      const [a, b] = await Promise.all([apiClient.get("/boards"), apiClient.get("/notes")]);
      expect(a.data).toEqual({ ok: true });
      expect(b.data).toEqual({ ok: true });
      expect(refreshCalls).toEqual(["refresh-1"]);
      expect(store.get("asidenote.refresh_token")).toBe("refresh-2");
    } finally {
      apiClient.defaults.adapter = previous;
    }
  });

  it("reuses a token another tab already rotated instead of refreshing again", async () => {
    store.set("asidenote.access_token", "access-1");
    store.set("asidenote.refresh_token", "refresh-1");
    const refreshCalls: string[] = [];
    const previous = apiClient.defaults.adapter;
    apiClient.defaults.adapter = async (config: InternalAxiosRequestConfig) => {
      // Simulate another tab rotating while this request was in flight.
      if (config.headers?.Authorization === "Bearer access-1") {
        store.set("asidenote.access_token", "access-2");
        store.set("asidenote.refresh_token", "refresh-2");
      }
      return router(refreshCalls)(config);
    };
    try {
      const res = await apiClient.get("/boards");
      expect(res.data).toEqual({ ok: true });
      expect(refreshCalls).toEqual([]);
    } finally {
      apiClient.defaults.adapter = previous;
    }
  });
});
describe("apiClient refresh failures", () => {
  beforeEach(() => {
    store.clear();
    store.set("asidenote.access_token", "access-1");
    store.set("asidenote.refresh_token", "refresh-1");
    location.href = "/";
  });

  async function runWithRefreshFailure(refreshStatus: number | null) {
    const previous = apiClient.defaults.adapter;
    apiClient.defaults.adapter = (config: InternalAxiosRequestConfig) => {
      if (config.url === "/auth/refresh") {
        return refreshStatus === null
          ? Promise.reject(new AxiosError("timeout", "ECONNABORTED", config))
          : rejectWith(refreshStatus, {})(config);
      }
      return rejectWith(401, {})(config);
    };
    try {
      await apiClient.get("/boards").catch(() => undefined);
    } finally {
      apiClient.defaults.adapter = previous;
    }
  }

  it("keeps the session when refresh times out", async () => {
    await runWithRefreshFailure(null);
    expect(store.get("asidenote.refresh_token")).toBe("refresh-1");
    expect(location.href).toBe("/");
  });

  function rejectedRefreshAdapter(): AxiosAdapter {
    return async (config: InternalAxiosRequestConfig) => {
      if (config.url === "/auth/refresh") return rejectWith(401, {})(config);
      if (config.headers?.Authorization === "Bearer access-new") {
        return { status: 200, statusText: "OK", headers: {}, config, data: { saved: true } };
      }
      return rejectWith(401, {})(config);
    };
  }

  it("holds the request without a hard redirect when the refresh token is rejected, then replays it after sign-in", async () => {
    const expired = vi.fn();
    window.addEventListener(AUTH_SESSION_EXPIRED_EVENT, expired);
    const previous = apiClient.defaults.adapter;
    apiClient.defaults.adapter = rejectedRefreshAdapter();
    try {
      const pending = apiClient.put("/notes/1", { content: "unsaved" });
      await vi.waitFor(() => expect(expired).toHaveBeenCalledTimes(1));
      expect(store.has("asidenote.refresh_token")).toBe(false);
      expect(location.href).toBe("/");

      // A second save while the dialog is open is held too, with no extra expired event.
      const second = apiClient.put("/notes/2", { content: "also unsaved" });
      await new Promise((r) => setTimeout(r, 10));
      expect(expired).toHaveBeenCalledTimes(1);

      store.set("asidenote.access_token", "access-new");
      resumeSession("access-new");
      expect((await pending).data).toEqual({ saved: true });
      expect((await second).data).toEqual({ saved: true });
    } finally {
      apiClient.defaults.adapter = previous;
      window.removeEventListener(AUTH_SESSION_EXPIRED_EVENT, expired);
    }
  });

  it("fails held requests with SessionEndedError when the user signs out instead", async () => {
    const expired = vi.fn();
    window.addEventListener(AUTH_SESSION_EXPIRED_EVENT, expired);
    const previous = apiClient.defaults.adapter;
    apiClient.defaults.adapter = rejectedRefreshAdapter();
    try {
      const pending = apiClient.put("/notes/1", { content: "unsaved" }).catch((e: unknown) => e);
      await vi.waitFor(() => expect(expired).toHaveBeenCalledTimes(1));
      abandonSession();
      expect(await pending).toBeInstanceOf(SessionEndedError);
      expect(location.href).toBe("/");
    } finally {
      apiClient.defaults.adapter = previous;
      window.removeEventListener(AUTH_SESSION_EXPIRED_EVENT, expired);
    }
  });
});
describe("refresh lock fallback without Web Locks", () => {
  it("serializes refreshes through localStorage and releases the lock", async () => {
    const original = (globalThis as { navigator?: unknown }).navigator;
    vi.stubGlobal("navigator", {});
    store.clear();
    store.set("asidenote.access_token", "access-1");
    store.set("asidenote.refresh_token", "refresh-1");
    const refreshCalls: string[] = [];
    const previous = apiClient.defaults.adapter;
    apiClient.defaults.adapter = async (config: InternalAxiosRequestConfig) => {
      if (config.url === "/auth/refresh") {
        refreshCalls.push(JSON.parse(String(config.data)).refreshToken);
        expect(store.has("asidenote.refresh_lock")).toBe(true);
        return { status: 200, statusText: "OK", headers: {}, config, data: { token: "access-2", refreshToken: "refresh-2" } };
      }
      if (config.headers?.Authorization === "Bearer access-2") {
        return { status: 200, statusText: "OK", headers: {}, config, data: { ok: true } };
      }
      return rejectWith(401, {})(config);
    };
    try {
      const [a, b] = await Promise.all([apiClient.get("/boards"), apiClient.get("/notes")]);
      expect(a.data).toEqual({ ok: true });
      expect(b.data).toEqual({ ok: true });
      expect(refreshCalls).toEqual(["refresh-1"]);
      expect(store.has("asidenote.refresh_lock")).toBe(false);
    } finally {
      apiClient.defaults.adapter = previous;
      vi.stubGlobal("navigator", original);
    }
  });
});