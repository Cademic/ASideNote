/* eslint-disable react-refresh/only-export-components */
import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from "react";
import { postLogin, postLogout, postRegister, postGoogleLogin, postResendVerification, postVerifyEmail } from "../api/auth";
import { getProfile } from "../api/users";
import {
  AUTH_TOKEN_REFRESHED_EVENT,
  AUTH_SESSION_EXPIRED_EVENT,
  AUTH_EMAIL_UNVERIFIED_EVENT,
  abandonSession,
  resumeSession,
  suspendSession,
  type AuthTokenRefreshedDetail,
} from "../api/client";
import type { AuthUser } from "../types";

interface AuthContextValue {
  isAuthenticated: boolean;
  isEmailVerified: boolean;
  isLoading: boolean;
  /** The refresh token was rejected: ProtectedRoute keeps the page mounted and shows SessionExpiredDialog over it. */
  sessionExpired: boolean;
  user: AuthUser | null;
  accessToken: string | null;
  login: (email: string, password: string) => Promise<void>;
  register: (username: string, email: string, password: string) => Promise<string | undefined>;
  googleLogin: (idToken: string) => Promise<void>;
  logout: () => Promise<void>;
  verifyEmail: (token: string) => Promise<void>;
  resendVerification: () => Promise<void>;
  setEmailVerified: () => void;
  updateUser: (updates: Partial<AuthUser>) => void;
}

const AuthContext = createContext<AuthContextValue | undefined>(undefined);

const TOKEN_KEY = "asidenote.access_token";
const REFRESH_KEY = "asidenote.refresh_token";
const USER_KEY = "asidenote.user";

/** The `sub` claim (user id) of an access token, or null if it can't be read. Not a signature check. */
function tokenSubject(token: string): string | null {
  try {
    const payload = token.split(".")[1];
    if (!payload) return null;
    const base64 = payload.replace(/-/g, "+").replace(/_/g, "/").padEnd(Math.ceil(payload.length / 4) * 4, "=");
    const sub = (JSON.parse(atob(base64)) as { sub?: unknown }).sub;
    return typeof sub === "string" ? sub.toLowerCase() : null;
  } catch {
    return null;
  }
}

interface AuthProviderProps {
  children: ReactNode;
}

