import { describe, expect, it } from "vitest";
import { getApiErrorKind, getApiErrorMessage } from "./client";

const withBody = (data: unknown) => ({ response: { data } });

describe("#11 error contract helpers", () => {
  it("uses the API message", () => {
    expect(getApiErrorMessage(withBody({ error: "Conflict", message: "Taken." }), "fallback")).toBe("Taken.");
  });
  it("uses the first validation error when there is no message", () => {
    const body = { title: "One or more validation errors occurred.", errors: { Name: ["Name is required."] } };
    expect(getApiErrorMessage(withBody(body), "fallback")).toBe("Name is required.");
  });
  it("falls back for empty or non-object bodies and network errors", () => {
    expect(getApiErrorMessage(withBody({ title: "Bad" }), "fallback")).toBe("fallback");
    expect(getApiErrorMessage(withBody("oops"), "fallback")).toBe("fallback");
    expect(getApiErrorMessage(new Error("Network Error"), "fallback")).toBe("fallback");
  });
  it("reads the error kind", () => {
    expect(getApiErrorKind(withBody({ error: "InvalidPassword", message: "x" }))).toBe("InvalidPassword");
    expect(getApiErrorKind(withBody({ code: "forbidden" }))).toBeUndefined();
  });
});
