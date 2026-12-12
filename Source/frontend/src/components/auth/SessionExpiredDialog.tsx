import { getApiErrorMessage } from "../../api/client";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { useNavigate } from "react-router-dom";
import { useAuth } from "../../context/AuthContext";
import { useModalDialog } from "../../hooks/useModalDialog";
import { GoogleSignInButton } from "./GoogleSignInButton";

/**
 * Shown over the current page when the refresh token is rejected. The page underneath stays mounted
 * and its pending saves are held by the API client, so signing back in here replays them and nothing
 * typed is lost. It can't be dismissed: the only ways out are signing in again or signing out.
 */
export function SessionExpiredDialog() {
  const { user, login, logout } = useAuth();
  const navigate = useNavigate();
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const passwordRef = useRef<HTMLInputElement>(null);
  const { dialogRef, titleId, ariaProps } = useModalDialog(true, () => {});

  useEffect(() => {
    const timer = setTimeout(() => passwordRef.current?.focus(), 50);
    return () => clearTimeout(timer);
  }, []);

  async function handleSubmit(event: FormEvent) {
    event.preventDefault();
    if (!user?.email || !password) {
      setError("Enter your password to continue.");
      return;
    }
    setError(null);
    setSubmitting(true);
    try {
      await login(user.email, password);
    } catch (err: unknown) {
      const response = (err as { response?: { status?: number } } | null)?.response;
      if (response?.status === 401) setError("That password didn't work. Try again.");
      else setError(getApiErrorMessage(err, "Couldn't sign you in. Please try again."));
      setSubmitting(false);
    }
  }

  async function handleSignOut() {
    await logout();
    navigate("/login", { replace: true });
  }

  return (
    <div className="fixed inset-0 z-[60] flex items-center justify-center">
      <div className="absolute inset-0 bg-black/60 animate-overlay-enter motion-reduce:animate-none" role="presentation" />

      <div
        ref={dialogRef}
        {...ariaProps}
        aria-describedby={`${titleId}-desc`}
        className="relative mx-4 w-full max-w-md min-w-0 overflow-hidden rounded-2xl border border-[var(--land-rule)] bg-[var(--land-paper)] p-6 animate-dialog-enter motion-reduce:animate-none"
      >
        <h3 id={titleId} className="mb-2 text-sm font-semibold text-foreground">
          Your session expired
        </h3>
        <p id={`${titleId}-desc`} className="mb-4 text-sm text-foreground/60">
          Sign in again to keep working. Your unsaved changes are still here and will save once you're back in.
        </p>

        <form onSubmit={handleSubmit} noValidate>
          <label htmlFor={`${titleId}-email`} className="mb-1 block text-xs font-medium text-foreground/60">
            Email
          </label>
          <input
            id={`${titleId}-email`}
            type="email"
            value={user?.email ?? ""}
            readOnly
            autoComplete="username"
            className="mb-4 w-full rounded-lg border border-border bg-background px-3 py-2 text-sm text-foreground/60"
          />

          <label htmlFor={`${titleId}-password`} className="mb-1 block text-xs font-medium text-foreground/60">
            Password
          </label>
          <input
            id={`${titleId}-password`}
            ref={passwordRef}
            type="password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            autoComplete="current-password"
            aria-invalid={error ? true : undefined}
            aria-describedby={error ? `${titleId}-error` : undefined}
            className="mb-4 w-full rounded-lg border border-border bg-background px-3 py-2 text-sm text-foreground focus:border-primary focus:outline-none focus:ring-1 focus:ring-primary"
          />

          {error && (
            <p id={`${titleId}-error`} role="alert" className="mb-4 text-sm text-red-600 dark:text-red-400">
              {error}
            </p>
          )}

          <div className="flex items-center justify-end gap-2">
            <button
              type="button"
              onClick={handleSignOut}
              className="rounded-lg px-4 py-2 text-sm font-medium text-foreground/60 transition-colors hover:bg-background hover:text-foreground"
            >
              Sign out
            </button>
            <button
              type="submit"
              disabled={submitting || !password}
              className="rounded-lg bg-primary px-4 py-2 text-sm font-medium text-primary-foreground transition-colors hover:bg-primary/90 disabled:opacity-40"
            >
              {submitting ? "Signing in…" : "Sign in"}
            </button>
          </div>
        </form>

        <div className="mt-4 border-t border-border pt-4">
          <GoogleSignInButton onError={setError} onSuccess={() => {}} />
        </div>
      </div>
    </div>
  );
}