export function AuthProvider({ children }: AuthProviderProps) {
  const [accessToken, setAccessToken] = useState<string | null>(null);
  const [user, setUser] = useState<AuthUser | null>(null);
  const [isLoading, setIsLoading] = useState(true);
  const [sessionExpired, setSessionExpired] = useState(false);
  /** userId the expired session belonged to, so signing back in as someone else doesn't replay their held saves. */
  const expiredUserIdRef = useRef<string | null>(null);

  // Initialize from localStorage on mount
  useEffect(() => {
    const storedToken = localStorage.getItem(TOKEN_KEY);
    const storedUser = localStorage.getItem(USER_KEY);

    if (storedToken && storedUser) {
      try {
        setAccessToken(storedToken);
        setUser(JSON.parse(storedUser) as AuthUser);
      } catch {
        localStorage.removeItem(TOKEN_KEY);
        localStorage.removeItem(REFRESH_KEY);
        localStorage.removeItem(USER_KEY);
      }
    }

    setIsLoading(false);
  }, []);

  // Resync with tokens the axios interceptor rotates/clears silently (e.g. on 401 refresh),
  // so consumers reading accessToken from context (SignalR hooks) don't hold a stale/expired value.
  useEffect(() => {
    const handleTokenRefreshed = (event: Event) => {
      const detail = (event as CustomEvent<AuthTokenRefreshedDetail>).detail;
      if (detail?.token) setAccessToken(detail.token);
    };
    // Keep `user` so the current page stays mounted with its unsaved edits under the sign-in dialog.
    const handleSessionExpired = () => {
      try {
        const stored = localStorage.getItem(USER_KEY);
        expiredUserIdRef.current = stored ? (JSON.parse(stored) as AuthUser).userId : null;
      } catch {
        expiredUserIdRef.current = null;
      }
      setAccessToken(null);
      setSessionExpired(true);
    };
    // The server is the source of truth for verification: a 403 `email_unverified` flips the cached
    // flag so ProtectedRoute shows VerifyEmailRequiredPage instead of a broken screen or a logout.
    const handleEmailUnverified = () => {
      setUser((prev) => {
        if (!prev || !prev.isEmailVerified) return prev;
        const updated = { ...prev, isEmailVerified: false };
        localStorage.setItem(USER_KEY, JSON.stringify(updated));
        return updated;
      });
    };

    // Another tab rotated the tokens, signed out, or its session expired: follow it.
    const handleStorage = (event: StorageEvent) => {
      if (event.key !== TOKEN_KEY) return;
      const storedUser = localStorage.getItem(USER_KEY);
      if (event.newValue) {
        // Signed back in from another tab while this one was waiting: replay or drop held saves here too.
        if (expiredUserIdRef.current !== null) {
          let nextUser: AuthUser | null = null;
          try {
            nextUser = storedUser ? (JSON.parse(storedUser) as AuthUser) : null;
          } catch {
            nextUser = null;
          }
          // Decide from the token itself, not USER_KEY: the user record may still be the old
          // account's when the token event fires, which would replay A's edits with B's token.
          const tokenUserId = tokenSubject(event.newValue);
          if (tokenUserId !== null && tokenUserId === expiredUserIdRef.current.toLowerCase()) {
            resumeSession(event.newValue);
          } else {
            abandonSession();
            setUser(nextUser);
          }
          expiredUserIdRef.current = null;
          setSessionExpired(false);
        }
        setAccessToken(event.newValue);
      } else if (storedUser) {
        // Tokens gone but the user record kept: the session expired in another tab, not a sign-out.
        suspendSession();
      } else {
        abandonSession();
        expiredUserIdRef.current = null;
        setSessionExpired(false);
        setAccessToken(null);
        setUser(null);
      }
    };

    window.addEventListener(AUTH_TOKEN_REFRESHED_EVENT, handleTokenRefreshed);
    window.addEventListener(AUTH_SESSION_EXPIRED_EVENT, handleSessionExpired);
    window.addEventListener(AUTH_EMAIL_UNVERIFIED_EVENT, handleEmailUnverified);
    window.addEventListener("storage", handleStorage);
    return () => {
      window.removeEventListener(AUTH_TOKEN_REFRESHED_EVENT, handleTokenRefreshed);
      window.removeEventListener(AUTH_SESSION_EXPIRED_EVENT, handleSessionExpired);
      window.removeEventListener(AUTH_EMAIL_UNVERIFIED_EVENT, handleEmailUnverified);
      window.removeEventListener("storage", handleStorage);
    };
  }, []);

  // Refetch profile when authenticated so role is set (e.g. on page reload)
  useEffect(() => {
    if (!accessToken || !user) return;
    if (user.role !== undefined && user.role !== "") return;

    let cancelled = false;
    getProfile()
      .then((profile) => {
        if (cancelled) return;
        setUser((prev) => {
          if (!prev) return prev;
          const updated = { ...prev, role: profile.role, profilePictureKey: profile.profilePictureKey ?? prev.profilePictureKey };
          localStorage.setItem(USER_KEY, JSON.stringify(updated));
          return updated;
        });
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [accessToken, user, user?.userId]);

  function persistAuth(token: string, refreshToken: string, authUser: AuthUser) {
    // User record first, so other tabs never see the new token next to the previous account.
    localStorage.setItem(USER_KEY, JSON.stringify(authUser));
    localStorage.setItem(REFRESH_KEY, refreshToken);
    localStorage.setItem(TOKEN_KEY, token);
    setAccessToken(token);
    setUser(authUser);
    if (expiredUserIdRef.current !== null) {
      if (authUser.userId === expiredUserIdRef.current) resumeSession(token);
      else abandonSession();
      expiredUserIdRef.current = null;
      setSessionExpired(false);
    }
  }

  const login = useCallback(async (email: string, password: string) => {
    const response = await postLogin({ email, password });
    const authUser: AuthUser = {
      userId: response.userId,
      username: response.username,
      email: response.email,
      isEmailVerified: response.isEmailVerified,
      profilePictureKey: response.profilePictureKey ?? undefined,
    };
    persistAuth(response.token, response.refreshToken, authUser);
    try {
      const profile = await getProfile();
      setUser((prev) => {
        if (!prev) return prev;
        const updated = { ...prev, profilePictureKey: profile.profilePictureKey ?? undefined, role: profile.role };
        localStorage.setItem(USER_KEY, JSON.stringify(updated));
        return updated;
      });
    } catch {
      // Profile fetch optional; avatar will show after settings save
    }
  }, []);

  // Registration no longer signs in (#14): the API answers 202 for new and existing emails alike,
  // and the user verifies their email, then signs in. Returns the API's message for the login page.
  const register = useCallback(async (username: string, email: string, password: string) => {
    const response = await postRegister({ username, email, password });
    return response.message;
  }, []);

  const googleLogin = useCallback(async (idToken: string) => {
    const response = await postGoogleLogin({ idToken });
    const authUser: AuthUser = {
      userId: response.userId,
      username: response.username,
      email: response.email,
      isEmailVerified: response.isEmailVerified,
      profilePictureKey: response.profilePictureKey ?? undefined,
    };
    persistAuth(response.token, response.refreshToken, authUser);
    try {
      const profile = await getProfile();
      setUser((prev) => {
        if (!prev) return prev;
        const updated = { ...prev, profilePictureKey: profile.profilePictureKey ?? undefined, role: profile.role };
        localStorage.setItem(USER_KEY, JSON.stringify(updated));
        return updated;
      });
    } catch {
      // Profile fetch optional; avatar will show after settings save
    }
  }, []);

  const logout = useCallback(async () => {
    try {
      await postLogout();
    } catch {
      // Proceed with local logout even if API call fails
    }

    localStorage.removeItem(TOKEN_KEY);
    localStorage.removeItem(REFRESH_KEY);
    localStorage.removeItem(USER_KEY);

    abandonSession();
    expiredUserIdRef.current = null;
    setSessionExpired(false);
    setAccessToken(null);
    setUser(null);
  }, []);

  const verifyEmail = useCallback(async (token: string) => {
    await postVerifyEmail(token);
    // Update local user state
    setUser((prev) => {
      if (!prev) return prev;
      const updated = { ...prev, isEmailVerified: true };
      localStorage.setItem(USER_KEY, JSON.stringify(updated));
      return updated;
    });
  }, []);

  const resendVerification = useCallback(async () => {
    if (user?.email) {
      await postResendVerification(user.email);
    }
  }, [user?.email]);

  const setEmailVerified = useCallback(() => {
    setUser((prev) => {
      if (!prev) return prev;
      const updated = { ...prev, isEmailVerified: true };
      localStorage.setItem(USER_KEY, JSON.stringify(updated));
      return updated;
    });
  }, []);

  const updateUser = useCallback((updates: Partial<AuthUser>) => {
    setUser((prev) => {
      if (!prev) return prev;
      const updated = { ...prev, ...updates };
      localStorage.setItem(USER_KEY, JSON.stringify(updated));
      return updated;
    });
  }, []);

  const value = useMemo<AuthContextValue>(
    () => ({
      isAuthenticated: Boolean(accessToken),
      isEmailVerified: user?.isEmailVerified ?? false,
      isLoading,
      sessionExpired,
      user,
      accessToken,
      login,
      register,
      googleLogin,
      logout,
      verifyEmail,
      resendVerification,
      setEmailVerified,
      updateUser,
    }),
    [accessToken, isLoading, sessionExpired, user, login, register, googleLogin, logout, verifyEmail, resendVerification, setEmailVerified, updateUser],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth() {
  const context = useContext(AuthContext);

  if (!context) {
    throw new Error("useAuth must be used within AuthProvider");
  }

  return context;
}
