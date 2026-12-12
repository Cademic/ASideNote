import { Navigate, Outlet } from "react-router-dom";
import { useAuth } from "../../context/AuthContext";
import { VerifyEmailRequiredPage } from "../../pages/VerifyEmailRequiredPage";
import { SessionExpiredDialog } from "./SessionExpiredDialog";

export function ProtectedRoute() {
  const { isAuthenticated, isEmailVerified, isLoading, sessionExpired } = useAuth();

  if (isLoading) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-background">
        <div className="flex flex-col items-center gap-3">
          <div className="h-8 w-8 animate-spin rounded-full border-4 border-primary border-t-transparent" />
          <span className="text-sm text-foreground/60">Loading...</span>
        </div>
      </div>
    );
  }

  // An expired session keeps the page mounted (with its unsaved edits) under the sign-in dialog.
  if (!isAuthenticated && !sessionExpired) {
    return <Navigate to="/login" replace />;
  }

  if (!isEmailVerified) {
    return <VerifyEmailRequiredPage />;
  }

  return (
    <>
      <Outlet />
      {sessionExpired && <SessionExpiredDialog />}
    </>
  );
}
