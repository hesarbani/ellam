// An unconfigured hosted build uses its own HTTPS reverse proxy. Keep the
// existing separate backend for local development and local smoke tests.
function apiOrigin() {
  const configured = process.env.NEXT_PUBLIC_API_URL?.trim();
  const local =
    typeof window !== "undefined" &&
    ["localhost", "127.0.0.1", "[::1]"].includes(window.location.hostname);
  if (!configured) return local ? "http://localhost:5002" : "";
  const url = new URL(configured);
  if (
    url.username ||
    url.password ||
    url.pathname !== "/" ||
    url.search ||
    url.hash ||
    (url.protocol !== "https:" &&
      !(
        url.protocol === "http:" &&
        ["localhost", "127.0.0.1", "[::1]"].includes(url.hostname) &&
        (typeof window === "undefined" || local)
      ))
  ) {
    throw new Error("Invalid API origin");
  }
  return url.origin;
}
export const API_URL = apiOrigin();
export async function apiFetch(path: string, options: RequestInit = {}) {
  if (!path.startsWith("/") || path.startsWith("//") || path.includes("\\"))
    throw new Error("Invalid API path");
  return fetch(`${API_URL}${path}`, {
    ...options,
    credentials: "include",
    cache: "no-store",
  });
}
